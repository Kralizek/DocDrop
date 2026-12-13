using DocDrop.Api.Configuration;
using DocDrop.Processor.Configuration;

namespace DocDrop.Infrastructure.Tests;

/// <summary>
/// Terraform keys and application configuration keys are intentionally coupled. These tests make the
/// coupling explicit: every published key must be read by its consumer, and every setting a consumer
/// requires must be published.
/// </summary>
public class OutletContractTests
{
    private static readonly string Outlets = Repository.Read("infra", "environment", "outlets.tf");

    // "  settings = {" with its indentation, so that it does not match "sensitive_settings = {".
    private static string OutletBlock(string module, string map = "settings") =>
        Repository.Block(Repository.Block(Outlets, $"module \"{module}\""), $"\n  {map} = {{");

    private static IReadOnlyList<string> OutletKeys(string module, string map = "settings") =>
        Repository.MapKeys(OutletBlock(module, map))
            .Select(key => key.Replace('/', ':'))
            .ToList();

    private static readonly string[] ApiKeys =
    [
        .. Repository.BindableKeys(typeof(StorageOptions), StorageOptions.SectionName),
        .. Repository.BindableKeys(typeof(UploadPolicyOptions), UploadPolicyOptions.SectionName),
        .. Repository.BindableKeys(typeof(CognitoOptions), CognitoOptions.SectionName),
        .. Repository.BindableKeys(typeof(ShareLinkOptions), ShareLinkOptions.SectionName),
    ];

    [Test]
    public void Every_api_outlet_key_is_bound_by_the_api()
    {
        Assert.That(OutletKeys("api_outlet"), Is.SubsetOf(ApiKeys));
    }

    [TestCase("Storage:BucketName")]
    [TestCase("Authentication:Authority")]
    [TestCase("Authentication:ClientId")]
    public void Settings_the_api_requires_at_startup_are_published(string key)
    {
        Assert.That(OutletKeys("api_outlet"), Does.Contain(key));
    }

    [Test]
    public void Api_outlet_sensitive_keys_are_read_by_the_api()
    {
        // The API reads ConnectionStrings:Documents through GetDocumentsConnectionString().
        Assert.That(OutletKeys("api_outlet", "sensitive_settings"), Is.EqualTo(new[] { $"ConnectionStrings:{DocDrop.Documents.Persistence.DocumentsDatabase.ConnectionStringName}" }));
    }

    [Test]
    public void Every_api_sensitive_setting_is_injected_by_ecs_under_its_own_key_and_nothing_else_is()
    {
        var container = Repository.Block(Repository.Read("infra", "environment", "api.tf"), "container_definitions = jsonencode([{");
        var injected = System.Text.RegularExpressions.Regex.Matches(container, """\{ name = "(?<name>[A-Za-z0-9_]+)", valueFrom = module\.api_outlet\.sensitive_parameter_arns\["(?<key>[A-Za-z0-9/]+)"\] \}""")
            .Select(m => (m.Groups["name"].Value, m.Groups["key"].Value))
            .ToList();
        var expected = Repository.MapKeys(OutletBlock("api_outlet", "sensitive_settings"))
            .Select(key => (key.Replace("/", "__", StringComparison.Ordinal), key));

        Assert.Multiple(() =>
        {
            Assert.That(injected, Is.EquivalentTo(expected));
            Assert.That(container.Split('\n').Count(line => line.Contains("valueFrom", StringComparison.Ordinal)), Is.EqualTo(injected.Count), "every secret comes from the outlet");
        });
    }

    [Test]
    public void Api_outlet_ordinary_settings_publish_no_secret_values()
    {
        var settings = OutletBlock("api_outlet");

        Assert.Multiple(() =>
        {
            Assert.That(settings, Does.Not.Contain("secret_string"));
            Assert.That(settings, Does.Not.Contain("random_"));
            Assert.That(settings, Does.Not.Contain("password"));
            Assert.That(settings, Does.Not.Contain("connection_string"));
        });
    }

    [Test]
    public void Every_processor_variable_is_bound_by_the_processor()
    {
        var processor = Repository.Read("infra", "environment", "processor.tf");
        var variables = Repository.MapKeys(Repository.Block(processor, "processor_environment = merge("))
            .Concat(["Scanner__ApiKey"]) // the conditional map merged when the scanner is enabled
            .Select(key => key.Replace("__", ":", StringComparison.Ordinal));

        string[] processorKeys =
        [
            .. Repository.BindableKeys(typeof(ProcessorStorageOptions), ProcessorStorageOptions.SectionName),
            .. Repository.BindableKeys(typeof(ProcessingOptions), ProcessingOptions.SectionName),
            .. Repository.BindableKeys(typeof(ScannerOptions), ScannerOptions.SectionName),
            "ConnectionStrings:Documents", // read by Function through GetConnectionString("Documents")
        ];

        Assert.That(variables, Is.SubsetOf(processorKeys));
    }

