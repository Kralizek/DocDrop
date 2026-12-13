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
    /// The same composition model as the API, with a different delivery mechanism: Terraform writes the
    /// function's configuration straight into its environment variables, including the connection string
    /// and the optional scanner key. Neither changes independently of provisioning, so a cold start makes
    /// no Parameter Store or Secrets Manager call.
    /// </summary>
    public static IConfigurationBuilder AddProcessorConfiguration(this IConfigurationBuilder configuration)
    {
        configuration.AddObjectAsFallback(Defaults());
        configuration.AddEnvironmentVariables();

        return configuration;
    }
}
