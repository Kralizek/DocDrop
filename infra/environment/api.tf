# The API on ECS Fargate, behind an internal load balancer that only CloudFront can reach
# (CloudFront VPC origin). Terraform owns the task definition: roles, bootstrap environment
# variables and secret references. CI owns the image: it registers a new revision from the
# Terraform-managed one with the image of the commit it deploys (see .github/workflows/deploy.yml).

resource "aws_ecs_cluster" "main" {
  name = local.name

  setting {
    name  = "containerInsights"
    value = "enabled"
  }
}

resource "aws_cloudwatch_log_group" "api" {
  name              = "/ecs/${local.name}/api"
  retention_in_days = 30
}

# --- Identities --------------------------------------------------------------------------------

data "aws_iam_policy_document" "ecs_tasks_trust" {
  statement {
    actions = ["sts:AssumeRole"]
    principals {
      type        = "Service"
      identifiers = ["ecs-tasks.amazonaws.com"]
    }
  }
}

# Execution role: used by the ECS agent to pull the image and inject the outlet's sensitive settings.
resource "aws_iam_role" "api_execution" {
  name               = "${local.name}-api-execution"
  assume_role_policy = data.aws_iam_policy_document.ecs_tasks_trust.json
}

resource "aws_iam_role_policy_attachment" "api_execution" {
  role       = aws_iam_role.api_execution.name
  policy_arn = "arn:aws:iam::aws:policy/service-role/AmazonECSTaskExecutionRolePolicy"
}

# The outlet's SecureStrings, each by ARN. Only the agent reads them, to inject them at task start; the
# application (task role) cannot. With the AWS managed key (aws/ssm) no kms:Decrypt grant is needed.
resource "aws_iam_role_policy" "api_execution_sensitive_settings" {
  name   = "inject-sensitive-settings"
  role   = aws_iam_role.api_execution.id
  policy = module.api_outlet.sensitive_read_policy_json
}

# Task role: what the application itself may do. It reads the ordinary settings of its own outlet, by path,
# and nothing else in Parameter Store: the sensitive settings are in a sibling namespace, not below that path.
resource "aws_iam_role" "api_task" {
  name               = "${local.name}-api-task"
  assume_role_policy = data.aws_iam_policy_document.ecs_tasks_trust.json
}

resource "aws_iam_role_policy" "api_task_outlet" {
  name   = "read-api-outlet"
  role   = aws_iam_role.api_task.id
  policy = module.api_outlet.read_policy_json
}

data "aws_iam_policy_document" "api_task" {
  # Presigned URLs carry the signer's permissions: the task can only write under uploads/.
  statement {
    sid       = "PresignUploads"
    actions   = ["s3:PutObject"]
    resources = ["${aws_s3_bucket.uploads.arn}/uploads/*"]
  }

  statement {
    sid       = "ReadSigningKeys"
    actions   = ["secretsmanager:GetSecretValue"]
    resources = [aws_secretsmanager_secret.share_link_signing_keys.arn]
  }
}

resource "aws_iam_role_policy" "api_task" {
  name   = "api"
  role   = aws_iam_role.api_task.id
  policy = data.aws_iam_policy_document.api_task.json
}

# --- Task definition (the Terraform-owned template) --------------------------------------------

resource "aws_ecs_task_definition" "api" {
  family                   = "${local.name}-api"
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = 256
  memory                   = 512
  execution_role_arn       = aws_iam_role.api_execution.arn
  task_role_arn            = aws_iam_role.api_task.arn

  runtime_platform {
    operating_system_family = "LINUX"
    cpu_architecture        = "X86_64"
  }

  container_definitions = jsonencode([{
    name = "api"
    # Placeholder: CI replaces the image with ${var.ecr_repository_url}:<commit-sha> on deploy.
    image     = "${var.ecr_repository_url}:not-deployed"
    essential = true

    portMappings = [{ containerPort = 8080, protocol = "tcp" }]

    # Bootstrap only: whether and where to read configuration. Everything else is in the outlet.
    environment = [
      { name = "ASPNETCORE_HTTP_PORTS", value = "8080" },
      { name = "ParameterStore__Enabled", value = "true" },
      { name = "ParameterStore__Application", value = var.application },
      { name = "InfrastructureEnvironment", value = var.environment },
    ]

    # Sensitive settings of the outlet, injected by ARN. The configuration provider never sees them.
    secrets = [
      { name = "ConnectionStrings__Documents", valueFrom = module.api_outlet.sensitive_parameter_arns["ConnectionStrings/Documents"] },
    ]

    logConfiguration = {
      logDriver = "awslogs"
      options = {
        awslogs-group         = aws_cloudwatch_log_group.api.name
        awslogs-region        = local.region
        awslogs-stream-prefix = "api"
      }
    }
  }])
}

