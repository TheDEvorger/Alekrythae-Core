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

internal sealed class GameRegistryStore
{
    private readonly GamePaths _paths;
    public GameRegistryStore(GamePaths paths) => _paths = paths;
    public object ReadRegistry()
    {
        _paths.Policy.DemandDatabase(_paths._registryPath);
        Directory.CreateDirectory(_paths._dataFolder);
        using SqliteConnection connection = OpenDatabase(_paths._registryPath);
        EnsureRegistrySchema(connection);

        string activeId = string.Empty;
        using (SqliteCommand state = connection.CreateCommand())
        {
            state.CommandText = "SELECT value FROM app_state WHERE key = 'active_adventure_id' LIMIT 1;";
            activeId = state.ExecuteScalar() as string ?? string.Empty;
        }

        var adventures = new List<object>();
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = @"
                    SELECT id, name, folder, cover, mode, cover_policy, created_at, updated_at
                    FROM adventures
                    ORDER BY created_at COLLATE NOCASE, name COLLATE NOCASE;";

            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                adventures.Add(new
                {
                    id = reader.GetString(0),
                    name = reader.GetString(1),
                    folder = reader.GetString(2),
                    cover = reader.GetString(3),
                    mode = reader.GetString(4),
                    coverPolicy = reader.GetString(5),
                    createdAt = reader.GetString(6),
                    updatedAt = reader.GetString(7)
                });
            }
        }

        return new
        {
            ok = true,
            data = new
            {
                meta = new
                {
                    schemaVersion = 2,
                    app = "Alekrythae Adventure Registry",
                    storage = "portable-sqlite"
                },
                activeId,
                adventures
            }
        };
    }

    public object WriteRegistry(JsonElement payload)
    {
        JsonElement registry = ReadObject(payload, "data");
        if (registry.ValueKind != JsonValueKind.Object)
            return new { ok = false, error = "invalid_registry" };

        JsonElement adventuresNode = registry.TryGetProperty("adventures", out JsonElement list)
            ? list
            : default;
        if (adventuresNode.ValueKind != JsonValueKind.Array)
            return new { ok = false, error = "invalid_adventure_list" };

        string activeId = ReadString(registry, "activeId");
        var rows = new List<AdventureRow>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (JsonElement item in adventuresNode.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                return new { ok = false, error = "invalid_adventure_record" };

            string id = ReadString(item, "id").Trim();
            string name = ReadString(item, "name").Trim();
            string folder = ReadString(item, "folder").Trim();
            string cover = ReadString(item, "cover");
            string mode = NormalizeMode(ReadString(item, "mode"));
            string coverPolicy = ReadString(item, "coverPolicy");
            string createdAt = ReadString(item, "createdAt");
            string updatedAt = ReadString(item, "updatedAt");

            if (string.IsNullOrWhiteSpace(id) || id.Length > 160)
                return new { ok = false, error = "invalid_adventure_id" };
            if (string.IsNullOrWhiteSpace(name) || name.Length > 120)
                return new { ok = false, error = "invalid_adventure_name" };
            if (!TryNormalizeFolder(folder, out string safeFolder))
                return new { ok = false, error = "invalid_adventure_folder" };
            if (!ids.Add(id) || !folders.Add(safeFolder))
                return new { ok = false, error = "duplicate_adventure" };

            string now = DateTimeOffset.UtcNow.ToString("O");
            rows.Add(new AdventureRow(
                id,
                name,
                safeFolder,
                cover ?? string.Empty,
                mode,
                string.IsNullOrWhiteSpace(coverPolicy) ? "none" : coverPolicy,
                string.IsNullOrWhiteSpace(createdAt) ? now : createdAt,
                string.IsNullOrWhiteSpace(updatedAt) ? now : updatedAt));
        }

        if (!string.IsNullOrEmpty(activeId) && !ids.Contains(activeId))
            activeId = rows.Count > 0 ? rows[0].Id : string.Empty;

        _paths.Policy.DemandDatabase(_paths._registryPath);
        Directory.CreateDirectory(_paths._dataFolder);
        using SqliteConnection connection = OpenDatabase(_paths._registryPath);
        EnsureRegistrySchema(connection);
        using SqliteTransaction transaction = connection.BeginTransaction();

        using (SqliteCommand clear = connection.CreateCommand())
        {
            clear.Transaction = transaction;
            clear.CommandText = "DELETE FROM adventures;";
            clear.ExecuteNonQuery();
        }

        foreach (AdventureRow row in rows)
        {
            using SqliteCommand insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = @"
                    INSERT INTO adventures
                        (id, name, folder, cover, mode, cover_policy, created_at, updated_at)
                    VALUES
                        ($id, $name, $folder, $cover, $mode, $coverPolicy, $createdAt, $updatedAt);";
            insert.Parameters.AddWithValue("$id", row.Id);
            insert.Parameters.AddWithValue("$name", row.Name);
            insert.Parameters.AddWithValue("$folder", row.Folder);
            insert.Parameters.AddWithValue("$cover", row.Cover);
            insert.Parameters.AddWithValue("$mode", row.Mode);
            insert.Parameters.AddWithValue("$coverPolicy", row.CoverPolicy);
            insert.Parameters.AddWithValue("$createdAt", row.CreatedAt);
            insert.Parameters.AddWithValue("$updatedAt", row.UpdatedAt);
            insert.ExecuteNonQuery();
        }

        using (SqliteCommand state = connection.CreateCommand())
        {
            state.Transaction = transaction;
            state.CommandText = @"
                    INSERT INTO app_state(key, value)
                    VALUES('active_adventure_id', $activeId)
                    ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
            state.Parameters.AddWithValue("$activeId", activeId);
            state.ExecuteNonQuery();
        }

        transaction.Commit();
        return new { ok = true };
    }

    private sealed class AdventureRow
    {
        public AdventureRow(
            string id,
            string name,
            string folder,
            string cover,
            string mode,
            string coverPolicy,
            string createdAt,
            string updatedAt)
        {
            Id = id;
            Name = name;
            Folder = folder;
            Cover = cover;
            Mode = mode;
            CoverPolicy = coverPolicy;
            CreatedAt = createdAt;
            UpdatedAt = updatedAt;
        }

        public string Id { get; }
        public string Name { get; }
        public string Folder { get; }
        public string Cover { get; }
        public string Mode { get; }
        public string CoverPolicy { get; }
        public string CreatedAt { get; }
        public string UpdatedAt { get; }
    }
}
