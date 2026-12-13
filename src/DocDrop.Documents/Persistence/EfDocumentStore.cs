using Microsoft.EntityFrameworkCore;

namespace DocDrop.Documents.Persistence;

/// <summary>
/// <see cref="IDocumentStore"/> on EF Core. Registered as scoped, like its <see cref="DocumentsDbContext"/>:
/// one instance per HTTP request in the API and per S3 record in the processor.
/// </summary>
public sealed class EfDocumentStore(DocumentsDbContext context, TimeProvider timeProvider) : IDocumentStore
{
    public const int ListLimit = 100;

    public async Task CreateAsync(Document document, CancellationToken cancellationToken)
    {
        context.Documents.Add(document);
        await context.SaveChangesAsync(cancellationToken);

        // The record is immutable and the context is short-lived; nothing else reads it back from the tracker.
        context.Entry(document).State = EntityState.Detached;
    }

    public Task<Document?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        context.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, cancellationToken);

    public async Task<IReadOnlyList<Document>> ListByOwnerAsync(string ownerId, CancellationToken cancellationToken) =>
        await context.Documents.AsNoTracking()
            .Where(d => d.OwnerId == ownerId)
            .OrderByDescending(d => d.CreatedAt)
            .Take(ListLimit)
            .ToListAsync(cancellationToken);

    /// <summary>
    /// One UPDATE statement, scoped by owner. A null size or hash keeps the stored value (COALESCE);
    /// the status reason is always replaced, so a null clears it.
    /// </summary>
    public async Task<bool> UpdateStatusAsync(DocumentStatusUpdate update, CancellationToken cancellationToken)
    {
        var updatedAt = timeProvider.GetUtcNow();

        var affected = await context.Documents
            .Where(d => d.Id == update.Id && d.OwnerId == update.OwnerId)
            .ExecuteUpdateAsync(set => set
                .SetProperty(d => d.Status, update.Status)
                .SetProperty(d => d.SizeBytes, d => update.SizeBytes ?? d.SizeBytes)
                .SetProperty(d => d.Sha256, d => update.Sha256 ?? d.Sha256)
                .SetProperty(d => d.StatusReason, update.StatusReason)
                .SetProperty(d => d.UpdatedAt, updatedAt),
                cancellationToken);

        return affected == 1;
    }
}
