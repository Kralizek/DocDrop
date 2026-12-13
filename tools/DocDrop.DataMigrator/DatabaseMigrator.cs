using DocDrop.Documents.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;

namespace DocDrop.DataMigrator;

/// <summary>
/// Brings the documents database to the latest migration. Safe to run repeatedly: applied migrations are
/// skipped. Concurrent runs are serialized by a PostgreSQL advisory lock held for the whole run, so each
/// migration is applied once even if two migrators start together.
/// </summary>
internal sealed class DatabaseMigrator(DocumentsDbContext context, LegacySchemaAdoption legacySchema, ILogger<DatabaseMigrator> logger)
{
    /// <summary>Session-level advisory lock key shared by every DocDrop migrator ("DocDrop").</summary>
    public const long AdvisoryLockKey = 0x446f6344726f70;

    public async Task MigrateAsync(CancellationToken cancellationToken)
    {
        // Keep one connection open for the whole run: the lock belongs to the session, and EF Core reuses an
        // open connection for the migrations it applies.
        await context.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            logger.LogInformation("Waiting for the migration lock.");
            await context.Database.ExecuteSqlRawAsync($"SELECT pg_advisory_lock({AdvisoryLockKey})", cancellationToken);

            // A database created at startup by an earlier revision has the table but no migration history.
            await legacySchema.AdoptIfPresentAsync(cancellationToken);

            // On an empty database the provider would probe a missing history table and log the failed query as an
            // error, which reads like a failed deployment. Creating the (empty) table first is idempotent.
            await context.Database.ExecuteSqlRawAsync(context.GetService<IHistoryRepository>().GetCreateIfNotExistsScript(), cancellationToken);

            // Applies, and logs, each pending migration in its own transaction; applied ones are skipped.
            await context.Database.MigrateAsync(cancellationToken);

            var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();
            logger.LogInformation("The database is at {Migration} ({Count} migration(s) applied).", applied.LastOrDefault(), applied.Count);
        }
        finally
        {
            // Closing the session releases the lock too; unlocking explicitly returns a pooled connection clean.
            if (context.Database.GetDbConnection().State == System.Data.ConnectionState.Open)
            {
                await context.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock_all()", CancellationToken.None);
            }

            await context.Database.CloseConnectionAsync();
        }
    }
}
