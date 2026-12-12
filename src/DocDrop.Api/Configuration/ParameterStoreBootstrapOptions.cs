namespace DocDrop.Api.Configuration;

/// <summary>
/// Bootstrap settings read before the rest of the configuration exists. They come from a handful of
/// environment variables set on the ECS task definition. Defaults live in property initializers because
/// these values are needed before any provider (including the object configuration provider) is composed.
/// </summary>
public sealed class ParameterStoreBootstrapOptions
{
    public const string SectionName = "ParameterStore";

    /// <summary>Read the consumer outlet from SSM Parameter Store at startup.</summary>
    public bool Enabled { get; init; }

    public string Application { get; init; } = "docdrop";

    /// <summary>The consumer segment of the outlet path. The API only reads its own outlet.</summary>
    public string Consumer { get; init; } = "api";

    public string GetPath(string infrastructureEnvironment) => $"/{Application}/{infrastructureEnvironment}/{Consumer}/";
}
