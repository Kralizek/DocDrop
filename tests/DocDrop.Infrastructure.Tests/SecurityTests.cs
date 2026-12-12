using System.Text.RegularExpressions;

namespace DocDrop.Infrastructure.Tests;

public partial class SecurityTests
{
    private static IEnumerable<string> TerraformFiles() =>
        Directory.EnumerateFiles(Path.Combine(Repository.Root, "infra"), "*.tf", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}.terraform{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static string AllTerraform() => string.Join('\n', TerraformFiles().Select(File.ReadAllText));

    [Test]
    public void Only_the_outlet_module_grants_parameter_store_access()
    {
        foreach (var file in TerraformFiles().Where(f => !f.Contains("ssm_outlet", StringComparison.Ordinal)))
        {
            Assert.That(File.ReadAllText(file), Does.Not.Contain("\"ssm:"), file);
        }
    }

    [Test]
    public void Outlet_read_policy_is_scoped_to_one_consumer_path()
    {
        var module = Repository.Read("infra", "modules", "ssm_outlet", "main.tf");

        Assert.Multiple(() =>
        {
            Assert.That(module, Does.Contain("path = \"/${var.application}/${var.environment}/${var.consumer}/\""));
            Assert.That(module, Does.Contain("parameter${local.path}*"));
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
    public void Database_password_never_enters_terraform_state()
    {
        var database = Repository.Read("infra", "environment", "database.tf");

        Assert.Multiple(() =>
        {
            Assert.That(database, Does.Contain("ephemeral \"random_password\""));
            Assert.That(database, Does.Contain("password_wo "));
            Assert.That(database, Does.Contain("secret_string_wo "));
            Assert.That(database, Does.Not.Match(@"\n\s*password\s*="));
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

    [GeneratedRegex(@"[\\/](\.git|bin|obj|\.terraform|node_modules|TestResults)[\\/]")]
    private static partial Regex IgnoredPath();

    // AWS access keys, private keys, GitHub tokens, 1Password service account tokens.
    [GeneratedRegex(@"AKIA[0-9A-Z]{16}|-----BEGIN [A-Z ]*PRIVATE KEY-----|gh[pousr]_[A-Za-z0-9]{36}|ops_[A-Za-z0-9]{40,}")]
    private static partial Regex SecretPattern();
}
