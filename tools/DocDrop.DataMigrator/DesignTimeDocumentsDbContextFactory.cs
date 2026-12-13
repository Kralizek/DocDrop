using DocDrop.Documents.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DocDrop.DataMigrator;

/// <summary>
/// Used by dotnet ef only (migrations add, has-pending-model-changes, migrations script). It needs no
/// credentials and no database: commands that do connect take one explicitly with --connection.
/// Run from the repository root:
/// <code>dotnet ef migrations add &lt;Name&gt; --project src/DocDrop.Documents --startup-project tools/DocDrop.DataMigrator --output-dir Persistence/Migrations</code>
/// </summary>
internal sealed class DesignTimeDocumentsDbContextFactory : IDesignTimeDbContextFactory<DocumentsDbContext>
{
    public DocumentsDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<DocumentsDbContext>().UseNpgsql().Options);
}
