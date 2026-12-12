variable "application" {
  type    = string
  default = "docdrop"
}

variable "environment" {
  description = "Infrastructure environment name. It is the second segment of every outlet path."
  type        = string

  validation {
    condition     = can(regex("^[a-z][a-z0-9-]{1,20}$", var.environment))
    error_message = "Environment names are short lower-case identifiers."
  }
}

variable "aws_region" {
  type = string
}

variable "github_owner" {
  type = string
}

variable "github_repository" {
  type = string
}

# --- Values owned by the shared stack (infra/shared outputs) ------------------------------------

variable "github_oidc_provider_arn" {
  type = string
}

variable "artifacts_bucket" {
  type = string
}

variable "ecr_repository_arn" {
  type = string
}

variable "ecr_repository_url" {
  type = string
}

# --- Environment decisions ---------------------------------------------------------------------

variable "max_document_size_bytes" {
  description = "Upload limit. One decision, published to the browser, the API and the processor outlets."
  type        = number
  default     = 10485760

  validation {
    condition     = var.max_document_size_bytes >= 1 && floor(var.max_document_size_bytes) == var.max_document_size_bytes
    error_message = "The upload limit must be a positive integer number of bytes."
  }
}

variable "share_links_enabled" {
  description = "Feature flag for share links. Terraform-managed flags are enough for this sample."
  type        = bool
  default     = true
}

variable "scanner_credentials_source" {
  description = "Where the document scanner API key comes from: 'none' (scanner disabled) or 'onepassword'."
  type        = string
  default     = "none"

  validation {
    condition     = contains(["none", "onepassword"], var.scanner_credentials_source)
    error_message = "Use 'none' or 'onepassword'."
  }
}

variable "scanner_onepassword_vault" {
  description = "1Password vault UUID holding the scanner credential (when scanner_credentials_source = 'onepassword')."
  type        = string
  default     = null
}

variable "scanner_onepassword_item" {
  description = "1Password item UUID holding the scanner credential (its password field is the API key)."
  type        = string
  default     = null
}

variable "local_development_origins" {
  description = "Extra origins allowed to sign in and upload (for example http://localhost:5280). Only set in shared development environments."
  type        = list(string)
  default     = []
}

variable "api_desired_count" {
  type    = number
  default = 1

  validation {
    condition     = var.api_desired_count >= 1 && floor(var.api_desired_count) == var.api_desired_count
    error_message = "The API desired count must be a positive integer."
  }
}

variable "database_instance_class" {
  type    = string
  default = "db.t4g.micro"
}

variable "database_password_version" {
  description = "Bump to generate and write a new database password (write-only; never stored in state)."
  type        = number
  default     = 1
}

variable "vpc_cidr" {
  type    = string
  default = "10.40.0.0/16"
}
