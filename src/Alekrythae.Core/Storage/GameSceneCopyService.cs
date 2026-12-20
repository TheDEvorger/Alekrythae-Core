using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using static AlekrythaeCore.Storage.ApiPayload;

namespace AlekrythaeCore.Storage;

/// <summary>Creates a separate, complete adventure snapshot before attaching a scene graph.</summary>
internal sealed class GameSceneCopyService
{
    private readonly GamePaths _paths;
    public GameSceneCopyService(GamePaths paths) => _paths = paths;

    public object Copy(JsonElement payload)
    {
        if (!_paths.TryResolveGameFolder(ReadString(payload, "source"), out string from, out string source)
            || !_paths.TryResolveGameFolder(ReadString(payload, "folder"), out string to, out string destination)
            || string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            return new { ok = false, error = "invalid_copy_destination" };

        if (!payload.TryGetProperty("graph", out JsonElement graph)
            || graph.ValueKind != JsonValueKind.Object
            || !graph.TryGetProperty("schemaVersion", out JsonElement version)
            || version.GetInt32() != 1)
            return new { ok = false, error = "invalid_scene_graph" };
        string finalDestination = destination;
        if (Directory.Exists(finalDestination)) return new { ok = false, error = "destination_exists" };
        destination = finalDestination + ".pending-" + Guid.NewGuid().ToString("N");
        if (!_paths.Policy.IsSafeAbsolute(destination)) return new { ok = false, error = "invalid_copy_destination" };
        string sourceDb = Path.Combine(source, "game.db");
        string targetDb = Path.Combine(destination, "game.db");
        _paths.Policy.DemandDatabase(sourceDb);
        _paths.Policy.DemandDatabase(targetDb);
        if (!File.Exists(sourceDb)) return new { ok = false, error = "source_missing" };
        CleanupAbandonedStaging();

        // Enumerate and verify before creating the destination. Junctions and links fail closed.
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(source);
        while (pending.Count > 0)
        {
            string directory = pending.Pop();
            _paths.Policy.Demand(directory);
            foreach (string child in Directory.EnumerateDirectories(directory))
            {
                _paths.Policy.Demand(child);
                pending.Push(child);
            }
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                _paths.Policy.Demand(file);
                files.Add(file);
            }
        }

