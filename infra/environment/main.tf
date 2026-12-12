data "aws_caller_identity" "current" {}
data "aws_region" "current" {}

data "aws_availability_zones" "available" {
  state = "available"
}

locals {
  name       = "${var.application}-${var.environment}"
  account_id = data.aws_caller_identity.current.account_id
  region     = data.aws_region.current.region
  azs        = slice(data.aws_availability_zones.available.names, 0, 2)
  repository = "${var.github_owner}/${var.github_repository}"

  # The public origin of the application: CloudFront serves the frontend and forwards /api/* to the API.
  public_origin = "https://${aws_cloudfront_distribution.app.domain_name}"

  # Origins allowed to sign in and to PUT presigned uploads from a browser.
  browser_origins = concat([local.public_origin], var.local_development_origins)
}
