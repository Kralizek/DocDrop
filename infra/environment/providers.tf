# One provisioned environment (development, production, ...). The same configuration is applied
# per environment with its own variables file and state key:
#
#   terraform init -backend-config=environments/<env>.backend.hcl
#   terraform apply -var-file=environments/<env>.tfvars

terraform {
  required_version = ">= 1.11" # write-only attributes and ephemeral resources

  required_providers {
    archive = {
      source  = "hashicorp/archive"
      version = "~> 2.7"
    }
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.0"
    }
    github = {
      source  = "integrations/github"
      version = "~> 6.0"
    }
    onepassword = {
      source  = "1Password/onepassword"
      version = "~> 3.0"
    }
    random = {
      source  = "hashicorp/random"
      version = "~> 3.7"
    }
  }

  backend "s3" {}
}

provider "aws" {
  region = var.aws_region

  default_tags {
    tags = {
      Application = var.application
      Environment = var.environment
      ManagedBy   = "terraform"
    }
  }
}

provider "github" {
  owner = var.github_owner
}

# Only used when scanner_credentials_source = "onepassword". Authenticates with the
# OP_SERVICE_ACCOUNT_TOKEN environment variable of whoever runs Terraform.
provider "onepassword" {}
