using System.Diagnostics.CodeAnalysis;

namespace DocDrop.Documents;

/// <summary>
/// The S3 object key layout is a contract between the API (which presigns uploads),
/// the bucket notification filter (Terraform) and the processor (which parses incoming events).
/// </summary>
public static class DocumentObjectKey
{
    public const string Prefix = "uploads/";

    public static string Format(string ownerId, Guid documentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);

        if (ownerId.Contains('/', StringComparison.Ordinal))
        {
            throw new ArgumentException("Owner identifiers cannot contain '/'.", nameof(ownerId));
        }

        return $"{Prefix}{ownerId}/{documentId:D}";
    }

    public static bool TryParse(string? key, [NotNullWhen(true)] out string? ownerId, out Guid documentId)
    {
        ownerId = null;
        documentId = Guid.Empty;

        if (key is null || !key.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var segments = key[Prefix.Length..].Split('/');

        if (segments.Length != 2 || string.IsNullOrWhiteSpace(segments[0]) || !Guid.TryParseExact(segments[1], "D", out documentId))
        {
            documentId = Guid.Empty;
            return false;
        }

        ownerId = segments[0];
        return true;
    }
}
