using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace AlekrythaeCore.Runtime;

// Maintained by Core; JOA uses the same runtime routing sources.

public sealed record UnityLaunchPlan(string EntryPath, string PackageRoot, string PlayerPath, AlekRuntimeDirective Directive)
{
    public static UnityLaunchPlan Create(string entryPath, AlekRuntimeDirective directive)
    {
        string entry = Path.GetFullPath(entryPath), root = Path.GetDirectoryName(entry)!;
        string relative = directive.Player;
        if (!Regex.IsMatch(relative, @"^[A-Za-z0-9_./-]+\.exe$", RegexOptions.CultureInvariant) ||
            Path.IsPathRooted(relative) || relative.Contains('\\'))
            throw new InvalidDataException("Unity çalıştırıcısı paket içindeki göreli bir .exe yolu olmalı.");
        foreach (string part in relative.Split('/'))
            if (part.Length == 0 || part == "." || part == "..") throw new InvalidDataException("Unity yolu paket dışına çıkamaz.");
        string player = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!player.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unity yolu paket dışına çıkamaz.");
        string directory = Path.GetDirectoryName(player)!;
        RejectLinks(root, player);
        string data = Path.Combine(directory, Path.GetFileNameWithoutExtension(player) + "_Data");
        string library = Path.Combine(directory, "UnityPlayer.dll");
        RejectLinks(root, data); RejectLinks(root, library);
        if (!File.Exists(player) || !Directory.Exists(data) || !File.Exists(library))
            throw new FileNotFoundException("Unity uygulama dosyaları eksik. Runtime/Unity klasörünü tam olarak kurun.");
        return new UnityLaunchPlan(entry, root, player, directive);
    }
    private static void RejectLinks(string root, string target)
    {
        string relative = Path.GetRelativePath(root, target), current = root;
        foreach (string part in relative.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Unity çalıştırma yolunda sembolik bağlantı kullanılamaz.");
        }
    }
    public ProcessStartInfo StartInfo()
    {
        var info = new ProcessStartInfo(PlayerPath) { UseShellExecute = false, WorkingDirectory = PackageRoot };
        info.ArgumentList.Add("--alek-entry"); info.ArgumentList.Add(EntryPath);
        info.ArgumentList.Add("--alek-root"); info.ArgumentList.Add(PackageRoot);
        foreach (string argument in Directive.Arguments) info.ArgumentList.Add(argument);
        return info;
    }
}
