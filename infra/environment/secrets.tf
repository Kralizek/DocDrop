# --- Independently managed secret: the share-link signing keys ---------------------------------
#
# Terraform creates the secret and seeds it once. After that, the value belongs to a separate
# rotation process (scripts/rotate-signing-key.sh), so Terraform ignores later versions. The API
# loads it by identifier and refreshes it periodically; nothing else in its configuration refreshes.

ephemeral "random_bytes" "signing_key_seed" {
  length = 32
}

resource "aws_secretsmanager_secret" "share_link_signing_keys" {
  name        = "${var.application}/${var.environment}/api/share-link-signing-keys"
  description = "HMAC keys for share links: {\"Current\": base64, \"Previous\": base64}. Rotated outside Terraform."
}

resource "aws_secretsmanager_secret_version" "share_link_signing_keys_seed" {
  secret_id                = aws_secretsmanager_secret.share_link_signing_keys.id
  secret_string_wo         = jsonencode({ Current = ephemeral.random_bytes.signing_key_seed.base64 })
  secret_string_wo_version = 1

  lifecycle {
    # Rotation moves AWSCURRENT to newer versions; do not move it back.
    ignore_changes = [version_stages]
  }
}

# --- Externally issued credential: the document scanner API key ----------------------------------
#
# 1Password is the authority. Terraform copies the value into Secrets Manager so the Lambda function
# can load it with its own IAM role. When the source is 'none' the scanner stays disabled and no
# 1Password account is involved.

locals {
  scanner_enabled = var.scanner_credentials_source == "onepassword"
}

data "onepassword_item" "scanner" {
  count = local.scanner_enabled ? 1 : 0

  vault = var.scanner_onepassword_vault
  uuid  = var.scanner_onepassword_item
}

resource "aws_secretsmanager_secret" "scanner" {
  count = local.scanner_enabled ? 1 : 0

  name        = "${var.application}/${var.environment}/processor/scanner"
  description = "Document scanner API key. Source of truth: 1Password."
}

resource "aws_secretsmanager_secret_version" "scanner" {
  count = local.scanner_enabled ? 1 : 0

  secret_id = aws_secretsmanager_secret.scanner[0].id

  # The data source already places the value in state (encrypted, access-controlled state bucket: see
  # README). A regular attribute lets a rotation in 1Password flow through on the next apply.
  secret_string = jsonencode({ ApiKey = data.onepassword_item.scanner[0].password })
}
