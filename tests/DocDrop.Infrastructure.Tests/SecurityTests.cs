using System.Text.RegularExpressions;

namespace DocDrop.Infrastructure.Tests;

public partial class SecurityTests
{
    private static IEnumerable<string> TerraformFiles() =>
        Directory.EnumerateFiles(Path.Combine(Repository.Root, "infra"), "*.tf", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}.terraform{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static string AllTerraform() => string.Join('\n', TerraformFiles().Select(File.ReadAllText));

    [Test]
    public void Parameter_store_access_is_the_outlet_policies_plus_the_migrators_one_parameter()
    {
        var api = Repository.Read("infra", "environment", "api.tf");

        foreach (var file in TerraformFiles().Where(f => !f.Contains("ssm_outlet", StringComparison.Ordinal) && !f.EndsWith("migrator.tf", StringComparison.Ordinal)))
        {
            Assert.That(File.ReadAllText(file), Does.Not.Contain("\"ssm:"), file);
        }

        Assert.Multiple(() =>
        {
            // The application reads its ordinary settings by path; the agent injects the sensitive ones by ARN.
            Assert.That(Repository.Block(api, "resource \"aws_iam_role_policy\" \"api_task_outlet\""), Does.Contain("role   = aws_iam_role.api_task.id").And.Contain("policy = module.api_outlet.read_policy_json"));
            Assert.That(Repository.Block(api, "resource \"aws_iam_role_policy\" \"api_execution_sensitive_settings\""), Does.Contain("role   = aws_iam_role.api_execution.id").And.Contain("policy = module.api_outlet.sensitive_read_policy_json"));
            Assert.That(api.Split('\n').Count(line => line.Contains("sensitive_read_policy_json", StringComparison.Ordinal)), Is.EqualTo(1), "only the execution role");

            // The migrator's execution role reads exactly the connection string, not the API outlet's sensitive policy.
            var grants = SsmStatement().Matches(Repository.Read("infra", "environment", "migrator.tf")).Select(m => (m.Groups["actions"].Value, m.Groups["resources"].Value));
            Assert.That(grants, Is.EqualTo(new[] { ("[\"ssm:GetParameters\"]", "[local.migrator_connection_string_arn]") }));
        });
    }

    [Test]
    public void Database_connection_string_is_a_sensitive_setting_of_the_api_outlet_injected_by_arn()
    {
        var api = Repository.Read("infra", "environment", "api.tf");
        var migrator = Repository.Read("infra", "environment", "migrator.tf");
        var outlet = Repository.Block(Repository.Read("infra", "environment", "outlets.tf"), "module \"api_outlet\"");

        Assert.Multiple(() =>
        {
            Assert.That(Repository.Block(outlet, "sensitive_settings = {"), Does.Contain("\"ConnectionStrings/Documents\" = local.database_connection_string"));
            Assert.That(Repository.Block(outlet, "\n  settings = {"), Does.Not.Contain("database_connection_string"));
            Assert.That(api, Does.Contain("{ name = \"ConnectionStrings__Documents\", valueFrom = module.api_outlet.sensitive_parameter_arns[\"ConnectionStrings/Documents\"] }"));
            Assert.That(migrator, Does.Contain("migrator_connection_string_arn = module.api_outlet.sensitive_parameter_arns[\"ConnectionStrings/Documents\"]"));
            Assert.That(migrator, Does.Contain("{ name = \"ConnectionStrings__Documents\", valueFrom = local.migrator_connection_string_arn }"));

            // Every SSM parameter is published through the outlet module: no standalone parameter resources.
            foreach (var file in TerraformFiles().Where(f => !f.Contains("ssm_outlet", StringComparison.Ordinal)))
            {
                Assert.That(File.ReadAllText(file), Does.Not.Contain("resource \"aws_ssm_parameter\""), file);
            }
        });
    }

    [Test]
    public void Outlet_module_publishes_sensitive_settings_as_secure_strings_in_a_sibling_namespace()
    {
        var module = Repository.Read("infra", "modules", "ssm_outlet", "main.tf");
        var sensitive = Repository.Block(module, "resource \"aws_ssm_parameter\" \"sensitive_setting\"");

        Assert.Multiple(() =>
        {
            Assert.That(module, Does.Contain("sensitive_path = \"/${var.application}/${var.environment}/secure/${var.consumer}/\""));
            Assert.That(sensitive, Does.Contain("type   = \"SecureString\"").And.Contain("name   = \"${local.sensitive_path}${each.key}\""));
            Assert.That(Repository.Block(module, "resource \"aws_ssm_parameter\" \"setting\""), Does.Contain("type  = \"String\""));
            Assert.That(Repository.Block(module, "data \"aws_iam_policy_document\" \"read\""), Does.Not.Contain("sensitive"), "the ordinary policy never names the sensitive namespace");
            Assert.That(Repository.Read("infra", "modules", "ssm_outlet", "variables.tf"), Does.Contain("sensitive   = true"));
        });
    }

    [Test]
    public void Sensitive_values_reach_no_terraform_output_and_no_github_variable()
    {
        var outputs = string.Join('\n', TerraformFiles().Where(f => f.EndsWith("outputs.tf", StringComparison.Ordinal)).Select(File.ReadAllText));
        var deployment = Repository.Read("infra", "environment", "deployment.tf");
        string[] sensitive = ["sensitive_settings", "database_connection_string", "random_password", "onepassword_item", "signing_key_seed", "nonsensitive("];

        Assert.Multiple(() =>
        {
            foreach (var name in sensitive)
            {
                Assert.That(outputs, Does.Not.Contain(name), "outputs");
                Assert.That(Repository.Block(deployment, "deployment_variables = {"), Does.Not.Contain(name), "GitHub variables");
            }

            Assert.That(Repository.Read("infra", "shared", "main.tf"), Does.Not.Contain("nonsensitive("));
        });
    }

    [Test]
    public void Secrets_manager_holds_only_the_independently_rotated_signing_keys()
    {
        var secrets = SecretResource().Matches(AllTerraform()).Select(m => m.Groups["name"].Value);
        var grants = SecretsManagerStatement().Matches(AllTerraform()).Select(m => m.Groups["resources"].Value);

        Assert.Multiple(() =>
        {
            Assert.That(secrets, Is.EqualTo(new[] { "share_link_signing_keys" }));
            Assert.That(grants, Is.EqualTo(new[] { "[aws_secretsmanager_secret.share_link_signing_keys.arn]" }));
            Assert.That(AllTerraform(), Does.Not.Contain("com.amazonaws.${local.region}.secretsmanager"), "no Secrets Manager endpoint for the processor");
        });
    }

    [Test]
    public void Outlet_read_policy_is_scoped_to_one_consumer_path()
    {
        var module = Repository.Read("infra", "modules", "ssm_outlet", "main.tf");

        Assert.Multiple(() =>
        {
            Assert.That(module, Does.Contain("path           = \"/${var.application}/${var.environment}/${var.consumer}/\""));
            Assert.That(module, Does.Contain("${local.parameter_arn_prefix}${local.path}*"));
            Assert.That(module, Does.Not.Contain("parameter/*"));
        });
    }

    [Test]
    public void Wildcard_resources_are_limited_to_actions_without_resource_level_permissions()
    {
        var wildcards = WildcardStatement().Matches(AllTerraform()).Select(m => m.Groups["actions"].Value).ToList();

        Assert.That(wildcards, Is.EquivalentTo(new[]
        {
            """["ecr:GetAuthorizationToken"]""",
            """["ecs:DescribeTaskDefinition", "ecs:RegisterTaskDefinition"]""",
        }));
    }

    [Test]
    public void The_deploy_role_can_only_run_the_migrator_and_pass_its_execution_role()
    {
        var deployment = Repository.Read("infra", "environment", "deployment.tf");
        // A policy statement: from its sid to the closing brace at statement indentation.
        string Statement(string sid)
        {
            var start = deployment.IndexOf($"sid       = \"{sid}\"", StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0), sid);
            return deployment[start..deployment.IndexOf("\n  }", start, StringComparison.Ordinal)];
        }

        var run = Statement("RunMigrator");

        Assert.Multiple(() =>
        {
            Assert.That(deployment.Split('\n').Count(line => line.Contains("\"ecs:RunTask\"", StringComparison.Ordinal)), Is.EqualTo(1));
            Assert.That(run, Does.Contain("task-definition/${aws_ecs_task_definition.migrator.family}:*"));
            Assert.That(run, Does.Contain("variable = \"ecs:cluster\"").And.Contain("values   = [aws_ecs_cluster.main.arn]"));
            Assert.That(Statement("PassTaskRoles"), Does.Contain("aws_iam_role.migrator_execution.arn").And.Contain("ecs-tasks.amazonaws.com"));
            Assert.That(Statement("WatchMigrator"), Does.Contain("task/${aws_ecs_cluster.main.name}/*"));
        });
    }

