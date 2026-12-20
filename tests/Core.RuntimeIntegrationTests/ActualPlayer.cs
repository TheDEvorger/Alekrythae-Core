using System.Diagnostics;
using System.Text.Json;

namespace CoreRuntimeIntegrationTests;

internal static class ActualPlayer
{
    internal static void Run(RunSettings settings)
    {
        var fixture = new Fixture(settings, "real-unity");
        bool workspace = settings.WorkspaceFixture.Length > 0;
        string source = settings.ContinuousWorld || workspace
            ? Path.Combine(settings.JoaRoot, "artifacts", "unity-atlas")
            : Path.Combine(settings.JoaRoot, "Runtime", "Unity");
        string target = Path.Combine(fixture.Root, "Runtime", "Unity");
        CopyBundle(source, target);
        if (workspace)
        {
            CopyBundle(Path.Combine(settings.WorkspaceFixture, "Data"), Path.Combine(fixture.Root, "Data"));
            CopyBundle(Path.Combine(settings.WorkspaceFixture, "Games"), Path.Combine(fixture.Root, "Games"));
        }
        var before = workspace ? SaveHashes(fixture.Root) : new Dictionary<string, string>();
        string output = Path.Combine(fixture.Root, "capture");
        var arguments = settings.ContinuousWorld || workspace
            ? new List<string> { "-force-d3d11", workspace ? "--joa-workspace-smoke" : "--joa-world-smoke",
                output, "-logFile", Path.Combine(fixture.Root, "player.log") }
            : new List<string> { "-batchmode", "-force-d3d11", "-screen-fullscreen", "0", "--joa-window-test",
                "--joa-smoke", output, "-logFile", Path.Combine(fixture.Root, "player.log") };
        string snapshotFixture = Path.Combine(settings.JoaRoot, "Verification", "snapshot.json");
        if (File.Exists(snapshotFixture)) arguments.AddRange(new[] { "--joa-save-smoke", snapshotFixture });
        File.WriteAllText(fixture.Entry, "// alek.runtime = unity\n" +
            "// alek.unity.player = Runtime/Unity/Alekrythae.Atlas.exe\n" +
            "// alek.unity.arguments = " + JsonSerializer.Serialize(arguments) +
            "\nthrow new Error('Unity routing must not execute JavaScript.');");
        using var core = CoreProcess.Start(settings, fixture.Entry, missingBrowser: true);
        var players = new HashSet<uint>();
        var browserIds = new HashSet<uint>();
        Fixture.Wait(() =>
        {
            foreach (var process in ProcessTree.Descendants(core.Id))
            {
                if (process.Name == "Alekrythae.Atlas.exe") players.Add(process.Id);
                if (process.Name.StartsWith("msedgewebview2", StringComparison.OrdinalIgnoreCase)) browserIds.Add(process.Id);
            }
            return core.HasExited;
        }, "Real Unity Player did not finish.", settings.ContinuousWorld || workspace ? 200 : 100);
        CoreProcess.Exit(core);
        JsonElement smoke = fixture.WaitForJson(Path.Combine(output, workspace ? "unity-workspace-smoke.json" :
            settings.ContinuousWorld ? "unity-world-smoke.json" : "unity-player-smoke.json"));
        Fixture.Assert(smoke.GetProperty("passed").GetBoolean() && players.Count == 1, "Real Player smoke failed.");
        if (File.Exists(snapshotFixture) && !settings.ContinuousWorld && !workspace)
        {
            var saveSmoke = fixture.WaitForJson(Path.Combine(output, "legacy-save-player.json"));
            Fixture.Assert(saveSmoke.GetProperty("passed").GetBoolean() &&
                !saveSmoke.GetProperty("sourceChanged").GetBoolean(), "Player save adapter failed.");
        }
        Fixture.Assert(browserIds.Count == 0 && !Directory.Exists(Path.Combine(settings.FixtureRoot, "no-browser-here")),
            "Unity started a browser.");
        if (workspace) Fixture.Assert(before.OrderBy(pair => pair.Key).SequenceEqual(SaveHashes(fixture.Root).OrderBy(pair => pair.Key)),
            "Player changed a copied source registry, game database or sidecar.");
        string log = File.ReadAllText(Path.Combine(fixture.Root, "player.log"));
        Fixture.Assert(log.Contains("JOA runtime=unity; entry=" + fixture.Entry + "; root=" + fixture.Root),
            "Real Unity package identity mismatch.");
        File.WriteAllText(Path.Combine(settings.FixtureRoot, "real-unity.json"), JsonSerializer.Serialize(new
        {
            passed = true, coreExit = core.ExitCode, packageIdentityVerified = true, workspaceSourceUnchanged = workspace,
            unityProcesses = players, webviewProcesses = browserIds, unavailableFixedBrowserPath = true, smoke
        }));
    }

    private static void CopyBundle(string source, string target)
    {
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Test source contains a filesystem link.");
        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        foreach (string folder in Directory.GetDirectories(source))
            CopyBundle(folder, Path.Combine(target, Path.GetFileName(folder)));
    }
    private static Dictionary<string, string> SaveHashes(string root)
    {
        return new[] { "Data", "Games" }.SelectMany(name => Directory.GetFiles(Path.Combine(root, name), "*", SearchOption.AllDirectories))
            .ToDictionary(file => Path.GetRelativePath(root, file),
                file => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file))));
    }
}
