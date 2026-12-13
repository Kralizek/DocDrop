# Plan-only tests: no credentials and no AWS calls. The identity data sources are overridden; the IAM policy
# documents are rendered locally by the provider. Run: terraform init -backend=false && terraform test

provider "aws" {
  region                      = "eu-west-1"
  access_key                  = "test"
  secret_key                  = "test"
  skip_credentials_validation = true
  skip_requesting_account_id  = true
  skip_metadata_api_check     = true
}

override_data {
  target = data.aws_caller_identity.current
  values = { account_id = "123456789012" }
}

override_data {
  target = data.aws_region.current
  values = { region = "eu-west-1" }
}

variables {
  application = "docdrop"
  environment = "test"
  consumer    = "api"

  settings = {
    "Storage/BucketName" = "uploads"
    "ShareLinks/Enabled" = "true"
  }

  sensitive_settings = {
    "ConnectionStrings/Documents" = "Host=db;Password=not-a-real-password"
  }
}

run "ordinary_and_sensitive_settings_are_published_in_sibling_namespaces" {
  command = plan

  assert {
    condition     = aws_ssm_parameter.setting["Storage/BucketName"].name == "/docdrop/test/api/Storage/BucketName" && aws_ssm_parameter.setting["Storage/BucketName"].type == "String"
    error_message = "Ordinary settings are String parameters under the consumer path."
  }

  assert {
    condition     = aws_ssm_parameter.sensitive_setting["ConnectionStrings/Documents"].name == "/docdrop/test/secure/api/ConnectionStrings/Documents" && aws_ssm_parameter.sensitive_setting["ConnectionStrings/Documents"].type == "SecureString"
    error_message = "Sensitive settings are SecureString parameters under the secure namespace."
  }

  assert {
    condition     = length(aws_ssm_parameter.setting) == 2 && length(aws_ssm_parameter.sensitive_setting) == 1
    error_message = "Each setting is published once, in its own namespace."
  }

  assert {
    condition     = output.path == "/docdrop/test/api/" && output.sensitive_path == "/docdrop/test/secure/api/"
    error_message = "Unexpected outlet paths."
  }

  assert {
    condition     = output.sensitive_parameter_arns["ConnectionStrings/Documents"] == "arn:aws:ssm:eu-west-1:123456789012:parameter/docdrop/test/secure/api/ConnectionStrings/Documents"
    error_message = "Sensitive parameter ARNs are exposed by key."
  }

  assert {
    condition     = output.parameter_arns["Storage/BucketName"] == "arn:aws:ssm:eu-west-1:123456789012:parameter/docdrop/test/api/Storage/BucketName"
    error_message = "Ordinary parameter ARNs are exposed by key."
  }
}

run "the_ordinary_policy_cannot_reach_a_sensitive_parameter" {
  command = plan

  # Every resource of the ordinary policy, with IAM's trailing * as a prefix match. GetParametersByPath on a
  # path returns its descendants, so a path is a prefix too.
  assert {
    condition = alltrue(flatten([
      for statement in jsondecode(output.read_policy_json).Statement : [
        for resource in flatten([statement.Resource]) : [
          for arn in values(output.sensitive_parameter_arns) : !startswith(arn, trimsuffix(resource, "*"))
        ]
      ]
    ]))
    error_message = "A sensitive parameter is within the ordinary read policy."
  }

  assert {
    condition = (
      jsondecode(output.read_policy_json).Statement[0].Action == "ssm:GetParametersByPath" &&
      jsondecode(output.read_policy_json).Statement[0].Resource == "arn:aws:ssm:eu-west-1:123456789012:parameter/docdrop/test/api"
    )
    error_message = "The ordinary policy reads the consumer path by path."
  }

  assert {
    condition     = !strcontains(output.read_policy_json, "kms:")
    error_message = "The ordinary policy grants no decryption."
  }
}

