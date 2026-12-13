using System.Diagnostics;

using DocDrop.Documents.Persistence;

namespace DocDrop.Database.Tests;

/// <summary>
/// The migrator as ECS and Aspire run it: a process configured by ConnectionStrings__Documents, whose exit code
/// decides whether the deployment (or the local API and processor) may proceed.
/// </summary>
[Category("PostgreSQL")]
public class MigratorExecutableTests
{
    private static async Task<(int ExitCode, string Output)> RunAsync(string? connectionString)
    {
        var assembly = typeof(DataMigrator.DatabaseMigrator).Assembly.Location;
        var start = new ProcessStartInfo("dotnet", [assembly])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.Environment["ConnectionStrings__Documents"] = connectionString;
        start.Environment["DOTNET_ENVIRONMENT"] = "Production";

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await process.WaitForExitAsync(timeout.Token);

        return (process.ExitCode, await output + await error);
    }

    [Test]
    public async Task It_migrates_and_exits_with_zero()
    {
        var database = await PostgresServer.CreateDatabaseAsync();

        var (exitCode, output) = await RunAsync(database);

        await using var context = PostgresServer.CreateContext(database);
        Assert.Multiple(async () =>
        {
            Assert.That(exitCode, Is.Zero, output);
            Assert.That(await Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.GetPendingMigrationsAsync(context.Database), Is.Empty);
            Assert.That(output, Does.Not.Contain("fail:"), "a successful migration of an empty database logs no error");
        });
    }

    [Test]
    public async Task It_exits_with_zero_when_there_is_nothing_to_apply()
    {
        var database = await PostgresServer.CreateDatabaseAsync();
        await RunAsync(database);

        var (exitCode, output) = await RunAsync(database);

        Assert.Multiple(() =>
        {
            Assert.That(exitCode, Is.Zero, output);
            Assert.That(output, Does.Contain("No migrations were applied. The database is already up to date."));
        });
    }

    [Test]
    public async Task A_missing_connection_string_fails_before_connecting()
    {
        var (exitCode, output) = await RunAsync(null);

        Assert.Multiple(() =>
        {
            Assert.That(exitCode, Is.EqualTo(2));
            Assert.That(output, Does.Contain($"The '{DocumentsDatabase.ConnectionStringName}' connection string is not configured."));
        });
    }

    [Test]
    public async Task An_unreachable_database_fails_the_migration_without_printing_the_connection_string()
    {
        var (exitCode, output) = await RunAsync("Host=127.0.0.1;Port=1;Database=docdrop;Username=docdrop;Password=not-a-real-password;Timeout=5");

        Assert.Multiple(() =>
        {
            Assert.That(exitCode, Is.EqualTo(1));
            Assert.That(output, Does.Contain("Migration failed."));
            Assert.That(output, Does.Not.Contain("not-a-real-password"));
        });
    }
}
