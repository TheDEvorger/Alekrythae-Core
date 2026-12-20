using System.Text.Json;
using CoreDesktopTests;

namespace CoreRuntimeIntegrationTests;

internal static class PlayerProbe
{
    internal static int Run(string[] args)
    {
        string entry = args[1], root = args[3];
        if (args.Length != 4 || args[2] != "--alek-root" ||
            Path.GetDirectoryName(entry) != root || !File.Exists(entry)) return 2;
        var payload = new
        {
            entry, root, pid = Environment.ProcessId, directory = Environment.CurrentDirectory,
            desktop = NativeDesktop.CurrentThreadName()
        };
        string json = JsonSerializer.Serialize(payload);
        File.WriteAllText(Path.Combine(root, $"started-{Environment.ProcessId}.json"), json);
        File.WriteAllText(Path.Combine(root, "probe-ready.json"), json);
        var deadline = DateTime.UtcNow.AddSeconds(110);
        while (!File.Exists(Path.Combine(root, "probe-stop.txt")) && DateTime.UtcNow < deadline)
            Thread.Sleep(100);
        if (DateTime.UtcNow >= deadline) return 124;
        string exit = Path.Combine(root, "probe-exit.txt");
        return File.Exists(exit) ? int.Parse(File.ReadAllText(exit)) : 0;
    }
}
