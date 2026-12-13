using Microsoft.EntityFrameworkCore;

namespace DocDrop.Documents.Persistence;

/// <summary>
/// The documents database. The schema is owned by the migrations in this assembly and applied by
/// tools/DocDrop.DataMigrator before the API and the processor start; neither of them creates or migrates it.
/// </summary>
public sealed class DocumentsDbContext(DbContextOptions<DocumentsDbContext> options) : DbContext(options)
{
    public const string DocumentsTable = "documents";

    public DbSet<Document> Documents => Set<Document>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfiguration(new DocumentConfiguration());
}
