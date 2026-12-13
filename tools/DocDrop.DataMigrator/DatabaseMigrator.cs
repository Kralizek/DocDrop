using DocDrop.Documents.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;

namespace DocDrop.DataMigrator;

/// <summary>
/// Brings the documents database to the latest migration with EF Core's own migrator. Safe to run repeatedly:
/// applied migrations are skipped. Safe to run concurrently: the PostgreSQL provider holds an exclusive lock on
/// the migration history table while it applies migrations, so each one is applied once.
/// </summary>
internal sealed class DatabaseMigrator(DocumentsDbContext context, ILogger<DatabaseMigrator> logger)
{
    public async Task MigrateAsync(CancellationToken cancellationToken)
    {
        // Optional, and idempotent: Migrate creates the history table too, but on an empty database the provider
        // first probes for it with a query that fails and is logged as an error, which reads like a failed
        // deployment in the migrator's log. Creating it first through the provider keeps the log truthful.
        await context.GetService<IHistoryRepository>().CreateIfNotExistsAsync(cancellationToken);

        // Applies, and logs, each pending migration in its own transaction; applied ones are skipped.
        await context.Database.MigrateAsync(cancellationToken);

        var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
        logger.LogInformation("The database is at {Migration} ({Count} migration(s) applied).", applied.LastOrDefault(), applied.Count);
    }
}
