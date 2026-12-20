using System;
using System.IO;
using System.Text.Json;

namespace AlekrythaeCore.Bridge;

internal static class BridgeScript
{
    private static readonly Lazy<string> Client = new(() =>
    {
        using Stream stream = typeof(BridgeScript).Assembly.GetManifestResourceStream("AlekrythaeCore.Bridge.client.js")
            ?? throw new InvalidOperationException("Embedded bridge client missing");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static string Build(string? memoryJson)
    {
        // The default JSON encoder also escapes HTML delimiters and Unicode line separators.
        // Memory is always data, even when an old application saved a closing script tag.
        string literal = JsonSerializer.Serialize(memoryJson ?? "null");
        return "try { window.__alekStorage = JSON.parse(" + literal + "); } catch (_) { window.__alekStorage = null; }\n" + Client.Value;
    }
}
