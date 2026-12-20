using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static AlekrythaeCore.Storage.SqliteDatabase;
using static AlekrythaeCore.Storage.ApiPayload;
using static AlekrythaeCore.Storage.GamePaths;

namespace AlekrythaeCore.Storage;

internal sealed class GameDocumentStore
{
    private readonly GamePaths _paths;
    public GameDocumentStore(GamePaths paths) => _paths = paths;
    public object ReadGameDocument(JsonElement payload)
    {
        if (!_paths.TryGetGameRequest(payload, out string folder, out string key, out string gameDb, out object? error))
            return error!;
        if (!File.Exists(gameDb))
            return new { ok = true, exists = false };

        _paths.Policy.DemandDatabase(gameDb);
        using SqliteConnection connection = OpenDatabase(gameDb);
        EnsureGameSchema(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT json_text FROM documents WHERE document_key = $key LIMIT 1;";
        command.Parameters.AddWithValue("$key", key);
        string? json = command.ExecuteScalar() as string;
        if (json == null)
            return new { ok = true, exists = false };

        using JsonDocument document = JsonDocument.Parse(json);
        return new
        {
            ok = true,
            exists = true,
            folder,
            key,
            data = document.RootElement.Clone()
        };
    }

    public object HasGameDocument(JsonElement payload)
    {
        if (!_paths.TryGetGameRequest(payload, out string folder, out string key, out string gameDb, out object? error))
            return error!;
        if (!File.Exists(gameDb))
            return new { ok = true, exists = false };

        _paths.Policy.DemandDatabase(gameDb);
        using SqliteConnection connection = OpenDatabase(gameDb);
        EnsureGameSchema(connection);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT EXISTS(SELECT 1 FROM documents WHERE document_key = $key);";
        command.Parameters.AddWithValue("$key", key);
        bool exists = Convert.ToInt64(command.ExecuteScalar() ?? 0) == 1;
        return new { ok = true, exists, folder, key };
    }

    public object WriteGameDocument(JsonElement payload)
    {
        if (!_paths.TryGetGameRequest(payload, out string folder, out string key, out string gameDb, out object? error))
            return error!;
        if (!payload.TryGetProperty("data", out JsonElement data)
            || data.ValueKind == JsonValueKind.Undefined)
        {
            return new { ok = false, error = "missing_document_data" };
        }

        _paths.Policy.DemandDatabase(gameDb);
        Directory.CreateDirectory(Path.GetDirectoryName(gameDb)!);
        string json = data.GetRawText();

        using SqliteConnection connection = OpenDatabase(gameDb);
        EnsureGameSchema(connection);
        using SqliteTransaction transaction = connection.BeginTransaction();

        string? previous = null;
        using (SqliteCommand read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT json_text FROM documents WHERE document_key = $key LIMIT 1;";
            read.Parameters.AddWithValue("$key", key);
            previous = read.ExecuteScalar() as string;
        }

        string now = DateTimeOffset.UtcNow.ToString("O");
        if (previous != null && !string.Equals(previous, json, StringComparison.Ordinal))
        {
            using SqliteCommand history = connection.CreateCommand();
            history.Transaction = transaction;
            history.CommandText = @"
                    INSERT INTO document_history(document_key, json_text, saved_utc)
                    VALUES($key, $json, $savedUtc);";
            history.Parameters.AddWithValue("$key", key);
            history.Parameters.AddWithValue("$json", previous);
            history.Parameters.AddWithValue("$savedUtc", now);
            history.ExecuteNonQuery();
        }

        using (SqliteCommand write = connection.CreateCommand())
        {
            write.Transaction = transaction;
            write.CommandText = @"
                    INSERT INTO documents(document_key, json_text, schema_version, updated_utc)
                    VALUES($key, $json, 1, $updatedUtc)
                    ON CONFLICT(document_key) DO UPDATE SET
                        json_text = excluded.json_text,
                        schema_version = excluded.schema_version,
                        updated_utc = excluded.updated_utc;";
            write.Parameters.AddWithValue("$key", key);
            write.Parameters.AddWithValue("$json", json);
            write.Parameters.AddWithValue("$updatedUtc", now);
            write.ExecuteNonQuery();
        }

        using (SqliteCommand prune = connection.CreateCommand())
        {
            prune.Transaction = transaction;
            prune.CommandText = @"
                    DELETE FROM document_history
                    WHERE history_id IN (
                        SELECT history_id
                        FROM document_history
                        WHERE document_key = $key
                        ORDER BY history_id DESC
                        LIMIT -1 OFFSET 50
                    );";
            prune.Parameters.AddWithValue("$key", key);
            prune.ExecuteNonQuery();
        }

        transaction.Commit();
        return new { ok = true, folder, key };
    }

}
