output "app_url" {
  value = local.public_origin
}

output "api_outlet_path" {
  value = module.api_outlet.path
}

output "apphost_outlet_path" {
  value = module.apphost_outlet.path
}

output "apphost_outlet_read_policy_arn" {
  description = "Attach to the developer permission set so F5 can read the shared settings."
  value       = aws_iam_policy.apphost_outlet_read.arn
}

output "share_link_signing_keys_secret_arn" {
  value = aws_secretsmanager_secret.share_link_signing_keys.arn
}

output "user_pool_id" {
  value = aws_cognito_user_pool.main.id
}