    [Test]
    public void Migrator_customer_managed_key_decryption_is_limited_to_ssm_and_the_connection_string()
    {
        var migrator = Repository.Read("infra", "environment", "migrator.tf");
        var policy = Repository.Block(migrator, "data \"aws_iam_policy_document\" \"migrator_execution_connection_string\"");

        Assert.Multiple(() =>
        {
            Assert.That(policy, Does.Contain("actions   = [\"kms:Decrypt\"]").And.Contain("resources = [statement.value]"));
            Assert.That(policy, Does.Contain("variable = \"kms:ViaService\"").And.Contain("values   = [\"ssm.${local.region}.amazonaws.com\"]"));
            Assert.That(policy, Does.Contain("variable = \"kms:EncryptionContext:PARAMETER_ARN\"").And.Contain("values   = [local.migrator_connection_string_arn]"));
        });
    }

    [Test]
    public void Processor_deploy_updates_only_unqualified_function_code()
    {
        var processor = Repository.Read("infra", "environment", "processor.tf");
        var deployment = Repository.Read("infra", "environment", "deployment.tf");
        var workflow = Repository.Read(".github", "workflows", "deploy.yml");

        Assert.Multiple(() =>
        {
            Assert.That(processor, Does.Not.Contain("aws_lambda_alias"));
            Assert.That(processor, Does.Not.Match(@"\bpublish\s*=\s*true"));
            Assert.That(Repository.Block(processor, "resource \"aws_lambda_event_source_mapping\" \"processor\""),
                Does.Match(@"function_name\s*=\s*aws_lambda_function\.processor\.arn"));
            Assert.That(deployment, Does.Contain("actions   = [\"lambda:GetFunctionConfiguration\", \"lambda:UpdateFunctionCode\"]"));
            Assert.That(deployment, Does.Not.Contain("lambda:PublishVersion").And.Not.Contain("lambda:UpdateAlias").And.Not.Contain("lambda:ListVersionsByFunction"));
            Assert.That(deployment, Does.Not.Contain("PROCESSOR_ALIAS"));
            Assert.That(workflow, Does.Not.Contain("PROCESSOR_ALIAS").And.Not.Contain("publish-version").And.Not.Contain("update-alias"));
            Assert.That(workflow, Does.Contain("aws lambda update-function-code").And.Contain("processor/$VERSION.zip").And.Contain("aws lambda wait function-updated-v2"));
        });
    }

