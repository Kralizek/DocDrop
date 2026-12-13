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

    /// <summary>The documents table's columns, constraints and indexes as sorted lines; empty when it does not exist.</summary>
    public static async Task<IReadOnlyList<string>> DescribeDocumentsTableAsync(string connectionString)
    {
        const string Sql = """
            SELECT 'column ' || column_name || ' ' || data_type || ' ' || is_nullable || COALESCE(' DEFAULT ' || column_default, '')
              FROM information_schema.columns
             WHERE table_schema = current_schema() AND table_name = @table
            UNION ALL
            SELECT 'constraint ' || c.conname || ' ' || pg_get_constraintdef(c.oid)
              FROM pg_constraint c
              JOIN pg_class t ON t.oid = c.conrelid
             WHERE t.relnamespace = current_schema()::regnamespace AND t.relname = @table
            UNION ALL
            SELECT 'index ' || indexdef
              FROM pg_indexes
             WHERE schemaname = current_schema() AND tablename = @table
            """;

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(Sql, connection);
        command.Parameters.AddWithValue("table", DocumentsDbContext.DocumentsTable);

        var lines = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            lines.Add(reader.GetString(0));
        }

        lines.Sort(StringComparer.Ordinal);
        return lines;
    }
}