# --- Networking --------------------------------------------------------------------------------

data "aws_ec2_managed_prefix_list" "cloudfront_origin_facing" {
  name = "com.amazonaws.global.cloudfront.origin-facing"
}

resource "aws_security_group" "alb" {
  name        = "${local.name}-alb"
  description = "Internal ALB reachable from CloudFront VPC origins only"
  vpc_id      = aws_vpc.main.id
}

resource "aws_vpc_security_group_ingress_rule" "alb_from_cloudfront" {
  security_group_id = aws_security_group.alb.id
  prefix_list_id    = data.aws_ec2_managed_prefix_list.cloudfront_origin_facing.id
  ip_protocol       = "tcp"
  from_port         = 80
  to_port           = 80
}

resource "aws_vpc_security_group_egress_rule" "alb_to_api" {
  security_group_id            = aws_security_group.alb.id
  referenced_security_group_id = aws_security_group.api.id
  ip_protocol                  = "tcp"
  from_port                    = 8080
  to_port                      = 8080
}

resource "aws_security_group" "api" {
  name        = "${local.name}-api"
  description = "API tasks"
  vpc_id      = aws_vpc.main.id
}

resource "aws_vpc_security_group_ingress_rule" "api_from_alb" {
  security_group_id            = aws_security_group.api.id
  referenced_security_group_id = aws_security_group.alb.id
  ip_protocol                  = "tcp"
  from_port                    = 8080
  to_port                      = 8080
}

# Tasks call AWS APIs (SSM, Secrets Manager for the signing keys, ECR, CloudWatch) over the internet gateway and the database inside the VPC.
resource "aws_vpc_security_group_egress_rule" "api_https" {
  security_group_id = aws_security_group.api.id
  cidr_ipv4         = "0.0.0.0/0"
  ip_protocol       = "tcp"
  from_port         = 443
  to_port           = 443
}

resource "aws_vpc_security_group_egress_rule" "api_to_database" {
  security_group_id            = aws_security_group.api.id
  referenced_security_group_id = aws_security_group.database.id
  ip_protocol                  = "tcp"
  from_port                    = 5432
  to_port                      = 5432
}

resource "aws_lb" "api" {
  name               = "${local.name}-api"
  internal           = true
  load_balancer_type = "application"
  security_groups    = [aws_security_group.alb.id]
  subnets            = aws_subnet.private[*].id
}

resource "aws_lb_target_group" "api" {
  name        = "${local.name}-api"
  port        = 8080
  protocol    = "HTTP"
  target_type = "ip"
  vpc_id      = aws_vpc.main.id

  health_check {
    path    = "/api/health"
    matcher = "200"
  }
}

resource "aws_lb_listener" "api" {
  load_balancer_arn = aws_lb.api.arn
  port              = 80
  protocol          = "HTTP"

  default_action {
    type             = "forward"
    target_group_arn = aws_lb_target_group.api.arn
  }
}

resource "aws_ecs_service" "api" {
  name            = "api"
  cluster         = aws_ecs_cluster.main.id
  task_definition = aws_ecs_task_definition.api.arn
  desired_count   = 0 # no task can run the placeholder image before the first deployment
  launch_type     = "FARGATE"

  network_configuration {
    subnets          = aws_subnet.public[*].id
    security_groups  = [aws_security_group.api.id]
    assign_public_ip = true
  }

  load_balancer {
    target_group_arn = aws_lb_target_group.api.arn
    container_name   = "api"
    container_port   = 8080
  }

  deployment_circuit_breaker {
    enable   = true
    rollback = true
  }

  lifecycle {
    # CI applies the published task template and desired count together with the artifact.
    ignore_changes = [task_definition, desired_count]
  }

  depends_on = [aws_lb_listener.api]
}
