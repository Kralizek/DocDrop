using DocDrop.Documents.Persistence;

using Microsoft.EntityFrameworkCore;

using Npgsql;

using Testcontainers.PostgreSql;

namespace DocDrop.Database.Tests;

/// <summary>One disposable PostgreSQL container for the run; every test gets its own empty database.</summary>
[SetUpFixture]
public sealed class PostgresServer
{
    // The engine version Terraform provisions (database.tf: engine_version = "17").
    private static PostgreSqlContainer? container;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        container = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await container.StartAsync();
    }

    [OneTimeTearDown]
    public async Task StopAsync()
    {
        if (container is not null)
        {
            await container.DisposeAsync();
        }
    }

    public static async Task<string> CreateDatabaseAsync()
    {
        var name = $"test_{Guid.NewGuid():N}";
        await using var connection = new NpgsqlConnection(container!.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"CREATE DATABASE {name}", connection);
        await command.ExecuteNonQueryAsync();

        return new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = name }.ConnectionString;
    }

    public static DocumentsDbContext CreateContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<DocumentsDbContext>();
        options.UseDocumentsDatabase(connectionString);
        return new DocumentsDbContext(options.Options);
    }

    public static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public static async Task<T?> ScalarAsync<T>(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? default : (T)value;
    }

    public static async Task<IReadOnlyList<string>> DescribeDocumentsTableAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        return await DataMigrator.LegacySchemaAdoption.DescribeTableAsync(connection, null, DocumentsDbContext.DocumentsTable, CancellationToken.None);
    }
}
