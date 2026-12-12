using Npgsql;

namespace DocDrop.Documents;

public sealed class PostgresDocumentStore(NpgsqlDataSource dataSource, TimeProvider timeProvider) : IDocumentStore
{
    public const string Schema = """
        CREATE TABLE IF NOT EXISTS documents (
            id            uuid        PRIMARY KEY,
            owner_id      text        NOT NULL,
            file_name     text        NOT NULL,
            content_type  text        NOT NULL,
            status        text        NOT NULL,
            size_bytes    bigint      NULL,
            sha256        text        NULL,
            status_reason text        NULL,
            created_at    timestamptz NOT NULL,
            updated_at    timestamptz NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_documents_owner ON documents (owner_id, created_at DESC);
        """;

    private const string Columns = "id, owner_id, file_name, content_type, status, size_bytes, sha256, status_reason, created_at, updated_at";

    public async Task EnsureSchemaAsync(CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(Schema);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task CreateAsync(Document document, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            $"INSERT INTO documents ({Columns}) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10)");

        command.Parameters.Add(new() { Value = document.Id });
        command.Parameters.Add(new() { Value = document.OwnerId });
        command.Parameters.Add(new() { Value = document.FileName });
        command.Parameters.Add(new() { Value = document.ContentType });
        command.Parameters.Add(new() { Value = document.Status.ToString() });
        command.Parameters.Add(new() { Value = (object?)document.SizeBytes ?? DBNull.Value });
        command.Parameters.Add(new() { Value = (object?)document.Sha256 ?? DBNull.Value });
        command.Parameters.Add(new() { Value = (object?)document.StatusReason ?? DBNull.Value });
        command.Parameters.Add(new() { Value = document.CreatedAt });
        command.Parameters.Add(new() { Value = document.UpdatedAt });

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<Document?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand($"SELECT {Columns} FROM documents WHERE id = $1");
        command.Parameters.Add(new() { Value = id });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    public async Task<IReadOnlyList<Document>> ListByOwnerAsync(string ownerId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            $"SELECT {Columns} FROM documents WHERE owner_id = $1 ORDER BY created_at DESC LIMIT 100");
        command.Parameters.Add(new() { Value = ownerId });

        var documents = new List<Document>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        while (await reader.ReadAsync(cancellationToken))
        {
            documents.Add(Read(reader));
        }

        return documents;
    }

    public async Task<bool> UpdateStatusAsync(DocumentStatusUpdate update, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            UPDATE documents
               SET status = $3,
                   size_bytes = COALESCE($4, size_bytes),
                   sha256 = COALESCE($5, sha256),
                   status_reason = $6,
                   updated_at = $7
             WHERE id = $1 AND owner_id = $2
            """);

        command.Parameters.Add(new() { Value = update.Id });
        command.Parameters.Add(new() { Value = update.OwnerId });
        command.Parameters.Add(new() { Value = update.Status.ToString() });
        command.Parameters.Add(new() { Value = (object?)update.SizeBytes ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Bigint });
        command.Parameters.Add(new() { Value = (object?)update.Sha256 ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        command.Parameters.Add(new() { Value = (object?)update.StatusReason ?? DBNull.Value, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text });
        command.Parameters.Add(new() { Value = timeProvider.GetUtcNow() });

        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private static Document Read(NpgsqlDataReader reader) => new(
        Id: reader.GetGuid(0),
        OwnerId: reader.GetString(1),
        FileName: reader.GetString(2),
        ContentType: reader.GetString(3),
        Status: Enum.Parse<DocumentStatus>(reader.GetString(4)),
        SizeBytes: reader.IsDBNull(5) ? null : reader.GetInt64(5),
        Sha256: reader.IsDBNull(6) ? null : reader.GetString(6),
        StatusReason: reader.IsDBNull(7) ? null : reader.GetString(7),
        CreatedAt: reader.GetFieldValue<DateTimeOffset>(8),
        UpdatedAt: reader.GetFieldValue<DateTimeOffset>(9));
}
