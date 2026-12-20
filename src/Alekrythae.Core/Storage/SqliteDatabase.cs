using System.IO;
using Microsoft.Data.Sqlite;
namespace AlekrythaeCore.Storage;

internal static class SqliteDatabase
{
    internal static string ConnectionString(string path, SqliteOpenMode mode = SqliteOpenMode.ReadWriteCreate)
    {
        string fullPath = Path.GetFullPath(path);
        // SQLite's native Win32 calls do not inherit System.IO's automatic long-path prefix.
        if (!fullPath.StartsWith(@"\\?\", System.StringComparison.Ordinal))
            fullPath = fullPath.StartsWith(@"\\", System.StringComparison.Ordinal)
                ? @"\\?\UNC\" + fullPath[2..] : @"\\?\" + fullPath;
        return new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = mode,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            Vfs = "win32-longpath"
        }.ToString();
    }

    internal static SqliteConnection OpenDatabase(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var connection = new SqliteConnection(ConnectionString(path));
        try
        {
            connection.Open();
            // Ignore potentially dangerous application-defined SQL functions in
            // schema objects while opening local or imported SQLite databases.
            ExecutePragma(connection, "PRAGMA trusted_schema = OFF;");
            ExecutePragma(connection, "PRAGMA foreign_keys = ON;");
            ExecutePragma(connection, "PRAGMA journal_mode = WAL;");
            ExecutePragma(connection, "PRAGMA synchronous = FULL;");
            ExecutePragma(connection, "PRAGMA busy_timeout = 5000;");
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private static void ExecutePragma(SqliteConnection connection, string sql)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteScalar();
    }

    internal static void EnsureRegistrySchema(SqliteConnection connection)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = @"
                CREATE TABLE IF NOT EXISTS adventures (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    folder TEXT NOT NULL COLLATE NOCASE UNIQUE,
                    cover TEXT NOT NULL DEFAULT '',
                    mode TEXT NOT NULL CHECK(mode IN ('alekrytha','real_world','other_realm')),
                    cover_policy TEXT NOT NULL DEFAULT 'none',
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS app_state (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );";
        command.ExecuteNonQuery();
    }

    internal static void EnsureGameSchema(SqliteConnection connection)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = @"
                CREATE TABLE IF NOT EXISTS documents (
                    document_key TEXT PRIMARY KEY,
                    json_text TEXT NOT NULL CHECK(json_valid(json_text)),
                    schema_version INTEGER NOT NULL DEFAULT 1,
                    updated_utc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS document_history (
                    history_id INTEGER PRIMARY KEY AUTOINCREMENT,
                    document_key TEXT NOT NULL,
                    json_text TEXT NOT NULL CHECK(json_valid(json_text)),
                    saved_utc TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS ix_document_history_key_id
                    ON document_history(document_key, history_id DESC);

                CREATE TABLE IF NOT EXISTS game_meta (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );";
        command.ExecuteNonQuery();
    }

    internal static void SetGameMeta(SqliteConnection connection, string key, string value)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = @"
                INSERT INTO game_meta(key, value)
                VALUES($key, $value)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.ExecuteNonQuery();
    }

}
