# Consumer-specific configuration outlets.
#
# Terraform is not the authority for every value below (code owns defaults, 1Password owns external
# credentials), but it is the one place where infrastructure-derived values and environment decisions
# are published. Each consumer gets exactly the contract it reads. Duplicating a derived value across
# outlets (the upload limit, the Cognito identifiers) is fine: the variable or resource stays the
# single authority. Keys intentionally match the consumers' configuration keys.

# --- ECS API: hierarchical SSM parameters --------------------------------------------------------
#
# One outlet, two deliveries. The application reads the ordinary settings by path at startup (task role).
# ECS injects the sensitive ones by ARN at task start (execution role, api.tf), so the application's own
# role never reads a SecureString. The data migrator references the same connection string (migrator.tf).

module "api_outlet" {
  source = "../modules/ssm_outlet"

  application = var.application
  environment = var.environment
  consumer    = "api"

  settings = {
    "Storage/BucketName"            = aws_s3_bucket.uploads.bucket
    "Uploads/MaxDocumentSizeBytes"  = tostring(var.max_document_size_bytes)
    "Authentication/Authority"      = local.cognito_authority
    "Authentication/ClientId"       = aws_cognito_user_pool_client.browser.id
    "ShareLinks/Enabled"            = tostring(var.share_links_enabled)
    "ShareLinks/SigningKeySecretId" = aws_secretsmanager_secret.share_link_signing_keys.arn
    "ShareLinks/PublicBaseUrl"      = "${local.public_origin}/"
  }

  # Terraform generates the password (database.tf), so it publishes the connection string like any other
  # value it owns. Delivered as ConnectionStrings__Documents through the task definition's secrets.
  sensitive_settings = {
    "ConnectionStrings/Documents" = local.database_connection_string
  }
}

# --- AppHost: what a developer's F5 needs from this environment --------------------------------
#
# Only shared state (identity). Data stores are substituted locally, so they are not published.
# Published for every environment; developers are only granted read access to development.

module "apphost_outlet" {
  source = "../modules/ssm_outlet"

  application = var.application
  environment = var.environment
  consumer    = "apphost"

  settings = {
    "Authentication/Authority"     = local.cognito_authority
    "Authentication/ClientId"      = aws_cognito_user_pool_client.browser.id
    "Uploads/MaxDocumentSizeBytes" = tostring(var.max_document_size_bytes)
  }
}

resource "aws_iam_policy" "apphost_outlet_read" {
  name        = "${local.name}-apphost-outlet-read"
  description = "Attach to the developers' IAM Identity Center permission set for ${var.environment}."
  policy      = module.apphost_outlet.read_policy_json
}

# --- Browser: public settings, materialized into appsettings.json at deployment -----------------
#
# Identifiers and URLs only. Anyone can read them; none of them authorizes anything.

locals {
  frontend_settings = {
    Api = {
      BaseUrl = "${local.public_origin}/"
    }
    Authentication = {
      Authority = local.cognito_authority
      ClientId  = aws_cognito_user_pool_client.browser.id
    }
    Uploads = {
      MaxDocumentSizeBytes = var.max_document_size_bytes
    }
  }
}
