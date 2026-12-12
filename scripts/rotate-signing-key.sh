#!/usr/bin/env bash
# Rotates the share-link signing key outside Terraform: the new key becomes Current and the old
# Current becomes Previous, so links signed just before rotation keep verifying. Running API tasks
# pick the change up at their next refresh (ShareLinks:SigningKeyRefreshInterval) without a restart.
#
# Usage: scripts/rotate-signing-key.sh <environment> [aws-cli options, e.g. --profile ...]
set -euo pipefail

environment="${1:?usage: rotate-signing-key.sh <environment> [aws options]}"
shift
secret_id="${DOCDROP_APPLICATION:-docdrop}/${environment}/api/share-link-signing-keys"

current=$(aws secretsmanager get-secret-value --secret-id "$secret_id" --query SecretString --output text "$@" \
  | jq -er '.Current | select(type == "string" and length > 0)')
new=$(openssl rand -base64 32)

jq -n --arg current "$new" --arg previous "$current" '{Current: $current, Previous: $previous}' \
  | aws secretsmanager put-secret-value --secret-id "$secret_id" --secret-string file:///dev/stdin "$@" >/dev/null

echo "Rotated $secret_id"
