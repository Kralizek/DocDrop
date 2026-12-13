using DocDrop.DataMigrator;
using DocDrop.Documents;
using DocDrop.Documents.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;

namespace DocDrop.Database.Tests;

[Category("PostgreSQL")]
public class MigrationTests
{
    private string connectionString = null!;

    [SetUp]
    public async Task CreateDatabaseAsync() => connectionString = await PostgresServer.CreateDatabaseAsync();

    private async Task MigrateAsync()
    {
        await using var context = PostgresServer.CreateContext(connectionString);
        var migrator = new DatabaseMigrator(context, new LegacySchemaAdoption(context, NullLogger<LegacySchemaAdoption>.Instance), NullLogger<DatabaseMigrator>.Instance);
        await migrator.MigrateAsync(CancellationToken.None);
    }

    private async Task<IReadOnlyList<string>> AppliedMigrationsAsync()
    {
        await using var context = PostgresServer.CreateContext(connectionString);
        return (await context.Database.GetAppliedMigrationsAsync()).ToList();
    }

    private static IReadOnlyList<string> AllMigrations()
    {
        using var context = PostgresServer.CreateContext("Host=unused");
        return context.Database.GetMigrations().ToList();
    }

    [Test]
    public void The_model_has_no_changes_missing_from_the_migrations()
    {
        using var context = PostgresServer.CreateContext("Host=unused");

        Assert.That(context.Database.HasPendingModelChanges(), Is.False, "Add a migration: dotnet ef migrations add <Name> (see DesignTimeDocumentsDbContextFactory).");
    }

    [Test]
    public async Task An_empty_database_is_migrated_to_the_latest_migration()
    {
        await MigrateAsync();

        await using var context = PostgresServer.CreateContext(connectionString);
        Assert.Multiple(async () =>
        {
            Assert.That(await AppliedMigrationsAsync(), Is.EqualTo(AllMigrations()));
            Assert.That(await context.Database.GetPendingMigrationsAsync(), Is.Empty);
            Assert.That(await PostgresServer.DescribeDocumentsTableAsync(connectionString), Is.Not.Empty);
        });
    }

