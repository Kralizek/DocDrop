namespace DocDrop.Frontend.Configuration;

/// <summary>
/// The public browser configuration contract. Everything here is visible to anyone who loads the site:
/// identifiers and URLs only, never secrets. None of these values grants access by itself — the API
/// authorizes every request from the user's access token.
/// </summary>
public sealed class ApiOptions
{
    public const string SectionName = "Api";

    /// <summary>The origin serving /api/*. In the cloud this is the CloudFront distribution itself.</summary>
    public Uri? BaseUrl { get; set; }
}

public sealed class UploadOptions
{
    public const string SectionName = "Uploads";

    /// <summary>Checked in the browser for feedback only; the API and the processor enforce it.</summary>
    public long MaxDocumentSizeBytes { get; set; } = 10 * 1024 * 1024;
}
