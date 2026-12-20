using System;
using System.IO;
using System.Collections.Generic;
using System.Text.Json;

namespace AlekrythaeCore.Storage;

internal sealed class FileApiService : IStorageApiService
{
    private readonly SandboxPathPolicy _paths;
    public FileApiService(SandboxPathPolicy paths) => _paths = paths;
    public bool TryHandleApi(string operation, JsonElement payload, out object result)
    {
        if (!operation.StartsWith("fs.", StringComparison.Ordinal)) { result = null!; return false; }
        try { result = Handle(operation, payload); }
        catch (Exception ex) { result = new { ok = false, error = ex.Message }; }
        return true;
    }

    private object Handle(string op, JsonElement payload)
    {
        string relPath = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("path", out var node)
            ? node.GetString() ?? "" : "";
        switch (op)
        {
            // ─── fs.list ───
            case "fs.list":
                {
                    string? safePath = _paths.Resolve(relPath, allowRoot: true);
                    if (safePath == null) { return new { ok = false, error = "invalid_path" }; }
                    if (!Directory.Exists(safePath)) { return new { ok = false, error = "not_found" }; }

                    var items = new List<object>();
                    foreach (var d in Directory.EnumerateDirectories(safePath))
                    {
                        if (!_paths.IsSafeAbsolute(d)) continue;
                        items.Add(new { name = Path.GetFileName(d), type = "directory" });
                    }
                    foreach (var f in Directory.EnumerateFiles(safePath))
                    {
                        if (!_paths.IsSafeAbsolute(f)) continue;
                        try { items.Add(new { name = Path.GetFileName(f), type = "file", size = new FileInfo(f).Length }); }
                        catch (IOException) { } // Disappeared or unreadable during enumeration.
                        catch (UnauthorizedAccessException) { }
                    }

                    return new { ok = true, items };
                }

            // ─── fs.readText ───
            case "fs.readText":
                {
                    string? safePath = _paths.Resolve(relPath);
                    if (safePath == null) { return new { ok = false, error = "invalid_path" }; }
                    if (!File.Exists(safePath)) { return new { ok = false, error = "not_found" }; }

                    string content = File.ReadAllText(safePath, System.Text.Encoding.UTF8);
                    return new { ok = true, content };
                }

            // ─── fs.writeText ───
            case "fs.writeText":
                {
                    string? safePath = _paths.Resolve(relPath);
                    if (safePath == null) { return new { ok = false, error = "invalid_path" }; }

                    string content = "";
                    if (payload.ValueKind == JsonValueKind.Object &&
                        payload.TryGetProperty("content", out var cEl))
                        content = cEl.GetString() ?? "";

                    string? dir = Path.GetDirectoryName(safePath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);

                    // BOM'suz + atomik yazma: önce .tmp'a yaz, sonra tek adımda yerine taşı.
                    // Böylece yazma sırasında çökme/güç kesintisi olsa bile hedef dosya
                    // ya eski ya yeni tam haliyle kalır; ayrıca BOM eklenmez.
                    _paths.Demand(safePath);
                    AtomicFile.WriteText(safePath, content);
                    return new { ok = true };
                }

            // ─── fs.readJson ───
            case "fs.readJson":
                {
                    string? safePath = _paths.Resolve(relPath);
                    if (safePath == null) { return new { ok = false, error = "invalid_path" }; }
                    if (!File.Exists(safePath)) { return new { ok = false, error = "not_found" }; }

                    try
                    {
                        using var json = JsonDocument.Parse(File.ReadAllText(safePath, System.Text.Encoding.UTF8));
                        return new { ok = true, data = json.RootElement.Clone() };
                    }
                    catch (JsonException) { return new { ok = false, error = "invalid_json" }; }
                }

            // ─── fs.writeJson ───
            case "fs.writeJson":
                {
                    string? safePath = _paths.Resolve(relPath);
                    if (safePath == null) { return new { ok = false, error = "invalid_path" }; }

                    string jsonContent = "{}";
                    if (payload.ValueKind == JsonValueKind.Object &&
                        payload.TryGetProperty("data", out var dataEl))
                    {
                        jsonContent = JsonSerializer.Serialize(dataEl, new JsonSerializerOptions { WriteIndented = true });
                    }

                    string? dir = Path.GetDirectoryName(safePath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);

                    // BOM'suz + atomik yazma: önce .tmp'a yaz, sonra tek adımda yerine taşı.
                    _paths.Demand(safePath);
                    AtomicFile.WriteText(safePath, jsonContent);
                    return new { ok = true };
                }

            // ─── fs.exists ───
            case "fs.exists":
                {
                    string? safePath = _paths.Resolve(relPath);
                    if (safePath == null) { return new { ok = false, error = "invalid_path" }; }

                    if (File.Exists(safePath))
                        return new { ok = true, exists = true, type = "file" };
                    else if (Directory.Exists(safePath))
                        return new { ok = true, exists = true, type = "directory" };
                    else
                        return new { ok = true, exists = false };
                }

            // ─── fs.mkdir ───
            case "fs.mkdir":
                {
                    string? safePath = _paths.Resolve(relPath);
                    if (safePath == null) { return new { ok = false, error = "invalid_path" }; }

                    Directory.CreateDirectory(safePath);
                    return new { ok = true };
                }

            // ─── fs.delete ───
            case "fs.delete":
                {
                    string? safePath = _paths.Resolve(relPath);
                    if (safePath == null) { return new { ok = false, error = "invalid_path" }; }

                    if (Directory.Exists(safePath))
                    {
                        // Güvenlik: klasör silme kapalı
                        return new { ok = false, error = "directory_delete_disabled" };
                    }
                    if (!File.Exists(safePath))
                    {
                        return new { ok = false, error = "not_found" };
                    }

                    File.Delete(safePath);
                    return new { ok = true };
                }

            // ─── fs.move ───
            case "fs.move":
                {
                    string sourceRel = "";
                    string destinationRel = "";
                    if (payload.ValueKind == JsonValueKind.Object)
                    {
                        if (payload.TryGetProperty("source", out var sourceEl)) sourceRel = sourceEl.GetString() ?? "";
                        if (payload.TryGetProperty("destination", out var destinationEl)) destinationRel = destinationEl.GetString() ?? "";
                    }
                    string? sourcePath = _paths.Resolve(sourceRel);
                    string? destinationPath = _paths.Resolve(destinationRel);
                    if (sourcePath == null || destinationPath == null)
                    {
                        return new { ok = false, error = "invalid_path" };
                    }
                    if (string.Equals(sourcePath, destinationPath, StringComparison.OrdinalIgnoreCase))
                    {
                        return new { ok = true };
                    }
                    if (File.Exists(destinationPath) || Directory.Exists(destinationPath))
                    {
                        return new { ok = false, error = "destination_exists" };
                    }
                    string? destinationParent = Path.GetDirectoryName(destinationPath);
                    if (!string.IsNullOrEmpty(destinationParent)) Directory.CreateDirectory(destinationParent);
                    if (Directory.Exists(sourcePath)) Directory.Move(sourcePath, destinationPath);
                    else if (File.Exists(sourcePath)) File.Move(sourcePath, destinationPath);
                    else
                    {
                        return new { ok = false, error = "not_found" };
                    }
                    return new { ok = true };
                }

            // ─── fs.deleteTree ───
            case "fs.deleteTree":
                {
                    string? safePath = _paths.Resolve(relPath);
                    if (safePath == null)
                    {
                        return new { ok = false, error = "invalid_path" };
                    }
                    string rootPath = _paths.Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    string dataRoot = Path.GetFullPath(Path.Combine(_paths.Root, "Data"));
                    if (string.Equals(safePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), rootPath, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(safePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), dataRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                    {
                        return new { ok = false, error = "protected_path" };
                    }
                    if (!Directory.Exists(safePath))
                    {
                        return new { ok = false, error = "not_found" };
                    }
                    Directory.Delete(safePath, true);
                    return new { ok = true };
                }

            // ─── fs.writeBinary ───
            case "fs.writeBinary":
                {
                    string? safePath = _paths.Resolve(relPath);
                    if (safePath == null) { return new { ok = false, error = "invalid_path" }; }

                    string base64 = "";
                    if (payload.ValueKind == JsonValueKind.Object &&
                        payload.TryGetProperty("base64", out var b64El))
                        base64 = b64El.GetString() ?? "";

                    if (string.IsNullOrEmpty(base64)) { return new { ok = false, error = "empty_data" }; }

                    string? dir = Path.GetDirectoryName(safePath);
                    if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                        Directory.CreateDirectory(dir);

                    byte[] bytes = Convert.FromBase64String(base64);
                    _paths.Demand(safePath);
                    AtomicFile.WriteBytes(safePath, bytes);
                    return new { ok = true };
                }


            default: return new { ok = false, error = "unknown_op" };
        }
    }
}