        try
        {
            Directory.CreateDirectory(destination);
            // SQLite's backup API gives a consistent snapshot even if the source has a WAL.
            using (var input = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = sourceDb, Mode = SqliteOpenMode.ReadOnly }.ToString()))
            using (var output = SqliteDatabase.OpenDatabase(targetDb))
            {
                input.Open();
                input.BackupDatabase(output);
            }
            foreach (string file in files)
            {
                if (string.Equals(file, sourceDb, StringComparison.OrdinalIgnoreCase)
                    || file.EndsWith("-wal", StringComparison.OrdinalIgnoreCase)
                    || file.EndsWith("-shm", StringComparison.OrdinalIgnoreCase)
                    || file.EndsWith("-journal", StringComparison.OrdinalIgnoreCase)) continue;
                string target = Path.Combine(destination, Path.GetRelativePath(source, file));
                _paths.Policy.Demand(target);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (file.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
                {
                    _paths.Policy.DemandDatabase(file);
                    _paths.Policy.DemandDatabase(target);
                    using var sourceConnection = new SqliteConnection(new SqliteConnectionStringBuilder
                        { DataSource = file, Mode = SqliteOpenMode.ReadOnly }.ToString());
                    using var destinationConnection = SqliteDatabase.OpenDatabase(target);
                    sourceConnection.Open();
                    sourceConnection.BackupDatabase(destinationConnection);
                    RebaseSceneDatabase(destinationConnection, from, to);
                }
                else File.Copy(file, target, overwrite: false);
            }
            using var database = SqliteDatabase.OpenDatabase(targetDb);
            SqliteDatabase.EnsureGameSchema(database);
            using var transaction = database.BeginTransaction();
            var documents = new List<(string Key, string Json)>();
            using (var query = database.CreateCommand())
            {
                query.Transaction = transaction;
                query.CommandText = "SELECT document_key,json_text FROM documents";
                using var reader = query.ExecuteReader();
                while (reader.Read()) documents.Add((reader.GetString(0), reader.GetString(1)));
            }
            foreach (var document in documents)
            {
                var content = JsonNode.Parse(document.Json);
                Rebase(content, $"Games/{from}/", $"Games/{to}/");
                Write(document.Key, content!.ToJsonString());
            }
            var nextGraph = JsonNode.Parse(graph.GetRawText());
            Rebase(nextGraph, $"Games/{from}/", $"Games/{to}/");
            Write("sceneGraph", nextGraph!.ToJsonString());
            transaction.Commit();
            transaction.Dispose();
            database.Dispose();
            _paths.Policy.Demand(destination);
            _paths.Policy.Demand(finalDestination);
            Directory.Move(destination, finalDestination);
            return new { ok = true, folder = to };

            void Write(string key, string json)
            {
                using var command = database.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "INSERT INTO documents(document_key,json_text,schema_version,updated_utc) "
                    + "VALUES($key,$json,1,$now) ON CONFLICT(document_key) DO UPDATE SET json_text=$json,updated_utc=$now";
                command.Parameters.AddWithValue("$key", key);
                command.Parameters.AddWithValue("$json", json);
                command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
                command.ExecuteNonQuery();
            }
        }
        catch
        {
            // Only remove our unique staging tree after checking every descendant.
            // A reparse point or replaced path fails closed and is left for inspection.
            try
            {
                if (Directory.Exists(destination) && _paths.Policy.IsSafeAbsolute(destination))
                {
                    var pendingPaths = new Stack<string>();
                    pendingPaths.Push(destination);
                    while (pendingPaths.Count > 0)
                    {
                        string directory = pendingPaths.Pop();
                        _paths.Policy.Demand(directory);
                        foreach (string child in Directory.EnumerateDirectories(directory)) pendingPaths.Push(child);
                        foreach (string file in Directory.EnumerateFiles(directory)) _paths.Policy.Demand(file);
                    }
                    Directory.Delete(destination, recursive: true);
                }
            }
            catch { /* Preserve the original copy error; unsafe staging is left untouched. */ }
            throw;
        }
    }

    private void CleanupAbandonedStaging()
    {
        string gamesRoot = Path.GetFullPath(_paths._gamesFolder);
        if (!Directory.Exists(gamesRoot)) return;
        DateTime cutoff = DateTime.UtcNow.AddDays(-7);
        foreach (string candidate in Directory.EnumerateDirectories(gamesRoot, "Scenes-*.pending-*"))
        {
            try
            {
                string path = Path.GetFullPath(candidate);
                string name = Path.GetFileName(path);
                int marker = name.LastIndexOf(".pending-", StringComparison.Ordinal);
                if (!string.Equals(Path.GetDirectoryName(path), gamesRoot, StringComparison.OrdinalIgnoreCase)
                    || marker <= "Scenes-".Length
                    || !Guid.TryParseExact(name[(marker + ".pending-".Length)..], "N", out _)
                    || Directory.GetLastWriteTimeUtc(path) > cutoff) continue;
                var pendingPaths = new Stack<string>();
                pendingPaths.Push(path);
                while (pendingPaths.Count > 0)
                {
                    string directory = pendingPaths.Pop();
                    _paths.Policy.Demand(directory);
                    foreach (string child in Directory.EnumerateDirectories(directory)) pendingPaths.Push(child);
                    foreach (string child in Directory.EnumerateFiles(directory)) _paths.Policy.Demand(child);
                }
                Directory.Delete(path, recursive: true);
            }
            catch { /* Leave unsafe or in-use staging untouched; never block a new copy. */ }
        }
    }

    private static void RebaseSceneDatabase(SqliteConnection database, string from, string to)
    {
        SqliteDatabase.EnsureGameSchema(database);
        using var transaction = database.BeginTransaction();
        foreach (string table in new[] { "documents", "document_history" })
        {
            string keyColumn = table == "documents" ? "document_key" : "history_id";
            var rows = new List<(object Key, string Json)>();
            using (var read = database.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText = $"SELECT {keyColumn}, json_text FROM {table}";
                using var reader = read.ExecuteReader();
                while (reader.Read()) rows.Add((reader.GetValue(0), reader.GetString(1)));
            }
            foreach (var row in rows)
            {
                var document = JsonNode.Parse(row.Json);
                Rebase(document, $"Games/{from}/", $"Games/{to}/");
                using var write = database.CreateCommand();
                write.Transaction = transaction;
                write.CommandText = $"UPDATE {table} SET json_text=$json WHERE {keyColumn}=$key";
                write.Parameters.AddWithValue("$json", document!.ToJsonString());
                write.Parameters.AddWithValue("$key", row.Key);
                write.ExecuteNonQuery();
            }
        }
        transaction.Commit();
    }

    private static void Rebase(JsonNode? node, string from, string to)
    {
        if (node is JsonObject obj)
            foreach (var pair in obj.ToArray())
            {
                if (pair.Value is JsonValue value && value.TryGetValue<string>(out string? text)
                    && text.StartsWith(from, StringComparison.Ordinal)) obj[pair.Key] = to + text[from.Length..];
                else Rebase(pair.Value, from, to);
            }
        if (node is JsonArray array)
            for (int index = 0; index < array.Count; index++)
            {
                if (array[index] is JsonValue value && value.TryGetValue<string>(out string? text)
                    && text.StartsWith(from, StringComparison.Ordinal)) array[index] = to + text[from.Length..];
                else Rebase(array[index], from, to);
            }
    }
}
