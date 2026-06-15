using Microsoft.Data.Sqlite;

namespace SafeOps.Storage;

public sealed class SafeOpsDatabase : IDisposable
{
    private readonly string _connectionString;

    public SafeOpsDatabase(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        string? directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        }.ToString();
    }

    public SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using SqliteCommand pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    public void Migrate()
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteTransaction transaction = connection.BeginTransaction();

        Execute(connection, transaction, """
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version INTEGER PRIMARY KEY,
                applied_at_utc TEXT NOT NULL
            );
            """);

        int schemaVersion = GetSchemaVersion(connection, transaction);
        if (schemaVersion < StorageConstants.InitialSchemaVersion)
        {
            ApplyInitialSchema(connection, transaction);
            Execute(
                connection,
                transaction,
                "INSERT INTO schema_migrations (version, applied_at_utc) VALUES ($version, $appliedAtUtc);",
                command =>
                {
                    command.Parameters.AddWithValue("$version", StorageConstants.InitialSchemaVersion);
                    command.Parameters.AddWithValue("$appliedAtUtc", DateTimeOffset.UtcNow.ToString("O"));
                });
            schemaVersion = StorageConstants.InitialSchemaVersion;
        }

        if (schemaVersion < 2)
        {
            ApplySchemaVersion2(connection, transaction);
            Execute(
                connection,
                transaction,
                "INSERT INTO schema_migrations (version, applied_at_utc) VALUES ($version, $appliedAtUtc);",
                command =>
                {
                    command.Parameters.AddWithValue("$version", 2);
                    command.Parameters.AddWithValue("$appliedAtUtc", DateTimeOffset.UtcNow.ToString("O"));
                });
            schemaVersion = 2;
        }

        if (schemaVersion < 3)
        {
            ApplySchemaVersion3(connection, transaction);
            Execute(
                connection,
                transaction,
                "INSERT INTO schema_migrations (version, applied_at_utc) VALUES ($version, $appliedAtUtc);",
                command =>
                {
                    command.Parameters.AddWithValue("$version", 3);
                    command.Parameters.AddWithValue("$appliedAtUtc", DateTimeOffset.UtcNow.ToString("O"));
                });
        }

        transaction.Commit();
    }

    public int GetCurrentSchemaVersion()
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
        object? value = command.ExecuteScalar();
        return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static int GetSchemaVersion(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_migrations;";
        object? value = command.ExecuteScalar();
        return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static void ApplyInitialSchema(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, """
            CREATE TABLE transactions (
                id TEXT PRIMARY KEY,
                created_at_utc TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL,
                operation_type TEXT NOT NULL,
                status TEXT NOT NULL,
                undo_status TEXT NOT NULL,
                source_kind TEXT NOT NULL,
                user_sid TEXT NOT NULL,
                summary_json TEXT NOT NULL,
                snapshot_bytes INTEGER NOT NULL DEFAULT 0,
                pinned INTEGER NOT NULL DEFAULT 0,
                error_code TEXT NULL,
                error_message TEXT NULL
            );

            CREATE TABLE transaction_items (
                id TEXT PRIMARY KEY,
                transaction_id TEXT NOT NULL,
                item_kind TEXT NOT NULL,
                source_path TEXT NULL,
                destination_path TEXT NULL,
                original_path TEXT NULL,
                current_path TEXT NULL,
                payload_path TEXT NULL,
                source_existed_before INTEGER NOT NULL,
                destination_existed_before INTEGER NOT NULL,
                size_before INTEGER NULL,
                size_after INTEGER NULL,
                created_utc_before TEXT NULL,
                modified_utc_before TEXT NULL,
                attributes_before INTEGER NULL,
                volume_id_before TEXT NULL,
                file_id_before TEXT NULL,
                hash_before TEXT NULL,
                hash_after TEXT NULL,
                status TEXT NOT NULL,
                reason TEXT NULL,
                FOREIGN KEY(transaction_id) REFERENCES transactions(id) ON DELETE CASCADE
            );

            CREATE TABLE transaction_steps (
                id TEXT PRIMARY KEY,
                transaction_id TEXT NOT NULL,
                step_order INTEGER NOT NULL,
                step_type TEXT NOT NULL,
                from_path TEXT NULL,
                to_path TEXT NULL,
                payload_path TEXT NULL,
                status TEXT NOT NULL,
                started_at_utc TEXT NULL,
                completed_at_utc TEXT NULL,
                error_code TEXT NULL,
                error_message TEXT NULL,
                FOREIGN KEY(transaction_id) REFERENCES transactions(id) ON DELETE CASCADE
            );

            CREATE TABLE payloads (
                id TEXT PRIMARY KEY,
                transaction_id TEXT NOT NULL,
                path TEXT NOT NULL,
                volume_id TEXT NULL,
                bytes INTEGER NOT NULL,
                created_at_utc TEXT NOT NULL,
                expires_at_utc TEXT NULL,
                pinned INTEGER NOT NULL DEFAULT 0,
                status TEXT NOT NULL,
                FOREIGN KEY(transaction_id) REFERENCES transactions(id) ON DELETE CASCADE
            );

            CREATE TABLE settings (
                key TEXT PRIMARY KEY,
                value_json TEXT NOT NULL
            );

            CREATE TABLE health_events (
                id TEXT PRIMARY KEY,
                created_at_utc TEXT NOT NULL,
                severity TEXT NOT NULL,
                component TEXT NOT NULL,
                message TEXT NOT NULL,
                details_json TEXT NULL
            );
            """);
    }

    private static void ApplySchemaVersion2(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, "ALTER TABLE transaction_items ADD COLUMN modified_utc_after TEXT NULL;");
    }

    private static void ApplySchemaVersion3(SqliteConnection connection, SqliteTransaction transaction)
    {
        Execute(connection, transaction, """
            CREATE TABLE active_undo_entries (
                session_id TEXT NOT NULL,
                transaction_id TEXT NOT NULL,
                sequence INTEGER NOT NULL,
                created_at_utc TEXT NOT NULL,
                PRIMARY KEY(session_id, transaction_id),
                FOREIGN KEY(transaction_id) REFERENCES transactions(id) ON DELETE CASCADE
            );

            CREATE INDEX ix_active_undo_entries_session_sequence
                ON active_undo_entries(session_id, sequence DESC);
            """);
    }

    private static void Execute(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string commandText,
        Action<SqliteCommand>? configure = null)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = commandText;
        configure?.Invoke(command);
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
    }
}