    [Test]
    public async Task Migrating_again_changes_nothing()
    {
        await MigrateAsync();
        var schema = await PostgresServer.DescribeDocumentsTableAsync(connectionString);
        var applied = await AppliedMigrationsAsync();

        await MigrateAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(await AppliedMigrationsAsync(), Is.EqualTo(applied));
            Assert.That(await PostgresServer.DescribeDocumentsTableAsync(connectionString), Is.EqualTo(schema));
        });
    }

    [Test]
    public async Task Concurrent_migrators_apply_each_migration_once()
    {
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(MigrateAsync)));

        Assert.That(await AppliedMigrationsAsync(), Is.EqualTo(AllMigrations()));
    }

    [Test]
    public async Task The_initial_migration_creates_exactly_the_schema_earlier_revisions_created_at_startup()
    {
        // Adoption relies on this: a legacy database already contains everything the initial migration creates.
        await using (var context = PostgresServer.CreateContext(connectionString))
        {
            await context.GetService<IMigrator>().MigrateAsync(LegacySchemaAdoption.InitialMigrationId(context));
        }

        var legacy = await PostgresServer.CreateDatabaseAsync();
        await PostgresServer.ExecuteAsync(legacy, LegacySchema.Ddl);

        Assert.Multiple(async () =>
        {
            Assert.That(await PostgresServer.DescribeDocumentsTableAsync(connectionString), Is.EquivalentTo(LegacySchemaAdoption.LegacyDocumentsTable));
            Assert.That(await PostgresServer.DescribeDocumentsTableAsync(legacy), Is.EquivalentTo(LegacySchemaAdoption.LegacyDocumentsTable));
        });
    }

    [Test]
    public async Task A_database_created_by_the_old_startup_schema_is_adopted_with_its_data()
    {
        await PostgresServer.ExecuteAsync(connectionString, LegacySchema.Ddl);
        await PostgresServer.ExecuteAsync(connectionString, """
            INSERT INTO documents (id, owner_id, file_name, content_type, status, size_bytes, sha256, status_reason, created_at, updated_at) VALUES
              ('00000000-0000-0000-0000-000000000001', 'alice', 'a.txt', 'text/plain', 'Processed', 14, 'abc', NULL, '2026-01-01T10:00:00Z', '2026-01-01T10:01:00Z'),
              ('00000000-0000-0000-0000-000000000002', 'alice', 'b.pdf', 'application/pdf', 'Rejected', 99, NULL, 'too large', '2026-01-02T10:00:00Z', '2026-01-02T10:01:00Z'),
              ('00000000-0000-0000-0000-000000000003', 'bob', 'c.png', 'image/png', 'PendingUpload', NULL, NULL, NULL, '2026-01-03T10:00:00Z', '2026-01-03T10:00:00Z');
            """);

        bool adopted;
        await using (var context = PostgresServer.CreateContext(connectionString))
        {
            adopted = await new LegacySchemaAdoption(context, NullLogger<LegacySchemaAdoption>.Instance).AdoptIfPresentAsync(CancellationToken.None);
        }

        await MigrateAsync();

        await using var verify = PostgresServer.CreateContext(connectionString);
        var store = new EfDocumentStore(verify, TimeProvider.System);
        var alice = await store.ListByOwnerAsync("alice", CancellationToken.None);
        var pending = await store.FindAsync(Guid.Parse("00000000-0000-0000-0000-000000000003"), CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(adopted, Is.True);
            Assert.That(await AppliedMigrationsAsync(), Is.EqualTo(AllMigrations()));
            Assert.That(await PostgresServer.ScalarAsync<long>(connectionString, "SELECT count(*) FROM documents"), Is.EqualTo(3));
            Assert.That(alice.Select(d => d.FileName), Is.EqualTo(new[] { "b.pdf", "a.txt" }));
            Assert.That(alice[0].Status, Is.EqualTo(DocumentStatus.Rejected));
            Assert.That(alice[0].StatusReason, Is.EqualTo("too large"));
            Assert.That(alice[1].Sha256, Is.EqualTo("abc"));
            Assert.That(alice[1].CreatedAt, Is.EqualTo(DateTimeOffset.Parse("2026-01-01T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture)));
            Assert.That(pending!.Status, Is.EqualTo(DocumentStatus.PendingUpload));
            Assert.That(pending.SizeBytes, Is.Null);
        });
    }

    [Test]
    public async Task An_adopted_database_is_not_adopted_twice()
    {
        await PostgresServer.ExecuteAsync(connectionString, LegacySchema.Ddl);
        await MigrateAsync();

        await using var context = PostgresServer.CreateContext(connectionString);
        var adopted = await new LegacySchemaAdoption(context, NullLogger<LegacySchemaAdoption>.Instance).AdoptIfPresentAsync(CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(adopted, Is.False);
            Assert.That(await PostgresServer.ScalarAsync<long>(connectionString, "SELECT count(*) FROM \"__EFMigrationsHistory\""), Is.EqualTo(AllMigrations().Count));
        });
    }

    [TestCase("ALTER TABLE documents ADD COLUMN notes text", "Unexpected: [column notes text NULL]", TestName = "An extra column")]
    [TestCase("ALTER TABLE documents ALTER COLUMN sha256 SET NOT NULL", "column sha256 text NOT NULL", TestName = "A changed nullability")]
    [TestCase("DROP INDEX ix_documents_owner", "Missing: [index ix_documents_owner", TestName = "A missing index")]
    [TestCase("ALTER TABLE documents ALTER COLUMN size_bytes TYPE integer", "column size_bytes integer NULL", TestName = "A changed column type")]
    public async Task A_documents_table_that_differs_from_the_old_schema_is_not_adopted(string drift, string reported)
    {
        await PostgresServer.ExecuteAsync(connectionString, LegacySchema.Ddl);
        await PostgresServer.ExecuteAsync(connectionString, drift);
        await PostgresServer.ExecuteAsync(connectionString, """
            INSERT INTO documents (id, owner_id, file_name, content_type, status, sha256, created_at, updated_at)
            VALUES ('00000000-0000-0000-0000-000000000001', 'alice', 'a.txt', 'text/plain', 'Processed', 'abc', now(), now());
            """);
        var before = await PostgresServer.DescribeDocumentsTableAsync(connectionString);

        Assert.That(MigrateAsync, Throws.InvalidOperationException.With.Message.Contains("cannot be adopted").And.Message.Contains(reported));

        Assert.Multiple(async () =>
        {
            Assert.That(await PostgresServer.DescribeDocumentsTableAsync(connectionString), Is.EqualTo(before), "the table is untouched");
            Assert.That(await PostgresServer.ScalarAsync<long>(connectionString, "SELECT count(*) FROM documents"), Is.EqualTo(1));
            Assert.That(await PostgresServer.ScalarAsync<string>(connectionString, "SELECT to_regclass('\"__EFMigrationsHistory\"')::text"), Is.Null, "no history recorded");
        });
    }
}
