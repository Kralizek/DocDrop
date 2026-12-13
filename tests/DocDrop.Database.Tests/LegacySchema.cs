namespace DocDrop.Database.Tests;

/// <summary>
/// Verbatim copy of the DDL that earlier revisions ran at startup (PostgresDocumentStore.Schema with
/// Database:ApplySchemaOnStartup). Databases created by it exist; the migrator must adopt them.
/// </summary>
internal static class LegacySchema
{
    public const string Ddl = """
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
}
