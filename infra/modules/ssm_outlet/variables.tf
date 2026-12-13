variable "application" {
  description = "Application segment of the outlet paths."
  type        = string

  validation {
    condition     = can(regex("^[a-z][a-z0-9-]*$", var.application))
    error_message = "Application names are lower-case identifiers."
  }
}

variable "environment" {
  description = "Infrastructure environment segment of the outlet paths."
  type        = string

  validation {
    condition     = can(regex("^[a-z][a-z0-9-]*$", var.environment))
    error_message = "Infrastructure environment names are lower-case identifiers."
  }
}

variable "consumer" {
  description = "Consumer segment of the outlet paths (api, apphost, ...). Each consumer gets its own outlet."
  type        = string

  validation {
    condition     = can(regex("^[a-z][a-z0-9-]*$", var.consumer))
    error_message = "Consumer names are lower-case identifiers."
  }

  validation {
    # /{application}/{environment}/secure/ holds every consumer's sensitive settings; an outlet there would read them.
    condition     = var.consumer != "secure"
    error_message = "'secure' is reserved for the sensitive settings namespace."
  }
}

variable "settings" {
  description = "Ordinary settings, published as String parameters, keyed by hierarchical path relative to the outlet (for example Storage/BucketName)."
  type        = map(string)
  default     = {}

  validation {
    condition     = alltrue([for key in keys(var.settings) : can(regex("^[A-Za-z0-9]+(/[A-Za-z0-9]+)*$", key))])
    error_message = "Setting keys are '/'-separated segments of letters and digits."
  }
}

variable "sensitive_settings" {
  description = "Sensitive settings, published as SecureString parameters in the sibling secure namespace, keyed like settings."
  type        = map(string)
  default     = {}
  sensitive   = true

  validation {
    condition     = alltrue([for key in nonsensitive(keys(var.sensitive_settings)) : can(regex("^[A-Za-z0-9]+(/[A-Za-z0-9]+)*$", key))])
    error_message = "Setting keys are '/'-separated segments of letters and digits."
  }

  validation {
    condition     = length(setintersection(nonsensitive(keys(var.sensitive_settings)), keys(var.settings))) == 0
    error_message = "A key is either an ordinary or a sensitive setting, not both."
  }
}

variable "kms_key_arn" {
  description = "Optional customer managed KMS key for the SecureString parameters. Null uses the AWS managed key (aws/ssm), which needs no key policy or grant."
  type        = string
  default     = null
}
