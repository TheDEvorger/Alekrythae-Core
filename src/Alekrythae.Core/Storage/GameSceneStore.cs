using System;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using static AlekrythaeCore.Storage.ApiPayload;
using static AlekrythaeCore.Storage.SqliteDatabase;

namespace AlekrythaeCore.Storage;

internal sealed class GameSceneStore
{
    private static readonly Regex SceneId = new("^[a-zA-Z0-9_-]{1,80}$", RegexOptions.Compiled);
    private readonly GamePaths _paths;
    public GameSceneStore(GamePaths paths) => _paths = paths;

    private bool Resolve(JsonElement payload, out string folder, out string sceneId,
        out string adventurePath, out string scenePath, out string databasePath)
    {
        folder = ReadString(payload, "folder");
        sceneId = ReadString(payload, "sceneId");
        adventurePath = scenePath = databasePath = string.Empty;
        if (!SceneId.IsMatch(sceneId) || !_paths.TryResolveGameFolder(folder, out folder, out adventurePath))
            return false;
        if (!File.Exists(Path.Combine(adventurePath, "game.db"))) return false;
        scenePath = Path.Combine(adventurePath, "Mekanlar", sceneId);
        databasePath = Path.Combine(scenePath, "scene.db");
        if (!_paths.Policy.IsSafeAbsolute(scenePath) || !_paths.Policy.IsSafeAbsolute(databasePath)) return false;
        return true;
    }

    public object Read(JsonElement payload)
    {
        if (!Resolve(payload, out _, out string sceneId, out _, out _, out string databasePath))
            return new { ok = false, error = "invalid_scene_path" };
        if (!File.Exists(databasePath)) return new { ok = true, exists = false };
        _paths.Policy.DemandDatabase(databasePath);
        using var connection = OpenDatabase(databasePath);
        EnsureGameSchema(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT json_text FROM documents WHERE document_key = 'art' LIMIT 1";
        string? json = command.ExecuteScalar() as string;
        if (json == null) return new { ok = true, exists = false };
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("sceneId", out JsonElement id) || id.GetString() != sceneId)
            return new { ok = false, error = "scene_identity_mismatch" };
        return new { ok = true, exists = true, data = document.RootElement.Clone() };
    }

    public object Write(JsonElement payload)
    {
        if (!Resolve(payload, out _, out string sceneId, out _, out string scenePath, out string databasePath))
            return new { ok = false, error = "invalid_scene_path" };
        if (!payload.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("sceneId", out JsonElement id) || id.GetString() != sceneId ||
            !data.TryGetProperty("schemaVersion", out JsonElement schema) || schema.GetInt32() != 1 ||
            !data.TryGetProperty("revision", out JsonElement nextRevision) ||
            !nextRevision.TryGetInt32(out int revision) || revision < 0 ||
            !data.TryGetProperty("content", out JsonElement content) || content.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("expectedRevision", out JsonElement expected) ||
            !expected.TryGetInt32(out int priorRevision) || priorRevision < -1 || revision != priorRevision + 1)
            return new { ok = false, error = "invalid_scene_document" };
        _paths.Policy.DemandDatabase(databasePath);
        Directory.CreateDirectory(scenePath);
        Directory.CreateDirectory(Path.Combine(scenePath, "images"));
        using var connection = OpenDatabase(databasePath);
        EnsureGameSchema(connection);
        using var transaction = connection.BeginTransaction();
        using var read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT json_text FROM documents WHERE document_key = 'art' LIMIT 1";
        string? old = read.ExecuteScalar() as string;
        int currentRevision = -1;
        if (old != null)
        {
            using var previous = JsonDocument.Parse(old);
            if (!previous.RootElement.TryGetProperty("revision", out JsonElement oldRevision) ||
                !oldRevision.TryGetInt32(out currentRevision))
                return new { ok = false, error = "invalid_scene_document" };
        }
        if (currentRevision != priorRevision) return new { ok = false, error = "scene_revision_conflict" };
        string now = DateTimeOffset.UtcNow.ToString("O");
        if (old != null)
        {
            using var history = connection.CreateCommand();
            history.Transaction = transaction;
            history.CommandText = "INSERT INTO document_history(document_key,json_text,saved_utc) VALUES('art',$json,$now)";
            history.Parameters.AddWithValue("$json", old);
            history.Parameters.AddWithValue("$now", now);
            history.ExecuteNonQuery();
        }
        using var write = connection.CreateCommand();
        write.Transaction = transaction;
        write.CommandText = "INSERT INTO documents(document_key,json_text,schema_version,updated_utc) " +
            "VALUES('art',$json,1,$now) ON CONFLICT(document_key) DO UPDATE SET json_text=$json,updated_utc=$now";
        write.Parameters.AddWithValue("$json", data.GetRawText());
        write.Parameters.AddWithValue("$now", now);
        write.ExecuteNonQuery();
        using var prune = connection.CreateCommand();
        prune.Transaction = transaction;
        prune.CommandText = "DELETE FROM document_history WHERE history_id IN " +
            "(SELECT history_id FROM document_history WHERE document_key='art' ORDER BY history_id DESC LIMIT -1 OFFSET 50)";
        prune.ExecuteNonQuery();
        transaction.Commit();
        return new { ok = true, revision };
    }

    public object ImportImage(JsonElement payload)
    {
        if (!Resolve(payload, out string folder, out string sceneId, out string adventurePath,
            out string scenePath, out _)) return new { ok = false, error = "invalid_scene_path" };
        string requested = ReadString(payload, "path");
        string source = Path.IsPathFullyQualified(requested) ? Path.GetFullPath(requested) :
            Path.GetFullPath(Path.Combine(_paths._rootFolder, requested.Replace('/', Path.DirectorySeparatorChar)));
        string prefix = adventurePath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
            return new { ok = false, error = "image_outside_adventure" };
        string extension = Path.GetExtension(source).ToLowerInvariant();
        if (extension is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".bmp" or ".svg" or ".avif"))
            return new { ok = false, error = "unsupported_scene_image" };
        _paths.Policy.Demand(source);
        string images = Path.Combine(scenePath, "images");
        _paths.Policy.Demand(images);
        Directory.CreateDirectory(images);
        string filename = Guid.NewGuid().ToString("N") + extension;
        string target = Path.Combine(images, filename);
        _paths.Policy.Demand(target);
        string temporary = target + ".tmp";
        File.Copy(source, temporary, overwrite: false);
        File.Move(temporary, target);
        return new { ok = true, path = $"Games/{folder}/Mekanlar/{sceneId}/images/{filename}" };
    }
}
