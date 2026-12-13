# The processor Lambda function.
#
# Terraform owns its configuration (environment variables, role, VPC, event source). CI owns its code:
# it uploads the package of a commit and publishes a version, then points the "live" alias at it.
# A published version snapshots code AND configuration, so after a configuration-only change here
# (including a new database password or scanner key), run the deployment workflow again with the same
# artifact to publish a version that includes it. Until then, the alias keeps serving the old values.

resource "aws_cloudwatch_log_group" "processor" {
  name              = "/aws/lambda/${local.name}-processor"
  retention_in_days = 30
}

data "aws_iam_policy_document" "lambda_trust" {
  statement {
    actions = ["sts:AssumeRole"]
    principals {
      type        = "Service"
      identifiers = ["lambda.amazonaws.com"]
    }
  }
}

resource "aws_iam_role" "processor" {
  name               = "${local.name}-processor"
  assume_role_policy = data.aws_iam_policy_document.lambda_trust.json
}

resource "aws_iam_role_policy_attachment" "processor_vpc" {
  role       = aws_iam_role.processor.name
  policy_arn = "arn:aws:iam::aws:policy/service-role/AWSLambdaVPCAccessExecutionRole"
}

data "aws_iam_policy_document" "processor" {
  statement {
    sid       = "ConsumeUploadNotifications"
    actions   = ["sqs:ReceiveMessage", "sqs:DeleteMessage", "sqs:GetQueueAttributes"]
    resources = [aws_sqs_queue.uploaded.arn]
  }

  statement {
    sid       = "ReadUploads"
    actions   = ["s3:GetObject"]
    resources = ["${aws_s3_bucket.uploads.arn}/uploads/*"]
  }

  # No SSM and no Secrets Manager: all configuration, secrets included, arrives in the environment.
}

resource "aws_iam_role_policy" "processor" {
  name   = "processor"
  role   = aws_iam_role.processor.id
  policy = data.aws_iam_policy_document.processor.json
}

resource "aws_security_group" "processor" {
  name        = "${local.name}-processor"
  description = "Processor Lambda function"
  vpc_id      = aws_vpc.main.id
}

resource "aws_vpc_security_group_egress_rule" "processor_https" {
  security_group_id = aws_security_group.processor.id
  cidr_ipv4         = "0.0.0.0/0" # S3 through the gateway endpoint; the private subnets have no other route
  ip_protocol       = "tcp"
  from_port         = 443
  to_port           = 443
}

resource "aws_vpc_security_group_egress_rule" "processor_to_database" {
  security_group_id            = aws_security_group.processor.id
  referenced_security_group_id = aws_security_group.database.id
  ip_protocol                  = "tcp"
  from_port                    = 5432
  to_port                      = 5432
}

# Placeholder package so the function can exist before the first deployment.
data "archive_file" "processor_placeholder" {
  type        = "zip"
  output_path = "${path.module}/.terraform/processor-placeholder.zip"

  source {
    filename = "README.txt"
    content  = "Deployed by CI."
  }
}

locals {
  # The processor outlet: everything is delivered straight into the environment, so a cold start makes
  # no SSM or Secrets Manager call. The connection string and the scanner key change only through
  # provisioning (a Terraform-generated password, a key reissued in 1Password), never independently.
  processor_environment = merge(
    {
      Storage__BucketName              = aws_s3_bucket.uploads.bucket
      Processing__MaxDocumentSizeBytes = tostring(var.max_document_size_bytes)
      ConnectionStrings__Documents     = local.database_connection_string
      Scanner__Enabled                 = tostring(local.scanner_enabled)
    },
    local.scanner_enabled ? { Scanner__ApiKey = data.onepassword_item.scanner[0].password } : {},
  )
}

resource "aws_lambda_function" "processor" {
  function_name = "${local.name}-processor"
  role          = aws_iam_role.processor.arn
  runtime       = "dotnet10"
  handler       = "DocDrop.Processor::DocDrop.Processor.Function::FunctionHandlerAsync"
  memory_size   = 512
  timeout       = 30
  architectures = ["x86_64"]

  # Creating the function only needs the VPC permissions; the event source mapping needs the rest.
  depends_on = [aws_iam_role_policy_attachment.processor_vpc]

  filename = data.archive_file.processor_placeholder.output_path

  environment {
    # Lambda limits the environment to 4 KB in total; this map is a few hundred bytes.
    variables = local.processor_environment
  }

  vpc_config {
    subnet_ids         = aws_subnet.private[*].id
    security_group_ids = [aws_security_group.processor.id]
  }

  logging_config {
    log_format = "Text"
    log_group  = aws_cloudwatch_log_group.processor.name
  }

  lifecycle {
    # Code belongs to CI.
    ignore_changes = [filename, source_code_hash, s3_bucket, s3_key, s3_object_version]

    precondition {
      # A conservative over-estimate of Lambda's 4 KB limit on keys and values together.
      condition     = nonsensitive(length(jsonencode(local.processor_environment)) <= 4096)
      error_message = "The processor environment exceeds the 4 KB Lambda limit."
    }
  }
}

resource "aws_lambda_alias" "processor_live" {
  name             = "live"
  function_name    = aws_lambda_function.processor.function_name
  function_version = "$LATEST" # replaced by the first deployment

  lifecycle {
    # CI moves the alias to each version it publishes.
    ignore_changes = [function_version]
  }
}

resource "aws_lambda_event_source_mapping" "processor" {
  event_source_arn                   = aws_sqs_queue.uploaded.arn
  function_name                      = aws_lambda_alias.processor_live.arn
  batch_size                         = 10
  maximum_batching_window_in_seconds = 1
  function_response_types            = ["ReportBatchItemFailures"]

  # Creating the mapping checks that the function's role can consume the queue.
  depends_on = [aws_iam_role_policy.processor]
}
