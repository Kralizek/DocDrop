output "github_oidc_provider_arn" {
  value = local.github_oidc_provider_arn
}

output "artifacts_bucket" {
  value = aws_s3_bucket.artifacts.bucket
}

output "artifacts_bucket_arn" {
  value = aws_s3_bucket.artifacts.arn
}

output "ecr_repository_url" {
  value = aws_ecr_repository.api.repository_url
}

output "ecr_repository_arn" {
  value = aws_ecr_repository.api.arn
}

output "migrator_ecr_repository_url" {
  value = aws_ecr_repository.migrator.repository_url
}

output "migrator_ecr_repository_arn" {
  value = aws_ecr_repository.migrator.arn
}
