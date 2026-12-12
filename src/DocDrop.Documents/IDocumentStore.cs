namespace DocDrop.Documents;

public interface IDocumentStore
{
    Task CreateAsync(Document document, CancellationToken cancellationToken);

    Task<Document?> FindAsync(Guid id, CancellationToken cancellationToken);

    Task<IReadOnlyList<Document>> ListByOwnerAsync(string ownerId, CancellationToken cancellationToken);

    /// <summary>
    /// Moves a document to <paramref name="status"/> only if it belongs to <paramref name="ownerId"/>.
    /// Returns <see langword="false"/> when no matching document exists.
    /// </summary>
    Task<bool> UpdateStatusAsync(DocumentStatusUpdate update, CancellationToken cancellationToken);
}

public sealed record DocumentStatusUpdate(
    Guid Id,
    string OwnerId,
    DocumentStatus Status,
    long? SizeBytes = null,
    string? Sha256 = null,
    string? StatusReason = null);