    [Test]
    public void Processor_receives_its_credentials_directly_and_retrieves_nothing_at_runtime()
    {
        var processor = Repository.Read("infra", "environment", "processor.tf");
        var environment = Repository.Block(processor, "locals {");

        Assert.Multiple(() =>
        {
            Assert.That(environment, Does.Contain("ConnectionStrings__Documents     = local.database_connection_string"));
            Assert.That(environment, Does.Contain("{ Scanner__ApiKey = data.onepassword_item.scanner[0].password }"));
            Assert.That(environment, Does.Not.Contain("SecretId"));
            Assert.That(processor, Does.Not.Contain("secretsmanager:"));
            Assert.That(processor, Does.Not.Contain("ssm:"));
        });
    }

    [Test]
    public void Migrator_receives_exactly_the_connection_string_it_reads()
    {
        var migrator = Repository.Read("infra", "environment", "migrator.tf");
        var container = Repository.Block(migrator, "container_definitions = jsonencode([{");
        var injected = System.Text.RegularExpressions.Regex.Matches(container, """name = "(?<key>[A-Za-z0-9_]+)", value""")
            .Select(m => m.Groups["key"].Value.Replace("__", ":", StringComparison.Ordinal));

        Assert.Multiple(() =>
        {
            // Read by tools/DocDrop.DataMigrator through GetDocumentsConnectionString(); it reads no other setting.
            Assert.That(injected, Is.EqualTo(new[] { $"ConnectionStrings:{DocDrop.Documents.Persistence.DocumentsDatabase.ConnectionStringName}" }));
            Assert.That(container, Does.Not.Contain("environment = ["), "no bootstrap variables: the migrator reads no outlet");
        });
    }

    [Test]
    public void AppHost_delivers_the_same_migrator_contract_and_gates_the_consumers_on_it()
    {
        var appHost = Repository.Read("tools", "DocDrop.AppHost", "AppHost.cs");
        var migrator = appHost[appHost.IndexOf("var migrator =", StringComparison.Ordinal)..appHost.IndexOf("var api =", StringComparison.Ordinal)];

        Assert.Multiple(() =>
        {
            Assert.That(migrator, Does.Contain(".WithReference(database)").And.Contain(".WaitFor(database)"));
            Assert.That(migrator, Does.Not.Contain("WithEnvironment"), "the database reference is the whole contract");
            Assert.That(System.Text.RegularExpressions.Regex.Count(appHost, @"\.WaitForCompletion\(migrator\)"), Is.EqualTo(2), "API and processor");
            Assert.That(appHost, Does.Not.Contain("ApplySchemaOnStartup"));
        });
    }

    [Test]
    public void Processor_receives_the_same_upload_limit_decision_as_the_api_and_the_browser()
    {
        var processor = Repository.Read("infra", "environment", "processor.tf");

        Assert.Multiple(() =>
        {
            Assert.That(processor, Does.Contain("Processing__MaxDocumentSizeBytes = tostring(var.max_document_size_bytes)"));
            Assert.That(Outlets, Does.Contain("\"Uploads/MaxDocumentSizeBytes\"  = tostring(var.max_document_size_bytes)"));
            Assert.That(Outlets, Does.Contain("MaxDocumentSizeBytes = var.max_document_size_bytes"));
        });
    }

    [Test]
    public void AppHost_reads_exactly_what_the_apphost_outlet_publishes()
    {
        var appHost = Repository.Read("tools", "DocDrop.AppHost", "AppHost.cs");
        var read = System.Text.RegularExpressions.Regex.Matches(appHost, """shared\["(?<key>[^"]+)"\]""")
            .Select(m => m.Groups["key"].Value)
            .Distinct()
            .Order();

        Assert.That(read, Is.EquivalentTo(OutletKeys("apphost_outlet")));
    }

    [Test]
    public void Browser_contract_contains_public_identifiers_only()
    {
        var frontend = Repository.Block(Outlets, "frontend_settings = {");

        // Keys read by src/DocDrop.Frontend (Program.cs, Configuration/FrontendOptions.cs).
        Assert.Multiple(() =>
        {
            Assert.That(Repository.MapKeys(frontend), Is.EquivalentTo(new[] { "Api", "BaseUrl", "Authentication", "Authority", "ClientId", "Uploads", "MaxDocumentSizeBytes" }));
            Assert.That(frontend, Does.Not.Contain("secretsmanager"));
            Assert.That(frontend, Does.Not.Contain("password"));
            Assert.That(frontend, Does.Not.Contain("client_secret"));
        });
    }

    [Test]
    public void Deploy_workflow_uses_the_published_environment_and_shared_artifact_contracts()
    {
        var deployment = Repository.Read("infra", "environment", "deployment.tf");
        var published = Repository.MapKeys(Repository.Block(deployment, "deployment_variables = {"));
        var shared = Repository.Read("infra", "shared", "main.tf");
        var artifactVariables = Repository.MapKeys(Repository.Block(shared, "build_variables = {")).Where(key => key != "BUILD_ROLE_ARN");
        var workflow = Repository.Read(".github", "workflows", "deploy.yml");
        var consumed = System.Text.RegularExpressions.Regex.Matches(workflow, @"\bvars\.(?<key>[A-Z_]+)")
            .Select(match => match.Groups["key"].Value)
            .Distinct();

        Assert.That(consumed, Is.EquivalentTo(published.Concat(artifactVariables)));
    }
}
