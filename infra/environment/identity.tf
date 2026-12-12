# Cognito user pool and a public app client (authorization code + PKCE, no client secret).
# The browser receives the issuer and client id: public identifiers, not credentials.

resource "aws_cognito_user_pool" "main" {
  name = local.name

  username_attributes      = ["email"]
  auto_verified_attributes = ["email"]

  password_policy {
    minimum_length = 12
  }

  admin_create_user_config {
    allow_admin_create_user_only = true
  }

  deletion_protection = var.environment == "production" ? "ACTIVE" : "INACTIVE"
}

resource "aws_cognito_user_pool_domain" "main" {
  domain       = "${local.name}-${substr(local.account_id, -6, 6)}"
  user_pool_id = aws_cognito_user_pool.main.id
}

resource "aws_cognito_user_pool_client" "browser" {
  name         = "${local.name}-browser"
  user_pool_id = aws_cognito_user_pool.main.id

  generate_secret                      = false
  allowed_oauth_flows_user_pool_client = true
  allowed_oauth_flows                  = ["code"]
  allowed_oauth_scopes                 = ["openid", "email", "profile"]
  supported_identity_providers         = ["COGNITO"]

  callback_urls = [for origin in local.browser_origins : "${origin}/authentication/login-callback"]
  # Cognito's hosted sign-out returns to the app root (wwwroot/js/cognito-authentication.js).
  logout_urls = [for origin in local.browser_origins : "${origin}/"]

  access_token_validity  = 60
  id_token_validity      = 60
  refresh_token_validity = 7

  token_validity_units {
    access_token  = "minutes"
    id_token      = "minutes"
    refresh_token = "days"
  }

  prevent_user_existence_errors = "ENABLED"
}

locals {
  cognito_authority = "https://cognito-idp.${local.region}.amazonaws.com/${aws_cognito_user_pool.main.id}"
}
