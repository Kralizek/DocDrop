using System.ComponentModel.DataAnnotations;

namespace DocDrop.Api.Configuration;

public sealed class StorageOptions
{
    public const string SectionName = "Storage";

    [Required]
    public string BucketName { get; set; } = default!;

    [Range(typeof(TimeSpan), "00:00:30", "01:00:00")]
    public TimeSpan UploadUrlLifetime { get; set; }

    /// <summary>Optional endpoint override, used when a local S3-compatible emulator replaces S3.</summary>
    public Uri? ServiceUrl { get; set; }

    public bool ForcePathStyle { get; set; }
}

public sealed class UploadPolicyOptions
{
    public const string SectionName = "Uploads";

    [Range(1, long.MaxValue)]
    public long MaxDocumentSizeBytes { get; set; }

    [MinLength(1)]
    public string[] AllowedContentTypes { get; set; } = [];
}

public sealed class CognitoOptions
{
    public const string SectionName = "Authentication";

    /// <summary>The user pool issuer, for example https://cognito-idp.eu-north-1.amazonaws.com/eu-north-1_abc123.</summary>
    [Required, Url]
    public string Authority { get; set; } = default!;

    /// <summary>The app client the browser signs in with. Cognito access tokens carry it in the client_id claim.</summary>
    [Required]
    public string ClientId { get; set; } = default!;

    /// <summary>Only a local issuer (Floci) is served over plain HTTP; deployed environments keep the default.</summary>
    public bool RequireHttpsMetadata { get; set; }
}

public sealed class CorsOptions
{
    public const string SectionName = "Cors";

    /// <summary>Empty in the cloud, where CloudFront serves the frontend and the API from the same origin.</summary>
    public string[] AllowedOrigins { get; set; } = [];
}

public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    public bool ApplySchemaOnStartup { get; set; }
}

/// <summary>
/// Share links are an optional capability. Its settings are validated when the capability is used,
/// not at startup, so an environment without a signing key still starts and serves uploads.
/// </summary>
public sealed class ShareLinkOptions
{
    public const string SectionName = "ShareLinks";

    public bool Enabled { get; set; }

    public string? SigningKeySecretId { get; set; }

    public TimeSpan SigningKeyRefreshInterval { get; set; }

    public TimeSpan LinkLifetime { get; set; }

    /// <summary>The public origin links point to (the CloudFront distribution).</summary>
    public Uri? PublicBaseUrl { get; set; }

    public SigningKeys SigningKeys { get; set; } = new();
}

public sealed class SigningKeys
{
    /// <summary>Base64-encoded key used to sign new links.</summary>
    public string? Current { get; set; }

    /// <summary>Base64-encoded key still accepted for verification during rotation.</summary>
    public string? Previous { get; set; }
}
