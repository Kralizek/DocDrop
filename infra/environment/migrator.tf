# The data migrator: a one-off ECS task that applies the EF Core migrations before a deployment rolls out
# the API, the processor and the frontend (.github/workflows/deploy.yml). It is not a service: nothing keeps
# it running, and it exits when the database is up to date.
#
# Terraform owns the task definition template: execution role, secret reference, logging. CI owns the image:
# it registers a revision with the migrator image of the commit it deploys and runs it once, in the API's
# network placement (public subnets with a public IP, so no NAT gateway or interface endpoints are needed).
#
# Configuration contract: ConnectionStrings__Documents, injected from the same SecureString the API outlet
# publishes. Nothing else: the migrator reads no outlet by path, gets no other setting or grant, and calls
# no AWS API, so it has no task role.

resource "aws_cloudwatch_log_group" "migrator" {
  name              = "/ecs/${local.name}/migrator"
  retention_in_days = 30
}

# Execution role: used by the ECS agent to pull the image, write logs and inject the connection string.
resource "aws_iam_role" "migrator_execution" {
  name               = "${local.name}-migrator-execution"
  assume_role_policy = data.aws_iam_policy_document.ecs_tasks_trust.json
}

resource "aws_iam_role_policy_attachment" "migrator_execution" {
  role       = aws_iam_role.migrator_execution.name
  policy_arn = "arn:aws:iam::aws:policy/service-role/AmazonECSTaskExecutionRolePolicy"
}

locals {
  migrator_connection_string_arn = module.api_outlet.sensitive_parameter_arns["ConnectionStrings/Documents"]
}

# That one parameter, not the API outlet's sensitive policy: the API may gain sensitive settings the
# migrator must not read.
data "aws_iam_policy_document" "migrator_execution_connection_string" {
  statement {
    sid       = "InjectConnectionString"
    actions   = ["ssm:GetParameters"]
    resources = [local.migrator_connection_string_arn]
  }

  # Only when the outlet uses a customer managed key; the AWS managed key needs no grant.
  dynamic "statement" {
    for_each = module.api_outlet.kms_key_arn == null ? [] : [module.api_outlet.kms_key_arn]

    content {
      sid       = "DecryptConnectionString"
      actions   = ["kms:Decrypt"]
      resources = [statement.value]

      condition {
        test     = "StringEquals"
        variable = "kms:ViaService"
        values   = ["ssm.${local.region}.amazonaws.com"]
      }

      condition {
        test     = "StringEquals"
        variable = "kms:EncryptionContext:PARAMETER_ARN"
        values   = [local.migrator_connection_string_arn]
      }
    }
  }
}

resource "aws_iam_role_policy" "migrator_execution_connection_string" {
  name   = "inject-connection-string"
  role   = aws_iam_role.migrator_execution.id
  policy = data.aws_iam_policy_document.migrator_execution_connection_string.json
}

resource "aws_ecs_task_definition" "migrator" {
  family                   = "${local.name}-migrator"
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = 256
  memory                   = 512
  execution_role_arn       = aws_iam_role.migrator_execution.arn

  runtime_platform {
    operating_system_family = "LINUX"
    cpu_architecture        = "X86_64"
  }

  container_definitions = jsonencode([{
    name = "migrator"
    # Placeholder: CI replaces the image with ${var.migrator_ecr_repository_url}:<commit-sha> on deploy.
    image     = "${var.migrator_ecr_repository_url}:not-deployed"
    essential = true

    secrets = [
      { name = "ConnectionStrings__Documents", valueFrom = local.migrator_connection_string_arn },
    ]

    logConfiguration = {
      logDriver = "awslogs"
      options = {
        awslogs-group         = aws_cloudwatch_log_group.migrator.name
        awslogs-region        = local.region
        awslogs-stream-prefix = "migrator"
      }
    }
  }])
}

# --- Networking --------------------------------------------------------------------------------

resource "aws_security_group" "migrator" {
  name        = "${local.name}-migrator"
  description = "Data migrator task"
  vpc_id      = aws_vpc.main.id
}

# Image pull, logs and secret injection go to AWS APIs over the internet gateway, as for the API tasks.
resource "aws_vpc_security_group_egress_rule" "migrator_https" {
  security_group_id = aws_security_group.migrator.id
  cidr_ipv4         = "0.0.0.0/0"
  ip_protocol       = "tcp"
  from_port         = 443
  to_port           = 443
}

resource "aws_vpc_security_group_egress_rule" "migrator_to_database" {
  security_group_id            = aws_security_group.migrator.id
  referenced_security_group_id = aws_security_group.database.id
  ip_protocol                  = "tcp"
  from_port                    = 5432
  to_port                      = 5432
}
