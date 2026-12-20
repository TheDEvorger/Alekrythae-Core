using System;
using System.IO;

namespace AlekrythaeCore.Storage;

/// <summary>One path boundary for file and database APIs. No directories are created during validation.</summary>
internal sealed class SandboxPathPolicy
{
    public string Root { get; }
    private readonly string _prefix;

    public SandboxPathPolicy(string root)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _prefix = Path.EndsInDirectorySeparator(Root) ? Root : Root + Path.DirectorySeparatorChar;
    }

    public string? Resolve(string? relative, bool allowRoot = false)
    {
        if (string.IsNullOrWhiteSpace(relative))
            return allowRoot && IsSafeAbsolute(Root) ? Root : null;
        // Reject alternate data streams as well as rooted, device and UNC paths.
        if (Path.IsPathRooted(relative) || relative.Contains(':')) return null;
        try
        {
            string full = Path.GetFullPath(Path.Combine(Root, relative));
            if (!allowRoot && string.Equals(Path.TrimEndingDirectorySeparator(full), Root, StringComparison.OrdinalIgnoreCase))
                return null;
            return IsSafeAbsolute(full) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool IsSafeAbsolute(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            if (!full.StartsWith(_prefix, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(Path.TrimEndingDirectorySeparator(full), Root, StringComparison.OrdinalIgnoreCase)) return false;
            if (!IsOrdinaryPath(Root)) return false;
            string relative = Path.GetRelativePath(Root, full);
            if (relative == ".") return true;
            string current = Root;
            foreach (string part in relative.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.Contains(':')) return false;
                current = Path.Combine(current, part);
                if (!IsOrdinaryPath(current)) return false;
            }
            return true;
        }
        catch { return false; }
    }

    public void Demand(string path)
    {
        if (!IsSafeAbsolute(path)) throw new IOException("invalid_path");
    }

    public void DemandDatabase(string path)
    {
        Demand(path);
        Demand(path + "-wal");
        Demand(path + "-shm");
        Demand(path + "-journal");
    }

    private static bool IsOrdinaryPath(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0; }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        // Access denied and unreadable attributes must fail closed.
        catch { return false; }
    }
}
