variable "application" {
  description = "Application segment of the outlet path."
  type        = string
}

variable "environment" {
  description = "Infrastructure environment segment of the outlet path."
  type        = string
}

variable "consumer" {
  description = "Consumer segment of the outlet path (api, apphost, ...). Each consumer gets its own outlet."
  type        = string

  validation {
    condition     = can(regex("^[a-z][a-z0-9-]*$", var.consumer))
    error_message = "Consumer names are lower-case identifiers."
  }
}

variable "settings" {
  description = "Settings to publish, keyed by hierarchical path relative to the outlet (for example Storage/BucketName)."
  type        = map(string)

  validation {
    condition     = alltrue([for key in keys(var.settings) : can(regex("^[A-Za-z0-9]+(/[A-Za-z0-9]+)*$", key))])
    error_message = "Setting keys are '/'-separated segments of letters and digits."
  }
}
