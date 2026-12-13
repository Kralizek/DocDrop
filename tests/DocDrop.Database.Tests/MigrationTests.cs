using DocDrop.DataMigrator;
using DocDrop.Documents.Persistence;

using Microsoft.EntityFrameworkCore;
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
        var migrator = new DatabaseMigrator(context, NullLogger<DatabaseMigrator>.Instance);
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
}
