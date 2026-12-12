using System.Text;

using DocDrop.Processor.Configuration;

using Microsoft.Extensions.Options;

namespace DocDrop.Processor.Processing;

public interface IDocumentScanner
{
    /// <summary>Returns a rejection reason, or <see langword="null"/> when the document is clean.</summary>
    ValueTask<string?> ScanAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken);
}

/// <summary>
/// Stands in for a third-party scanning service. No network call is made: it only checks that the
/// externally issued credential is present and looks for the EICAR test signature.
/// </summary>
public sealed class SimulatedDocumentScanner(IOptions<ScannerOptions> options) : IDocumentScanner
{
    private static readonly byte[] EicarSignature = Encoding.ASCII.GetBytes("EICAR-STANDARD-ANTIVIRUS-TEST-FILE");

    public ValueTask<string?> ScanAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        var settings = options.Value;

        if (!settings.Enabled)
        {
            return ValueTask.FromResult<string?>(null);
        }

        // Validated on use: a misconfigured scanner fails the record (and eventually dead-letters it)
        // instead of silently letting documents through.
        if (string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            throw new InvalidOperationException("Scanner is enabled but no API key was delivered (Scanner:ApiKey).");
        }

        var infected = content.Span.IndexOf(EicarSignature) >= 0;

        return ValueTask.FromResult(infected ? "The scanner flagged the document." : null);
    }
}
