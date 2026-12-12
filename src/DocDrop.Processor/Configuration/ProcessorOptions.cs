using System.ComponentModel.DataAnnotations;

namespace DocDrop.Processor.Configuration;

/// <summary>
/// The processor has its own options types. It shares the upload size limit with the API and the
/// browser as a value (Terraform publishes the same variable to each outlet), not as a shared class.
/// </summary>
public sealed class ProcessorStorageOptions
{
    public const string SectionName = "Storage";

    /// <summary>Events from any other bucket are ignored.</summary>
    [Required]
    public string BucketName { get; set; } = default!;

    public Uri? ServiceUrl { get; set; }

    public bool ForcePathStyle { get; set; }
}

public sealed class ProcessingOptions
{
    public const string SectionName = "Processing";

    [Range(1, long.MaxValue)]
    public long MaxDocumentSizeBytes { get; set; }
}

/// <summary>
/// A third-party document scanner (simulated). Its API key is an externally issued credential:
/// 1Password is the authority, Terraform copies it into Secrets Manager, the function loads it by identifier.
/// The capability is optional and validated when a document is scanned.
/// </summary>
public sealed class ScannerOptions
{
    public const string SectionName = "Scanner";

    public bool Enabled { get; set; }

    public string? CredentialsSecretId { get; set; }

    public string? ApiKey { get; set; }
}
