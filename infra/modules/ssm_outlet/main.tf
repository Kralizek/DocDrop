# A consumer-specific configuration outlet. Terraform publishes two kinds of settings, in two sibling
# namespaces:
#
#   settings            -> String       under /{application}/{environment}/{consumer}/
#   sensitive_settings  -> SecureString under /{application}/{environment}/secure/{consumer}/
#
# Keys use "/" as the hierarchy separator, which the .NET Systems Manager configuration provider turns into
# ":" (Storage/BucketName -> Storage:BucketName).
#
# Publication is uniform; delivery is not. A consumer typically reads its ordinary settings by path at
# startup, and receives each sensitive value from a platform that injects it by ARN (ECS task definition
# secrets, using the execution role). The two namespaces are siblings on purpose: GetParametersByPath is
# authorized on the requested path alone and returns every descendant, so a recursive read of the ordinary
# path must not have SecureStrings below it. With siblings, the ordinary read policy cannot reach a sensitive
# parameter, whatever is published later; no deny statement per parameter is needed.

terraform {
  required_version = ">= 1.11"

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.0"
    }
  }
}

data "aws_caller_identity" "current" {}
data "aws_region" "current" {}

locals {
  path           = "/${var.application}/${var.environment}/${var.consumer}/"
  sensitive_path = "/${var.application}/${var.environment}/secure/${var.consumer}/"

  # Parameter ARNs follow from the names, so policies and outputs are known at plan time.
  parameter_arn_prefix = "arn:aws:ssm:${data.aws_region.current.region}:${data.aws_caller_identity.current.account_id}:parameter"

  # Keys are not secret; only the values are. for_each needs a non-sensitive collection.
  sensitive_keys = nonsensitive(toset(keys(var.sensitive_settings)))

  parameter_arns           = { for key in keys(var.settings) : key => "${local.parameter_arn_prefix}${local.path}${key}" }
  sensitive_parameter_arns = { for key in local.sensitive_keys : key => "${local.parameter_arn_prefix}${local.sensitive_path}${key}" }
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

resource "aws_ssm_parameter" "sensitive_setting" {
  for_each = local.sensitive_keys

  name   = "${local.sensitive_path}${each.key}"
  type   = "SecureString"
  key_id = var.kms_key_arn # null: the AWS managed key for SSM (aws/ssm)
  value  = var.sensitive_settings[each.key]

  tags = {
    Consumer = var.consumer
  }
}

# Ordinary settings: what a consumer needs to read its outlet by path, and nothing else.
data "aws_iam_policy_document" "read" {
  statement {
    sid       = "ReadOutlet"
    actions   = ["ssm:GetParametersByPath"]
    resources = ["${local.parameter_arn_prefix}${trimsuffix(local.path, "/")}"]
  }

  statement {
    sid       = "ReadOutletParameters"
    actions   = ["ssm:GetParameter", "ssm:GetParameters"]
    resources = ["${local.parameter_arn_prefix}${local.path}*"]
  }
}

# Sensitive settings: each parameter by ARN, never by path. Meant for the identity that injects them (an ECS
# execution role), not for the application's own role.
data "aws_iam_policy_document" "read_sensitive" {
  count = length(local.sensitive_keys) > 0 ? 1 : 0

  statement {
    sid       = "ReadSensitiveParameters"
    actions   = ["ssm:GetParameters"]
    resources = values(local.sensitive_parameter_arns)
  }

  # The AWS managed key needs no grant: its key policy lets SSM use it for any principal SSM authorized.
  # A customer managed key does, limited to decryption through SSM of these parameters.
  dynamic "statement" {
    for_each = var.kms_key_arn == null ? [] : [var.kms_key_arn]

    content {
      sid       = "DecryptSensitiveParameters"
      actions   = ["kms:Decrypt"]
      resources = [statement.value]

      condition {
        test     = "StringEquals"
        variable = "kms:ViaService"
        values   = ["ssm.${data.aws_region.current.region}.amazonaws.com"]
      }

      condition {
        test     = "StringEquals"
        variable = "kms:EncryptionContext:PARAMETER_ARN"
        values   = values(local.sensitive_parameter_arns)
      }
    }
  }
}
