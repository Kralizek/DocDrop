output "path" {
  description = "The outlet path, with a trailing slash, as consumers pass it to the configuration provider."
  value       = local.path
}

output "read_policy_json" {
  description = "IAM policy granting read access to this outlet only."
  value       = data.aws_iam_policy_document.read.json
}

output "parameter_arns" {
  description = "ARNs of the published parameters."
  value       = [for p in aws_ssm_parameter.setting : p.arn]
}
