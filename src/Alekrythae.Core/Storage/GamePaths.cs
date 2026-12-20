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

internal sealed class GamePaths
{
    private static readonly Regex DocumentKeyPattern =
        new Regex(@"^[a-zA-Z0-9_.-]{1,80}$", RegexOptions.Compiled);

    private static readonly HashSet<string> AllowedModes =
        new HashSet<string>(StringComparer.Ordinal)
        {
                "alekrytha",
                "real_world",
                "other_realm"
        };

    private static readonly HashSet<string> ReservedWindowsNames =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
                "CON", "PRN", "AUX", "NUL", "CLOCK$",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

    internal readonly string _rootFolder;
    internal readonly SandboxPathPolicy Policy;
    internal readonly string _dataFolder;
    internal readonly string _gamesFolder;
    internal readonly string _templatesFolder;
    internal readonly string _registryPath;

    public GamePaths(string rootFolder)
    {
        _rootFolder = Path.GetFullPath(rootFolder)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Policy = new SandboxPathPolicy(_rootFolder);
        _dataFolder = Path.Combine(_rootFolder, "Data");
        _gamesFolder = Path.Combine(_rootFolder, "Games");
        _templatesFolder = Path.Combine(_rootFolder, "Templates");
        _registryPath = Path.Combine(_dataFolder, "meggy.db");
    }

    public bool TryGetGameRequest(
        JsonElement payload,
        out string folder,
        out string key,
        out string gameDb,
        out object? error)
    {
        folder = ReadString(payload, "folder");
        key = ReadString(payload, "key");
        gameDb = string.Empty;
        error = null;

        if (!DocumentKeyPattern.IsMatch(key))
        {
            error = new { ok = false, error = "invalid_document_key" };
            return false;
        }

        if (!TryResolveGameFolder(folder, out folder, out string gameFolder))
        {
            error = new { ok = false, error = "invalid_adventure_folder" };
            return false;
        }

        gameDb = Path.Combine(gameFolder, "game.db");
        if (!Policy.IsSafeAbsolute(gameDb))
        {
            error = new { ok = false, error = "invalid_path" };
            return false;
        }
        return true;
    }

    public bool TryResolveGameFolder(
        string candidate,
        out string safeFolder,
        out string fullPath)
    {
        safeFolder = string.Empty;
        fullPath = string.Empty;
        if (!TryNormalizeFolder(candidate, out safeFolder))
            return false;


        string gamesRoot = Path.GetFullPath(_gamesFolder)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        string resolved = Path.GetFullPath(Path.Combine(_gamesFolder, safeFolder));
        if (!resolved.StartsWith(gamesRoot, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!Policy.IsSafeAbsolute(resolved)) return false;
        fullPath = resolved;
        return true;
    }

    public static bool TryNormalizeFolder(string candidate, out string folder)
    {
        folder = (candidate ?? string.Empty).Normalize(NormalizationForm.FormC).Trim()
            .TrimEnd('.', ' ');
        string deviceStem = folder.Split('.')[0];
        if (string.IsNullOrWhiteSpace(folder)
            || folder.Length > 120
            || folder == "."
            || folder == ".."
            || ReservedWindowsNames.Contains(deviceStem)
            || !string.Equals(folder, Path.GetFileName(folder), StringComparison.Ordinal)
            || folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            folder = string.Empty;
            return false;
        }

        return true;
    }

    public static string NormalizeMode(string? mode)
    {
        string value = mode ?? string.Empty;
        return AllowedModes.Contains(value) ? value : "other_realm";
    }

}
