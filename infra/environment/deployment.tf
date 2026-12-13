# The build agent as a configuration consumer.
#
# Each environment has a GitHub environment, a deployment role that only that GitHub environment can
# assume (OIDC), and a set of environment variables: deployment identifiers plus the public browser
# settings, never a secret. The role can deploy existing artifacts to this environment's resources and run
# the data migrator there. It has no access to Terraform state or to other environments, and no direct read
# of SSM parameters or Secrets Manager. It is still privileged over this environment's secrets: it reads
# the Lambda configuration (connection string, scanner key), and a task definition it registers runs with
# roles that inject the connection string or read the signing keys. See README, Security.

resource "github_repository_environment" "this" {
  repository  = var.github_repository
  environment = var.environment
}

data "aws_iam_policy_document" "deploy_trust" {
  statement {
    actions = ["sts:AssumeRoleWithWebIdentity"]

    principals {
      type        = "Federated"
      identifiers = [var.github_oidc_provider_arn]
    }

    condition {
      test     = "StringEquals"
      variable = "token.actions.githubusercontent.com:aud"
      values   = ["sts.amazonaws.com"]
    }

    condition {
      test     = "StringEquals"
      variable = "token.actions.githubusercontent.com:sub"
      values   = ["repo:${local.repository}:environment:${var.environment}"]
    }
  }
}

resource "aws_iam_role" "deploy" {
  name               = "${local.name}-github-deploy"
  assume_role_policy = data.aws_iam_policy_document.deploy_trust.json
}

data "aws_iam_policy_document" "deploy" {
  statement {
    sid       = "ReadArtifacts"
    actions   = ["s3:GetObject"]
    resources = ["arn:aws:s3:::${var.artifacts_bucket}/processor/*", "arn:aws:s3:::${var.artifacts_bucket}/frontend/*"]
  }

  statement {
    sid       = "VerifyImages"
    actions   = ["ecr:DescribeImages"]
    resources = [var.ecr_repository_arn, var.migrator_ecr_repository_arn]
  }

  statement {
    sid       = "DeployApi"
    actions   = ["ecs:DescribeTaskDefinition", "ecs:RegisterTaskDefinition"]
    resources = ["*"] # these actions do not support resource-level permissions
  }

  statement {
    sid       = "UpdateApiService"
    actions   = ["ecs:UpdateService", "ecs:DescribeServices"]
    resources = [aws_ecs_service.api.id]
  }

  statement {
    sid       = "PassTaskRoles"
    actions   = ["iam:PassRole"]
    resources = [aws_iam_role.api_execution.arn, aws_iam_role.api_task.arn, aws_iam_role.migrator_execution.arn]

    condition {
      test     = "StringEquals"
      variable = "iam:PassedToService"
      values   = ["ecs-tasks.amazonaws.com"]
    }
  }

  # The migrator: run revisions of its own family, in this cluster only; then watch, stop and read that task.
  statement {
    sid       = "RunMigrator"
    actions   = ["ecs:RunTask"]
    resources = ["arn:aws:ecs:${local.region}:${local.account_id}:task-definition/${aws_ecs_task_definition.migrator.family}:*"]

    condition {
      test     = "ArnEquals"
      variable = "ecs:cluster"
      values   = [aws_ecs_cluster.main.arn]
    }
  }

  statement {
    sid       = "WatchMigrator"
    actions   = ["ecs:DescribeTasks", "ecs:StopTask"]
    resources = ["arn:aws:ecs:${local.region}:${local.account_id}:task/${aws_ecs_cluster.main.name}/*"]
  }

  statement {
    sid       = "ReadMigratorLogs"
    actions   = ["logs:GetLogEvents"]
    resources = ["${aws_cloudwatch_log_group.migrator.arn}:log-stream:*"]
  }

  statement {
    sid = "DeployProcessor"
    actions = [
      "lambda:GetFunction",
      "lambda:GetFunctionConfiguration",
      "lambda:ListVersionsByFunction",
      "lambda:UpdateFunctionCode",
      "lambda:PublishVersion",
      "lambda:GetAlias",
      "lambda:UpdateAlias",
    ]
    resources = [aws_lambda_function.processor.arn, "${aws_lambda_function.processor.arn}:*"]
  }

  statement {
    sid       = "DeployFrontend"
    actions   = ["s3:PutObject", "s3:DeleteObject"]
    resources = ["${aws_s3_bucket.frontend.arn}/*"]
  }

  statement {
    sid       = "ListFrontend"
    actions   = ["s3:ListBucket"]
    resources = [aws_s3_bucket.frontend.arn]
  }

  statement {
    sid       = "InvalidateFrontend"
    actions   = ["cloudfront:CreateInvalidation", "cloudfront:GetInvalidation"]
    resources = [aws_cloudfront_distribution.app.arn]
  }
}

resource "aws_iam_role_policy" "deploy" {
  role   = aws_iam_role.deploy.id
  policy = data.aws_iam_policy_document.deploy.json
}

locals {
  # The build agent outlet. Names are the contract with .github/workflows/deploy.yml.
  deployment_variables = {
    DEPLOY_ROLE_ARN              = aws_iam_role.deploy.arn
    ECS_CLUSTER                  = aws_ecs_cluster.main.name
    ECS_SERVICE                  = aws_ecs_service.api.name
    API_DESIRED_COUNT            = tostring(var.api_desired_count)
    API_TASK_DEFINITION_ARN      = aws_ecs_task_definition.api.arn
    MIGRATOR_TASK_DEFINITION_ARN = aws_ecs_task_definition.migrator.arn
    MIGRATOR_SUBNETS             = join(",", aws_subnet.public[*].id)
    MIGRATOR_SECURITY_GROUP      = aws_security_group.migrator.id
    MIGRATOR_LOG_GROUP           = aws_cloudwatch_log_group.migrator.name
    PROCESSOR_FUNCTION_NAME      = aws_lambda_function.processor.function_name
    PROCESSOR_ALIAS              = aws_lambda_alias.processor_live.name
    FRONTEND_BUCKET              = aws_s3_bucket.frontend.bucket
    CLOUDFRONT_DISTRIBUTION_ID   = aws_cloudfront_distribution.app.id
    APP_URL                      = local.public_origin
    FRONTEND_APPSETTINGS         = jsonencode(local.frontend_settings)
  }
}

resource "github_actions_environment_variable" "deployment" {
  for_each = local.deployment_variables

  repository    = var.github_repository
  environment   = github_repository_environment.this.environment
  variable_name = each.key
  value         = each.value
}
