using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AlekrythaeCore.Runtime;

// Maintained by Core; JOA uses the same runtime routing sources.

public sealed record AlekRuntimeDirective(string Player, IReadOnlyList<string> Arguments)
{
    private static readonly Regex Directive = new(@"^\s*//\s*alek\.(runtime|unity\.player|unity\.arguments)\s*=\s*(.*?)\s*$",
        RegexOptions.CultureInvariant);

    public static AlekRuntimeDirective? Read(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".alek", StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) return null;
        using var input = new StreamReader(path, Encoding.UTF8, true);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        int bytes = 0;
        for (int line = 0; line < 32; line++)
        {
            // Read the bounded comment header only. Never evaluate .alek JavaScript.
            var buffer = new StringBuilder();
            bool code = false, started = false;
            while (input.Peek() >= 0 && input.Peek() != '\n')
            {
                if (++bytes > 8192)
                {
                    if (values.Count == 0) return null;
                    throw new InvalidDataException(".alek başlangıç başlığı çok uzun.");
                }
                char next = (char)input.Read();
                if (!started && !char.IsWhiteSpace(next))
                {
                    started = true;
                    if (next != '/' || input.Peek() != '/') { code = true; break; }
                }
                buffer.Append(next);
            }
            if (code) break;
            if (input.Peek() == '\n') { input.Read(); bytes++; }
            string text = buffer.ToString().Trim();
            if (text.Length > 0 && !text.StartsWith("//", StringComparison.Ordinal)) break;
            var match = Directive.Match(text);
            if (match.Success && !values.TryAdd(match.Groups[1].Value, match.Groups[2].Value))
                throw new InvalidDataException("Yinelenen .alek çalışma ortamı ayarı.");
            if (input.EndOfStream) break;
        }
        if (!values.TryGetValue("runtime", out string? runtime))
        {
            if (values.Count != 0) throw new InvalidDataException("Unity ayarları için alek.runtime gerekli.");
            return null;
        }
        if (runtime == "webview2")
        {
            if (values.Count != 1) throw new InvalidDataException("WebView2 başlığında Unity ayarı kullanılamaz.");
            return null;
        }
        if (runtime != "unity") throw new InvalidDataException("Desteklenmeyen .alek çalışma ortamı: " + runtime);
        if (!values.TryGetValue("unity.player", out string? player) || string.IsNullOrWhiteSpace(player))
            throw new InvalidDataException("alek.unity.player ayarı gerekli.");
        string[] arguments;
        try
        {
            arguments = values.TryGetValue("unity.arguments", out string? json)
                ? JsonSerializer.Deserialize<string[]>(json) ?? throw new InvalidDataException("Unity argümanları bir dizi olmalı.")
                : Array.Empty<string>();
        }
        catch (JsonException error) { throw new InvalidDataException("Unity argümanları JSON metin dizisi olmalı.", error); }
        if (arguments.Length > 32) throw new InvalidDataException("Çok fazla Unity argümanı.");
        foreach (string argument in arguments)
            if (argument == null || argument.Length > 4096 || argument.Contains('\0') ||
                argument.Equals("--alek-entry", StringComparison.OrdinalIgnoreCase) || argument.Equals("--alek-root", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Geçersiz veya ayrılmış Unity argümanı.");
        return new AlekRuntimeDirective(player, Array.AsReadOnly(arguments));
    }
}
