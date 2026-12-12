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
    public void Composition_survives_secret_identifiers_being_read_before_the_final_build()
    {
        // Regression: the object provider's source can only be loaded once, so composing must not
        // build the same builder twice. Found by running the function in the Aspire Lambda emulator.
        Set("Scanner__Enabled", "false");

        Assert.That(() => new ConfigurationBuilder().AddProcessorConfiguration().Build(), Throws.Nothing);
    }

    [Test]
    public void No_secret_is_fetched_without_an_identifier()
    {
        // A connection string delivered directly (as the AppHost does) needs no Secrets Manager call.
        Set("ConnectionStrings__Documents", "Host=localhost");

        var builder = new ConfigurationBuilder().AddProcessorConfiguration();

        Assert.That(builder.Sources.Select(s => s.GetType().Name), Has.None.Contains("SecretsManager"));
    }

    [Test]
    public void Scanner_secret_is_not_fetched_while_the_scanner_is_disabled()
    {
        Set("Scanner__Enabled", "false");
        Set("Scanner__CredentialsSecretId", "arn:aws:secretsmanager:eu-north-1:123456789012:secret:scanner");

        var builder = new ConfigurationBuilder().AddProcessorConfiguration();

        Assert.That(builder.Sources.Select(s => s.GetType().Name), Has.None.Contains("SecretsManager"));
    }

    [Test]
    public void Known_secrets_are_registered_by_identifier_and_followed_by_environment_variables()
    {
        Set("Database__CredentialsSecretId", "arn:aws:secretsmanager:eu-north-1:123456789012:secret:database");
        Set("Scanner__Enabled", "true");
        Set("Scanner__CredentialsSecretId", "arn:aws:secretsmanager:eu-north-1:123456789012:secret:scanner");

        var builder = new ConfigurationBuilder().AddProcessorConfiguration();
        var sources = builder.Sources.Select(s => s.GetType().Name).ToList();

        Assert.Multiple(() =>
        {
            Assert.That(sources.Count(name => name.Contains("SecretsManager", StringComparison.Ordinal)), Is.EqualTo(2));
            Assert.That(sources[^1], Does.Contain("EnvironmentVariables"), "environment variables keep the highest precedence");
        });
    }
}
