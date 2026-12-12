namespace DocDrop.Api.Configuration;

/// <summary>
/// The infrastructure environment selects which provisioned environment (and therefore which
/// configuration outlet) the process reads. It is deliberately separate from the execution
/// environment (<see cref="IHostEnvironment.EnvironmentName"/>), which only acts as a fallback.
/// </summary>
public static class InfrastructureEnvironment
{
    public const string ConfigurationKey = "InfrastructureEnvironment";

    public static string Resolve(IConfiguration configuration, IHostEnvironment hostEnvironment)
    {
        var configured = configuration[ConfigurationKey];

        var name = string.IsNullOrWhiteSpace(configured) ? hostEnvironment.EnvironmentName : configured;

        return name.Trim().ToLowerInvariant();
    }
}
