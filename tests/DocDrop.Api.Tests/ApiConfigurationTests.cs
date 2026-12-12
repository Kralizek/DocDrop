using DocDrop.Api.Configuration;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace DocDrop.Api.Tests;

public class ApiConfigurationTests
{
    private sealed class RecordingProviders
    {
        public string? ParameterStorePath { get; private set; }
        public string? SigningKeySecretId { get; private set; }
        public TimeSpan? SigningKeyRefresh { get; private set; }

        public Dictionary<string, string?> ParameterStoreValues { get; } = [];
        public Dictionary<string, string?> SecretValues { get; } = [];

        public ConfigurationProviders ToProviders() => new(
            AddParameterStore: (configuration, path) =>
            {
                ParameterStorePath = path;
                configuration.AddInMemoryCollection(ParameterStoreValues);
            },
            AddSigningKeys: (configuration, secretId, refresh) =>
            {
                SigningKeySecretId = secretId;
                SigningKeyRefresh = refresh;
                configuration.AddInMemoryCollection(SecretValues);
            });
    }

    private static IConfiguration Compose(RecordingProviders providers, string environmentName = "Production", params string[] args)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environmentName, Args = args });
        builder.Configuration.AddCommandLine(args); // stands in for the host defaults that precede custom providers

        builder.AddApiConfiguration(args, providers.ToProviders());

        return builder.Configuration;
    }

    [Test]
    public void Code_defaults_apply_when_nothing_else_is_configured()
    {
        var configuration = Compose(new RecordingProviders());

        Assert.Multiple(() =>
        {
            Assert.That(configuration.GetValue<TimeSpan>("Storage:UploadUrlLifetime"), Is.EqualTo(TimeSpan.FromMinutes(5)));
            Assert.That(configuration.GetValue<long>("Uploads:MaxDocumentSizeBytes"), Is.EqualTo(10 * 1024 * 1024));
            Assert.That(configuration.GetValue<bool>("ShareLinks:Enabled"), Is.False);
        });
    }

    [Test]
    public void Parameter_store_is_only_read_when_explicitly_enabled()
    {
        var providers = new RecordingProviders();

        Compose(providers);

        Assert.That(providers.ParameterStorePath, Is.Null);
    }

    [Test]
    public void Infrastructure_environment_override_selects_the_outlet()
    {
        var providers = new RecordingProviders();

        Compose(providers, "Production", "--ParameterStore:Enabled=true", "--InfrastructureEnvironment=Staging",
            "--ParameterStore:Application=sample");

        Assert.That(providers.ParameterStorePath, Is.EqualTo("/sample/staging/api/"));
    }

    [Test]
    public void Execution_environment_is_the_fallback_for_the_infrastructure_environment()
    {
        var providers = new RecordingProviders();

        Compose(providers, "Development", "--ParameterStore:Enabled=true");

        Assert.That(providers.ParameterStorePath, Is.EqualTo("/docdrop/development/api/"));
    }

    [Test]
    public void Outlet_values_override_code_defaults()
    {
        var providers = new RecordingProviders();
        providers.ParameterStoreValues["Uploads:MaxDocumentSizeBytes"] = "2048";

        var configuration = Compose(providers, "Production", "--ParameterStore:Enabled=true");

        Assert.That(configuration.GetValue<long>("Uploads:MaxDocumentSizeBytes"), Is.EqualTo(2048));
    }

    [Test]
    public void Command_line_and_environment_variables_override_the_outlet()
    {
        var providers = new RecordingProviders();
        providers.ParameterStoreValues["Storage:BucketName"] = "from-ssm";

        var configuration = Compose(providers, "Production", "--ParameterStore:Enabled=true", "--Storage:BucketName=from-command-line");

        Assert.That(configuration["Storage:BucketName"], Is.EqualTo("from-command-line"));
    }

    [Test, NonParallelizable]
    public void Environment_variables_override_the_outlet()
    {
        var providers = new RecordingProviders();
        providers.ParameterStoreValues["Storage:UploadUrlLifetime"] = "00:01:00";
        Environment.SetEnvironmentVariable("Storage__UploadUrlLifetime", "00:02:00");

        try
        {
            var configuration = Compose(providers, "Production", "--ParameterStore:Enabled=true");

            Assert.That(configuration.GetValue<TimeSpan>("Storage:UploadUrlLifetime"), Is.EqualTo(TimeSpan.FromMinutes(2)));
        }
        finally
        {
            Environment.SetEnvironmentVariable("Storage__UploadUrlLifetime", null);
        }
    }

    [Test]
    public void Signing_key_secret_identifier_is_delivered_by_the_outlet()
    {
        var providers = new RecordingProviders();
        providers.ParameterStoreValues["ShareLinks:Enabled"] = "true";
        providers.ParameterStoreValues["ShareLinks:SigningKeySecretId"] = "arn:aws:secretsmanager:eu-north-1:123456789012:secret:docdrop/production/api/share-link-signing-keys";
        providers.SecretValues["ShareLinks:SigningKeys:Current"] = "key";

        var configuration = Compose(providers, "Production", "--ParameterStore:Enabled=true");

        Assert.Multiple(() =>
        {
            Assert.That(providers.SigningKeySecretId, Does.EndWith("share-link-signing-keys"));
            Assert.That(providers.SigningKeyRefresh, Is.EqualTo(TimeSpan.FromMinutes(15)), "refresh interval comes from code defaults");
            Assert.That(configuration["ShareLinks:SigningKeys:Current"], Is.EqualTo("key"));
        });
    }

    [Test]
    public void No_secret_provider_without_a_secret_identifier()
    {
        var providers = new RecordingProviders();

        Compose(providers, "Production", "--ParameterStore:Enabled=true", "--ShareLinks:Enabled=true");

        Assert.That(providers.SigningKeySecretId, Is.Null);
    }

    [Test]
    public void Secret_provider_uses_the_effective_settings_and_preserves_explicit_key_overrides()
    {
        var providers = new RecordingProviders();
        providers.ParameterStoreValues["ShareLinks:Enabled"] = "true";
        providers.ParameterStoreValues["ShareLinks:SigningKeySecretId"] = "from-outlet";
        providers.SecretValues["ShareLinks:SigningKeys:Current"] = "from-secret";

        var configuration = Compose(providers, "Production", "--ParameterStore:Enabled=true",
            "--ShareLinks:SigningKeySecretId=override-id", "--ShareLinks:SigningKeyRefreshInterval=00:01:00",
            "--ShareLinks:SigningKeys:Current=override-key");

        Assert.Multiple(() =>
        {
            Assert.That(providers.SigningKeySecretId, Is.EqualTo("override-id"));
            Assert.That(providers.SigningKeyRefresh, Is.EqualTo(TimeSpan.FromMinutes(1)));
            Assert.That(configuration["ShareLinks:SigningKeys:Current"], Is.EqualTo("override-key"));
        });
    }

    [Test]
    public void Disabled_share_links_do_not_fetch_a_published_secret()
    {
        var providers = new RecordingProviders();
        providers.ParameterStoreValues["ShareLinks:Enabled"] = "true";
        providers.ParameterStoreValues["ShareLinks:SigningKeySecretId"] = "from-outlet";

        Compose(providers, "Production", "--ParameterStore:Enabled=true", "--ShareLinks:Enabled=false");

        Assert.That(providers.SigningKeySecretId, Is.Null);
    }
}
