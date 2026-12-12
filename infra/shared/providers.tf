# Account-wide resources shared by every environment: the GitHub OIDC provider, the build identity,
# and the immutable artifact stores (ECR repository, artifacts bucket). Apply once per account.

terraform {
  required_version = ">= 1.11"

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.0"
    }
    github = {
      source  = "integrations/github"
      version = "~> 6.0"
    }
  }

  # Partial configuration: terraform init -backend-config=backend.hcl (see README).
  backend "s3" {}
}

provider "aws" {
  region = var.aws_region

  default_tags {
    tags = {
      Application = var.application
      ManagedBy   = "terraform"
      Stack       = "shared"
    }
  }
}

# Authenticates with GITHUB_TOKEN from the environment of whoever runs Terraform.
provider "github" {
  owner = var.github_owner
}
