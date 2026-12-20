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

internal sealed class GameFolderService
{
    private readonly GamePaths _paths;
    public GameFolderService(GamePaths paths) => _paths = paths;
    public object EnsureGame(JsonElement payload)
    {
        string folder = ReadString(payload, "folder");
        if (!_paths.TryResolveGameFolder(folder, out string safeFolder, out string gameFolder))
            return new { ok = false, error = "invalid_adventure_folder" };

        string mode = NormalizeMode(ReadString(payload, "mode"));
        Directory.CreateDirectory(gameFolder);
        EnsureMediaFolders(gameFolder, _paths.Policy);

        string gameDb = Path.Combine(gameFolder, "game.db");
        _paths.Policy.DemandDatabase(gameDb);
        bool created = !File.Exists(gameDb);
        if (created && string.Equals(mode, "alekrytha", StringComparison.Ordinal))
        {
            string template = Path.Combine(_paths._templatesFolder, "Alekrytha", "game.db");
            _paths.Policy.Demand(template);
            if (File.Exists(template))
                File.Copy(template, gameDb, overwrite: false);
        }

        using SqliteConnection connection = OpenDatabase(gameDb);
        EnsureGameSchema(connection);
        SetGameMeta(connection, "mode", mode);
        SetGameMeta(connection, "folder", safeFolder);

        return new
        {
            ok = true,
            created,
            folder = safeFolder,
            path = $"Games/{safeFolder}/game.db"
        };
    }

    public object DeleteGame(JsonElement payload)
    {
        string folder = ReadString(payload, "folder");
        if (!_paths.TryResolveGameFolder(folder, out _, out string gameFolder))
            return new { ok = false, error = "invalid_adventure_folder" };

        if (!Directory.Exists(gameFolder))
            return new { ok = true, deleted = false };

        Directory.Delete(gameFolder, recursive: true);
        return new { ok = true, deleted = true };
    }

    public object RenameGame(JsonElement payload)
    {
        string oldFolder = ReadString(payload, "oldFolder");
        string newFolder = ReadString(payload, "newFolder");
        if (!_paths.TryResolveGameFolder(oldFolder, out _, out string oldPath)
            || !_paths.TryResolveGameFolder(newFolder, out string safeNewFolder, out string newPath))
        {
            return new { ok = false, error = "invalid_adventure_folder" };
        }

        if (!Directory.Exists(oldPath))
            return new { ok = false, error = "not_found" };
        if (Directory.Exists(newPath) || File.Exists(newPath))
            return new { ok = false, error = "destination_exists" };

        _paths.Policy.DemandDatabase(Path.Combine(oldPath, "game.db"));
        Directory.Move(oldPath, newPath);
        string gameDb = Path.Combine(newPath, "game.db");
        if (File.Exists(gameDb))
        {
            using SqliteConnection connection = OpenDatabase(gameDb);
            EnsureGameSchema(connection);
            SetGameMeta(connection, "folder", safeNewFolder);
        }

        return new { ok = true, folder = safeNewFolder };
    }

    internal static void EnsureMediaFolders(string gameFolder, SandboxPathPolicy? policy = null)
    {
        string media = Path.Combine(gameFolder, "Media");
        string[] paths =
        {
                media,
                Path.Combine(media, "Adventure"),
                Path.Combine(media, "Characters"),
                Path.Combine(media, "Locations"),
                Path.Combine(media, "Lore"),
                Path.Combine(media, "Map"),
                Path.Combine(media, "Reverie"),
                Path.Combine(media, "Audio"),
                Path.Combine(media, "Music"),
                Path.Combine(media, "Ambiance"),
                Path.Combine(media, "Effects"),
                Path.Combine(media, "Backgrounds"),
                Path.Combine(media, "Events")
            };

        foreach (string path in paths)
        {
            policy?.Demand(path);
            Directory.CreateDirectory(path);
        }
    }

}