run "the_sensitive_policy_grants_each_parameter_by_arn_only" {
  command = plan

  assert {
    condition = (
      length(jsondecode(output.sensitive_read_policy_json).Statement) == 1 &&
      jsondecode(output.sensitive_read_policy_json).Statement[0].Action == "ssm:GetParameters" &&
      jsondecode(output.sensitive_read_policy_json).Statement[0].Resource == output.sensitive_parameter_arns["ConnectionStrings/Documents"]
    )
    error_message = "The sensitive policy is ssm:GetParameters on the sensitive ARNs, with no KMS grant for the AWS managed key."
  }

  assert {
    condition     = !strcontains(output.sensitive_read_policy_json, "GetParametersByPath") && !strcontains(output.sensitive_read_policy_json, "*")
    error_message = "The sensitive policy has no path reads and no wildcards."
  }
}

run "a_customer_managed_key_is_used_and_granted_for_ssm_decryption_only" {
  command = plan

  variables {
    kms_key_arn = "arn:aws:kms:eu-west-1:123456789012:key/11111111-2222-3333-4444-555555555555"
  }

  assert {
    condition     = aws_ssm_parameter.sensitive_setting["ConnectionStrings/Documents"].key_id == var.kms_key_arn
    error_message = "SecureStrings are encrypted with the customer managed key."
  }

  assert {
    condition = anytrue([
      for statement in jsondecode(output.sensitive_read_policy_json).Statement :
      statement.Action == "kms:Decrypt" &&
      statement.Resource == var.kms_key_arn &&
      statement.Condition.StringEquals["kms:ViaService"] == "ssm.eu-west-1.amazonaws.com" &&
      statement.Condition.StringEquals["kms:EncryptionContext:PARAMETER_ARN"] == output.sensitive_parameter_arns["ConnectionStrings/Documents"]
    ])
    error_message = "kms:Decrypt is granted on the key, through SSM, for these parameters only."
  }

  assert {
    condition     = !strcontains(output.read_policy_json, "kms:")
    error_message = "The ordinary policy still grants no decryption."
  }
}

run "without_sensitive_settings_there_is_no_sensitive_policy" {
  command = plan

  variables {
    consumer           = "apphost"
    sensitive_settings = {}
  }

  assert {
    condition     = output.sensitive_read_policy_json == null && length(output.sensitive_parameter_arns) == 0
    error_message = "An outlet without sensitive settings has no sensitive policy."
  }
}

run "sensitive_values_do_not_leave_through_outputs" {
  command = plan

  assert {
    condition     = !strcontains(jsonencode([output.path, output.sensitive_path, output.parameter_arns, output.sensitive_parameter_arns, output.read_policy_json, output.sensitive_read_policy_json]), "not-a-real-password")
    error_message = "An output contains a sensitive value."
  }
}

run "the_secure_namespace_is_not_a_consumer" {
  command = plan

  variables {
    consumer = "secure"
  }

  expect_failures = [var.consumer]
}

run "a_key_is_ordinary_or_sensitive_not_both" {
  command = plan

  variables {
    sensitive_settings = {
      "Storage/BucketName" = "duplicate"
    }
  }

  expect_failures = [var.sensitive_settings]
}

run "application_rejects_nested_path" {
  command = plan

  variables {
    application = "nested/path"
  }

  expect_failures = [var.application]
}

run "application_rejects_empty" {
  command = plan

  variables {
    application = ""
  }

  expect_failures = [var.application]
}

run "application_rejects_wildcard" {
  command = plan

  variables {
    application = "test*"
  }

  expect_failures = [var.application]
}

run "environment_rejects_nested_path" {
  command = plan

  variables {
    environment = "nested/path"
  }

  expect_failures = [var.environment]
}

run "environment_rejects_empty" {
  command = plan

  variables {
    environment = ""
  }

  expect_failures = [var.environment]
}

run "environment_rejects_wildcard" {
  command = plan

  variables {
    environment = "test*"
  }

  expect_failures = [var.environment]
}
