using System.Text.Json;
using CoreDesktopTests;

namespace CoreRuntimeIntegrationTests;

internal sealed class Fixture
{
    internal string Root { get; }
    internal string Entry => Path.Combine(Root, "JOA.alek");
    internal string Ready => Path.Combine(Root, "ready.json");
    internal string Stop => Path.Combine(Root, "stop.txt");
    internal string ProbeReady => Path.Combine(Root, "probe-ready.json");
    internal string ProbeStop => Path.Combine(Root, "probe-stop.txt");

    internal Fixture(RunSettings settings, string name)
    {
        Root = Path.Combine(settings.FixtureRoot, name);
        Directory.CreateDirectory(Root);
    }

    internal void WebView(bool explicitRuntime)
    {
        string header = explicitRuntime ? "// alek.runtime = webview2\n" : "";
        File.WriteAllText(Entry, header + File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "webview-probe.js")));
    }

    internal void Probe(RunSettings settings)
    {
        string directory = Path.Combine(Root, "Runtime", "Unity");
        Directory.CreateDirectory(directory);
        string filename = Path.GetFileName(settings.ProbeExecutable);
        string stem = Path.GetFileNameWithoutExtension(filename);
        foreach (string extension in new[] { ".exe", ".dll", ".deps.json", ".runtimeconfig.json" })
            File.Copy(Path.Combine(Path.GetDirectoryName(settings.ProbeExecutable)!, stem + extension),
                Path.Combine(directory, stem + extension));
        Directory.CreateDirectory(Path.Combine(directory, stem + "_Data"));
        File.WriteAllText(Path.Combine(directory, "UnityPlayer.dll"), "Test-only bundle sentinel; not a Unity engine.");
        File.WriteAllText(Entry, "// alek.runtime = unity\n// alek.unity.player = Runtime/Unity/" + filename +
            "\nthrow new Error('Unity routing must not run JavaScript');");
    }

    internal JsonElement WaitForJson(string path)
    {
        JsonElement result = default;
        Wait(() =>
        {
            if (!File.Exists(path)) return false;
            try { result = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(path)); return true; }
            catch (IOException) { return false; }
            catch (JsonException) { return false; }
        }, "Missing ready/result file: " + path);
        return result;
    }

    internal int WaitProbe()
    {
        var ready = WaitForJson(ProbeReady);
        Assert(ready.GetProperty("entry").GetString() == Entry && ready.GetProperty("root").GetString() == Root,
            "Wrong package identity.");
        Assert(ready.GetProperty("desktop").GetString() == NativeDesktop.CurrentThreadName(), "Probe escaped private desktop.");
        Assert(ready.GetProperty("directory").GetString() == Root, "Wrong working directory.");
        return ready.GetProperty("pid").GetInt32();
    }

    internal static void Wait(Func<bool> condition, string error, int seconds = 40)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            Thread.Sleep(100);
        }
        throw new TimeoutException(error);
    }

    internal static void Assert(bool value, string error)
    {
        if (!value) throw new InvalidOperationException(error);
    }
}
