using Kralizek.Extensions.Configuration;

namespace DocDrop.Api.Configuration;

public static class ApiConfiguration
{
    /// <summary>
    /// Composes the API configuration:
    /// code defaults (lowest) → host defaults → SSM outlet → environment variables and command line
    /// → signing keys → environment variables and command line again (highest).
    /// </summary>
    public static IHostApplicationBuilder AddApiConfiguration(this IHostApplicationBuilder builder, string[] args) =>
        builder.AddApiConfiguration(args, ConfigurationProviders.Aws);

    internal static IHostApplicationBuilder AddApiConfiguration(this IHostApplicationBuilder builder, string[] args, ConfigurationProviders providers)
    {
        var configuration = builder.Configuration;

        // 1. Code-owned defaults, inserted below every other source.
        configuration.AddObjectAsFallback(ApiDefaults.Create());

        // 2. Bootstrap: a few environment variables decide whether and where to read the outlet.
        var bootstrap = configuration.GetSection(ParameterStoreBootstrapOptions.SectionName).Get<ParameterStoreBootstrapOptions>()
                        ?? new ParameterStoreBootstrapOptions();

        if (bootstrap.Enabled)
        {
            var infrastructureEnvironment = InfrastructureEnvironment.Resolve(configuration, builder.Environment);

            // Individual hierarchical parameters: /docdrop/{environment}/api/Storage/BucketName → Storage:BucketName.
            // Read once at startup; stable for the lifetime of the task.
            providers.AddParameterStore(configuration, bootstrap.GetPath(infrastructureEnvironment));
        }

        // Resolve overrides before using ordinary settings to select or configure the secret provider.
        configuration.AddEnvironmentVariables();
        configuration.AddCommandLine(args);

        // Only the independently rotated signing key refreshes. Disabled share links need no secret.
        if (configuration.GetValue<bool>("ShareLinks:Enabled") &&
            configuration["ShareLinks:SigningKeySecretId"] is { Length: > 0 } signingKeySecretId)
        {
            var refreshInterval = configuration.GetValue<TimeSpan?>("ShareLinks:SigningKeyRefreshInterval");
            providers.AddSigningKeys(configuration, signingKeySecretId, refreshInterval);

            // The last provider wins; keep explicit overrides above secret values too.
            configuration.AddEnvironmentVariables();
            configuration.AddCommandLine(args);
        }

        return builder;
    }
}

/// <summary>The two AWS-backed providers, replaceable in tests.</summary>
internal sealed record ConfigurationProviders(
    Action<IConfigurationBuilder, string> AddParameterStore,
    Action<IConfigurationBuilder, string, TimeSpan?> AddSigningKeys)
{
    public static ConfigurationProviders Aws { get; } = new(
        AddParameterStore: (configuration, path) => configuration.AddSystemsManager(source =>
        {
            source.Path = path;
            source.Optional = false;
        }),
        AddSigningKeys: (configuration, secretId, refreshInterval) => configuration.AddSecretsManagerKnownSecret(secretId, options =>
        {
            // {"Current": "...", "Previous": "..."} → ShareLinks:SigningKeys:Current / :Previous
            options.KeyMapping.PrefixJsonKeysWithSecretName = false;
            options.KeyMapping.TargetSection = "ShareLinks:SigningKeys";
            options.ReloadInterval = refreshInterval;
        }));
}
