using Kralizek.Extensions.Configuration;

using Microsoft.Extensions.Configuration;

namespace DocDrop.Processor.Configuration;

public static class ProcessorConfiguration
{
    public static object Defaults() => new
    {
        Storage = new { ForcePathStyle = false },
        Processing = new { MaxDocumentSizeBytes = 10 * 1024 * 1024 },
        Scanner = new { Enabled = false },
    };

    /// <summary>
    /// The same composition model as the API, with a different delivery mechanism: Terraform writes ordinary
    /// settings straight into the function's environment variables, so there is no Parameter Store call
    /// during a cold start. Only secrets are fetched, by identifiers that arrive as ordinary settings.
    /// </summary>
    public static IConfigurationBuilder AddProcessorConfiguration(this IConfigurationBuilder configuration)
    {
        configuration.AddObjectAsFallback(Defaults());
        configuration.AddEnvironmentVariables();

        // Secret identifiers are delivered as environment variables. Read them from a separate builder:
        // the object provider's stream-based source cannot be loaded by more than one Build().
        var delivered = new ConfigurationBuilder().AddEnvironmentVariables().Build();

        if (delivered["Database:CredentialsSecretId"] is { Length: > 0 } databaseSecretId)
        {
            // {"Documents": "Host=...;Password=..."} → ConnectionStrings:Documents
            configuration.AddSecretsManagerKnownSecret(databaseSecretId, options =>
            {
                options.KeyMapping.PrefixJsonKeysWithSecretName = false;
                options.KeyMapping.TargetSection = "ConnectionStrings";
            });
        }

        if (delivered.GetValue<bool>("Scanner:Enabled") && delivered["Scanner:CredentialsSecretId"] is { Length: > 0 } scannerSecretId)
        {
            // {"ApiKey": "..."} → Scanner:ApiKey
            configuration.AddSecretsManagerKnownSecret(scannerSecretId, options =>
            {
                options.KeyMapping.PrefixJsonKeysWithSecretName = false;
                options.KeyMapping.TargetSection = "Scanner";
            });
        }

        // Restore environment-variable precedence over the custom providers above.
        configuration.AddEnvironmentVariables();

        return configuration;
    }
}
