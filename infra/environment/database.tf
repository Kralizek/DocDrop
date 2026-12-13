# PostgreSQL for document metadata and status.
#
# Terraform generates the password and is the only authority for it. The connection string changes only
# when Terraform changes it (a new password or a new endpoint), so it is delivered at provisioning time,
# not looked up at runtime:
#   - ECS injects it from an SSM SecureString parameter outside the API outlet, into the API (api.tf)
#     and into the one-off data migrator task (migrator.tf);
#   - the Lambda function receives it as an environment variable (processor.tf).
# Both copies are in Terraform state and in the consumers' configuration: see README, Security.
#
# The schema is not Terraform's: the data migrator applies the EF Core migrations on every deployment.
#
# Rotate with: terraform apply -replace=random_password.database, then run Deploy with the deployed
# version so the migrator and new ECS tasks read the new value and the processor publishes a version with it.

resource "random_password" "database" {
  length  = 40
  special = false

  lifecycle {
    # Import (adopting a password from an earlier revision, see README) records the provider default
    # special = true. Ignoring it avoids replacing the adopted password; new passwords use the value above.
    ignore_changes = [special]
  }
}

resource "aws_db_subnet_group" "main" {
  name       = local.name
  subnet_ids = aws_subnet.private[*].id
}

resource "aws_security_group" "database" {
  name        = "${local.name}-database"
  description = "PostgreSQL"
  vpc_id      = aws_vpc.main.id
}

resource "aws_vpc_security_group_ingress_rule" "database_from_api" {
  security_group_id            = aws_security_group.database.id
  referenced_security_group_id = aws_security_group.api.id
  ip_protocol                  = "tcp"
  from_port                    = 5432
  to_port                      = 5432
}

resource "aws_vpc_security_group_ingress_rule" "database_from_migrator" {
  security_group_id            = aws_security_group.database.id
  referenced_security_group_id = aws_security_group.migrator.id
  ip_protocol                  = "tcp"
  from_port                    = 5432
  to_port                      = 5432
}

resource "aws_vpc_security_group_ingress_rule" "database_from_processor" {
  security_group_id            = aws_security_group.database.id
  referenced_security_group_id = aws_security_group.processor.id
  ip_protocol                  = "tcp"
  from_port                    = 5432
  to_port                      = 5432
}

resource "aws_db_instance" "main" {
  identifier     = local.name
  engine         = "postgres"
  engine_version = "17"
  instance_class = var.database_instance_class

  allocated_storage     = 20
  max_allocated_storage = 50
  storage_encrypted     = true

  db_name  = "docdrop"
  username = "docdrop"
  password = random_password.database.result

  db_subnet_group_name   = aws_db_subnet_group.main.name
  vpc_security_group_ids = [aws_security_group.database.id]
  publicly_accessible    = false

  backup_retention_period   = 7
  deletion_protection       = var.environment == "production"
  skip_final_snapshot       = var.environment != "production"
  final_snapshot_identifier = "${local.name}-final"
}

locals {
  database_connection_string = "Host=${aws_db_instance.main.address};Port=${aws_db_instance.main.port};Database=${aws_db_instance.main.db_name};Username=${aws_db_instance.main.username};Password=${random_password.database.result};SSL Mode=Require"
}

# Outside the API outlet path (/{application}/{environment}/api/): the API reads its outlet by path, and
# this value must reach it only through the task definition's secrets. Encrypted with the AWS managed
# key for SSM (aws/ssm), so the execution role needs no KMS permission.
resource "aws_ssm_parameter" "database_connection_string" {
  name        = "/${var.application}/${var.environment}/database/connection-string"
  description = "Connection string for the documents database. Injected by ECS as ConnectionStrings__Documents (API and migrator)."
  type        = "SecureString"
  value       = local.database_connection_string
}
