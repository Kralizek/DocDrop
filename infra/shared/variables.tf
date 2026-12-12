variable "application" {
  type    = string
  default = "docdrop"
}

variable "aws_region" {
  type = string
}

variable "github_owner" {
  description = "GitHub organization or user owning the repository."
  type        = string
}

variable "github_repository" {
  description = "Repository name (without owner)."
  type        = string
}

variable "create_github_oidc_provider" {
  description = "Set to false when the account already has the token.actions.githubusercontent.com provider."
  type        = bool
  default     = true
}
