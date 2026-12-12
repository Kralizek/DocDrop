namespace DocDrop.Documents;

public sealed record Document(
    Guid Id,
    string OwnerId,
    string FileName,
    string ContentType,
    DocumentStatus Status,
    long? SizeBytes,
    string? Sha256,
    string? StatusReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public string ObjectKey => DocumentObjectKey.Format(OwnerId, Id);
}
