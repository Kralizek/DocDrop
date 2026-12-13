using DocDrop.Processor.Configuration;

using Microsoft.Extensions.Configuration;

namespace DocDrop.Processor.Tests;

[NonParallelizable]
public class ProcessorConfigurationTests
{
    private readonly List<string> variables = [];

    private void Set(string name, string value)
    {
        variables.Add(name);
        Environment.SetEnvironmentVariable(name, value);
    }

    [TearDown]
    public void Clear()
    {
        variables.ForEach(name => Environment.SetEnvironmentVariable(name, null));
        variables.Clear();
    }

    [Test]
    public void Code_defaults_apply_without_environment_variables()
    {
        var configuration = new ConfigurationBuilder().AddProcessorConfiguration().Build();

        Assert.Multiple(() =>
        {
            Assert.That(configuration.GetValue<long>("Processing:MaxDocumentSizeBytes"), Is.EqualTo(10 * 1024 * 1024));
            Assert.That(configuration.GetValue<bool>("Scanner:Enabled"), Is.False);
        });
    }

    [Test]
    public void Terraform_injected_environment_variables_override_defaults()
    {
        Set("Processing__MaxDocumentSizeBytes", "4096");
        Set("Storage__BucketName", "docdrop-test-uploads");

        var configuration = new ConfigurationBuilder().AddProcessorConfiguration().Build();

        Assert.Multiple(() =>
        {
            Assert.That(configuration.GetValue<long>("Processing:MaxDocumentSizeBytes"), Is.EqualTo(4096));
            Assert.That(configuration["Storage:BucketName"], Is.EqualTo("docdrop-test-uploads"));
        });
    }

    [Test]
    public void Terraform_injected_credentials_bind_from_environment_variables()
    {
        Set("ConnectionStrings__Documents", "Host=database.internal;Password=from-terraform");
        Set("Scanner__Enabled", "true");
        Set("Scanner__ApiKey", "from-1password");

        var configuration = new ConfigurationBuilder().AddProcessorConfiguration().Build();

        Assert.Multiple(() =>
        {
            Assert.That(configuration.GetConnectionString("Documents"), Is.EqualTo("Host=database.internal;Password=from-terraform"));
            Assert.That(configuration.GetValue<bool>("Scanner:Enabled"), Is.True);
            Assert.That(configuration["Scanner:ApiKey"], Is.EqualTo("from-1password"));
        });
    }

    [Test]
    public void Composition_registers_no_runtime_secret_or_parameter_provider()
    {
        // Even with settings that once selected secret lookups, initialization reads nothing remotely.
        Set("Database__CredentialsSecretId", "arn:aws:secretsmanager:eu-north-1:123456789012:secret:database");
        Set("Scanner__Enabled", "true");
        Set("Scanner__CredentialsSecretId", "arn:aws:secretsmanager:eu-north-1:123456789012:secret:scanner");

        var sources = new ConfigurationBuilder().AddProcessorConfiguration().Sources.Select(s => s.GetType().Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(sources, Has.Count.EqualTo(2), string.Join(", ", sources));
            Assert.That(sources, Has.None.Contains("SecretsManager").And.None.Contains("SystemsManager"));
            Assert.That(sources[^1], Does.Contain("EnvironmentVariables"), "environment variables keep the highest precedence");
        });
    }
}
