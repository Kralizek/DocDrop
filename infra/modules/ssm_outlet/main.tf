# A consumer-specific configuration outlet: one SSM String parameter per setting, under
# /{application}/{environment}/{consumer}/. Keys use "/" as the hierarchy separator, which the
# .NET Systems Manager configuration provider turns into ":" (Storage/BucketName -> Storage:BucketName).
#
# Only non-secret values belong here: every principal that can read the outlet reads all of it. An outlet
# may publish a secret's identifier, never its value. Sensitive values are delivered outside outlets,
# each to the one identity that needs it (see infra/environment/database.tf).

terraform {
  required_version = ">= 1.11"

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.0"
    }
  }
}

locals {
  path = "/${var.application}/${var.environment}/${var.consumer}/"
}

resource "aws_ssm_parameter" "setting" {
  for_each = var.settings

  name  = "${local.path}${each.key}"
  type  = "String"
  value = each.value

  tags = {
    Consumer = var.consumer
  }
}

data "aws_caller_identity" "current" {}
data "aws_region" "current" {}

# The only permission a consumer needs to read its own outlet, and nothing else.
data "aws_iam_policy_document" "read" {
  statement {
    sid       = "ReadOutlet"
    actions   = ["ssm:GetParametersByPath"]
    resources = ["arn:aws:ssm:${data.aws_region.current.region}:${data.aws_caller_identity.current.account_id}:parameter${trimsuffix(local.path, "/")}"]
  }

  statement {
    sid       = "ReadOutletParameters"
    actions   = ["ssm:GetParameter", "ssm:GetParameters"]
    resources = ["arn:aws:ssm:${data.aws_region.current.region}:${data.aws_caller_identity.current.account_id}:parameter${local.path}*"]
  }
}