    [Test]
    public void The_migrator_has_no_task_role_and_no_route_through_a_nat_gateway()
    {
        var migrator = Repository.Read("infra", "environment", "migrator.tf");

        Assert.Multiple(() =>
        {
            Assert.That(Repository.Block(migrator, "resource \"aws_ecs_task_definition\" \"migrator\""), Does.Not.Contain("task_role_arn"));
            Assert.That(AllTerraform(), Does.Not.Contain("aws_nat_gateway"));
            Assert.That(AllTerraform(), Does.Not.Contain("vpc_endpoint_type = \"Interface\""));
        });
    }

    [Test]
    public void Deploy_roles_trust_one_github_environment_and_build_role_trusts_main_only()
    {
        var terraform = AllTerraform();

        Assert.Multiple(() =>
        {
            Assert.That(terraform, Does.Contain("repo:${local.repository}:environment:${var.environment}"));
            Assert.That(terraform, Does.Contain("repo:${local.repository}:ref:refs/heads/main"));
            Assert.That(terraform, Does.Not.Contain("repo:${local.repository}:*"));
        });
    }

    [Test]
    public void Upload_bucket_blocks_public_access()
    {
        var storage = Repository.Read("infra", "environment", "storage.tf");
        var block = Repository.Block(storage, "resource \"aws_s3_bucket_public_access_block\" \"uploads\"");

        Assert.That(block.Split('\n').Count(line => line.Contains("= true", StringComparison.Ordinal)), Is.EqualTo(4));
    }

    [Test]
    public void Signing_key_seed_never_enters_terraform_state()
    {
        var secrets = Repository.Read("infra", "environment", "secrets.tf");

        Assert.Multiple(() =>
        {
            Assert.That(secrets, Does.Contain("ephemeral \"random_bytes\" \"signing_key_seed\""));
            Assert.That(secrets, Does.Contain("secret_string_wo "));
            Assert.That(secrets, Does.Not.Match(@"\n\s*secret_string\s*="));
        });
    }

    [Test]
    public void No_credentials_are_committed()
    {
        var suspicious = Directory.EnumerateFiles(Repository.Root, "*", SearchOption.AllDirectories)
            .Where(path => !IgnoredPath().IsMatch(path))
            .Where(path => new FileInfo(path).Length < 1_000_000)
            .SelectMany(path => SecretPattern().Matches(File.ReadAllText(path)).Select(m => $"{Path.GetRelativePath(Repository.Root, path)}: {m.Value}"))
            .ToList();

        Assert.That(suspicious, Is.Empty);
    }

    [GeneratedRegex("""actions\s*=\s*(?<actions>\[[^\]]*\])\s*\n\s*resources\s*=\s*\["\*"\]""")]
    private static partial Regex WildcardStatement();

    [GeneratedRegex("""actions\s*=\s*(?<actions>\["ssm:[^\]]*\])\s*\n\s*resources\s*=\s*(?<resources>\[[^\]]*\])""")]
    private static partial Regex SsmStatement();

    [GeneratedRegex("""actions\s*=\s*\["secretsmanager:[^\]]*\]\s*\n\s*resources\s*=\s*(?<resources>\[[^\]]*\])""")]
    private static partial Regex SecretsManagerStatement();

    [GeneratedRegex(@"resource\s+""aws_secretsmanager_secret""\s+""(?<name>[a-z_]+)""")]
    private static partial Regex SecretResource();

    [GeneratedRegex(@"[\\/](\.git|bin|obj|\.terraform|node_modules|TestResults)[\\/]")]
    private static partial Regex IgnoredPath();

    // AWS access keys, private keys, GitHub tokens, 1Password service account tokens.
    [GeneratedRegex(@"AKIA[0-9A-Z]{16}|-----BEGIN [A-Z ]*PRIVATE KEY-----|gh[pousr]_[A-Za-z0-9]{36}|ops_[A-Za-z0-9]{40,}")]
    private static partial Regex SecretPattern();
}
