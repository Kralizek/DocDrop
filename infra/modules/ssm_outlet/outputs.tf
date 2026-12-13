# Names and ARNs only: no output carries a value, so a sensitive value cannot leave through an output.

output "path" {
  description = "The ordinary settings path, with a trailing slash, as consumers pass it to the configuration provider."
  value       = local.path
}

output "sensitive_path" {
  description = "The sensitive settings path, with a trailing slash. A sibling of path, never below it."
  value       = local.sensitive_path
}

output "parameter_arns" {
  description = "ARNs of the ordinary (String) parameters, by setting key."
  value       = local.parameter_arns
  depends_on  = [aws_ssm_parameter.setting]
}

output "sensitive_parameter_arns" {
  description = "ARNs of the sensitive (SecureString) parameters, by setting key: for ECS secrets valueFrom and per-parameter grants."
  value       = local.sensitive_parameter_arns
  depends_on  = [aws_ssm_parameter.sensitive_setting]
}

output "kms_key_arn" {
  description = "The customer managed key encrypting the sensitive parameters, or null for the AWS managed key (aws/ssm)."
  value       = var.kms_key_arn
}

output "read_policy_json" {
  description = "IAM policy granting read access to the ordinary settings of this outlet only, by path."
  value       = data.aws_iam_policy_document.read.json
}

output "sensitive_read_policy_json" {
  description = "IAM policy granting read access to every sensitive setting of this outlet, by ARN (and kms:Decrypt with a customer managed key). Null when there are none."
  value       = one(data.aws_iam_policy_document.read_sensitive[*].json)
}
