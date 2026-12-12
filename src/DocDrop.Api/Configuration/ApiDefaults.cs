namespace DocDrop.Api.Configuration;

/// <summary>
/// Code owns defaults. They are registered with the object configuration provider at the lowest
/// precedence, so every other provider (SSM, environment variables, command line) can override them.
/// Values that depend on provisioned infrastructure (bucket names, Cognito identifiers) have no default:
/// they must come from the environment's outlet and are validated at startup.
/// </summary>
public static class ApiDefaults
{
    public static object Create() => new
    {
        Storage = new
        {
            UploadUrlLifetime = TimeSpan.FromMinutes(5),
            ForcePathStyle = false,
        },
        Uploads = new
        {
            MaxDocumentSizeBytes = 10 * 1024 * 1024,

            // Arrays are merged index by index across providers, so collections are owned by code only;
            // no outlet publishes this key.
            AllowedContentTypes = new[] { "application/pdf", "image/png", "image/jpeg", "text/plain" },
        },
        ShareLinks = new
        {
            Enabled = false,
            LinkLifetime = TimeSpan.FromDays(1),
            SigningKeyRefreshInterval = TimeSpan.FromMinutes(15),
        },
        Authentication = new
        {
            RequireHttpsMetadata = true,
        },
        Database = new
        {
            ApplySchemaOnStartup = false,
        },
    };
}
