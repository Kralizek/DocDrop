using System.Data.Common;

using DocDrop.Documents.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace DocDrop.DataMigrator;

/// <summary>
/// Earlier revisions created the <c>documents</c> table at startup (Database:ApplySchemaOnStartup) and kept no
/// migration history. Such a database already has everything the initial migration creates, so applying it
/// would fail on the existing table.
/// <para>
/// Adoption verifies that the existing table is exactly what the old startup DDL produced (columns, types,
/// nullability, defaults, constraints and indexes) and only then records the initial migration as applied,
/// in one transaction. Data is never touched. Any difference stops the migrator with the differences listed
/// and changes nothing: the database then needs a person, not a guess.
/// </para>
/// </summary>
internal sealed class LegacySchemaAdoption(DocumentsDbContext context, ILogger<LegacySchemaAdoption> logger)
{
    /// <summary>
    /// The schema the old startup DDL created, as <see cref="DescribeTableAsync"/> reports it. Frozen: it describes
    /// databases that already exist. A test checks that the initial migration produces the same description.
    /// </summary>
    public static readonly IReadOnlyList<string> LegacyDocumentsTable =
    [
        "column id uuid NOT NULL",
        "column owner_id text NOT NULL",
        "column file_name text NOT NULL",
        "column content_type text NOT NULL",
        "column status text NOT NULL",
        "column size_bytes bigint NULL",
        "column sha256 text NULL",
        "column status_reason text NULL",
        "column created_at timestamp with time zone NOT NULL",
        "column updated_at timestamp with time zone NOT NULL",
        "constraint documents_pkey PRIMARY KEY (id)",
        "index documents_pkey CREATE UNIQUE INDEX documents_pkey ON documents USING btree (id)",
        "index ix_documents_owner CREATE INDEX ix_documents_owner ON documents USING btree (owner_id, created_at DESC)",
    ];

    public static string InitialMigrationId(DocumentsDbContext context) =>
        context.Database.GetMigrations().First();

    /// <returns><see langword="true"/> when a legacy database was adopted.</returns>
    public async Task<bool> AdoptIfPresentAsync(CancellationToken cancellationToken)
    {
        var initialMigration = InitialMigrationId(context);

        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var connection = context.Database.GetDbConnection();
        var dbTransaction = transaction.GetDbTransaction();

        // DatabaseMigrator already holds this lock for its session (advisory locks are re-entrant); taking it here
        // keeps adoption serialized when it runs on its own.
        await ExecuteAsync(connection, dbTransaction, $"SELECT pg_advisory_xact_lock({DatabaseMigrator.AdvisoryLockKey})", cancellationToken);

        if (await IsRecordedAsync(connection, dbTransaction, initialMigration, cancellationToken))
        {
            return false;
        }

        var existing = await DescribeTableAsync(connection, dbTransaction, DocumentsDbContext.DocumentsTable, cancellationToken);
        if (existing.Count == 0)
        {
            // An empty database: the initial migration creates the table.
            return false;
        }

        var missing = LegacyDocumentsTable.Except(existing, StringComparer.Ordinal).ToList();
        var unexpected = existing.Except(LegacyDocumentsTable, StringComparer.Ordinal).ToList();

        if (missing.Count > 0 || unexpected.Count > 0)
        {
            throw new InvalidOperationException(
                $"The database has a '{DocumentsDbContext.DocumentsTable}' table but no record of migration {initialMigration}, and the table " +
                "is not the schema earlier revisions created, so it cannot be adopted. Nothing was changed. " +
                $"Missing: [{string.Join("; ", missing)}]. Unexpected: [{string.Join("; ", unexpected)}].");
        }

        var history = context.GetService<IHistoryRepository>();
        await ExecuteAsync(connection, dbTransaction, history.GetCreateIfNotExistsScript(), cancellationToken);
        await ExecuteAsync(connection, dbTransaction, history.GetInsertScript(new HistoryRow(initialMigration, ProductInfo.GetVersion())), cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        logger.LogWarning(
            "Adopted an existing '{Table}' table created by an earlier revision: verified its schema and recorded {Migration} as applied. No data was changed.",
            DocumentsDbContext.DocumentsTable, initialMigration);

        return true;
    }

    /// <summary>
    /// Describes a table in the current schema as sorted lines; empty when the table does not exist.
    /// Index definitions are reported without the schema name so that the description does not depend on it.
    /// </summary>
    public static async Task<IReadOnlyList<string>> DescribeTableAsync(DbConnection connection, DbTransaction? transaction, string table, CancellationToken cancellationToken)
    {
        const string Sql = """
            SELECT 'column ' || column_name || ' ' || data_type || ' ' || CASE is_nullable WHEN 'YES' THEN 'NULL' ELSE 'NOT NULL' END
                   || COALESCE(' DEFAULT ' || column_default, '')
              FROM information_schema.columns
             WHERE table_schema = current_schema() AND table_name = @table
            UNION ALL
            SELECT 'constraint ' || c.conname || ' ' || pg_get_constraintdef(c.oid)
              FROM pg_constraint c
              JOIN pg_class t ON t.oid = c.conrelid
             WHERE t.relnamespace = current_schema()::regnamespace AND t.relname = @table
            UNION ALL
            SELECT 'index ' || indexname || ' ' || replace(indexdef, ' ON ' || schemaname || '.', ' ON ')
              FROM pg_indexes
             WHERE schemaname = current_schema() AND tablename = @table
            """;

        await using var command = connection.CreateCommand();
        command.CommandText = Sql;
        command.Transaction = transaction;

        var parameter = command.CreateParameter();
        parameter.ParameterName = "table";
        parameter.Value = table;
        command.Parameters.Add(parameter);

        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }

        var lines = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            lines.Add(reader.GetString(0));
        }

        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    // Plain SQL rather than GetAppliedMigrations: inside this transaction, a failed probe for a missing history
    // table would abort it.
    private static async Task<bool> IsRecordedAsync(DbConnection connection, DbTransaction transaction, string migration, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"SELECT to_regclass('\"{HistoryRepository.DefaultTableName}\"') IS NOT NULL";

        if (await command.ExecuteScalarAsync(cancellationToken) is not true)
        {
            return false;
        }

        command.CommandText = $"SELECT EXISTS (SELECT 1 FROM \"{HistoryRepository.DefaultTableName}\" WHERE \"MigrationId\" = @migration)";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "migration";
        parameter.Value = migration;
        command.Parameters.Add(parameter);

        return await command.ExecuteScalarAsync(cancellationToken) is true;
    }

    private static async Task ExecuteAsync(DbConnection connection, DbTransaction transaction, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
