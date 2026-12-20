using System.Diagnostics;
using System.Text.Json;
using CoreDesktopTests;

namespace CoreRuntimeIntegrationTests;

internal sealed record RunSettings(string CoreExecutable, string JoaRoot, string FixtureRoot, string ProbeExecutable,
    bool ContinuousWorld = false, string WorkspaceFixture = "");

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.FirstOrDefault() == "--alek-entry") return PlayerProbe.Run(args);
        string? fixture = null;
        try
        {
            if (args.Length == 3 && args[0] == "--child")
            {
                fixture = args[2];
                if (NativeDesktop.CurrentThreadName() != args[1] || !args[1].StartsWith(NativeDesktop.Prefix))
                    throw new InvalidOperationException("Refusing to run on the input desktop.");
                var settings = JsonSerializer.Deserialize<RunSettings>(File.ReadAllText(fixture))!;
                if (!settings.ContinuousWorld && settings.WorkspaceFixture.Length == 0) Scenarios.Run(settings);
                ActualPlayer.Run(settings);
                return 0;
            }
            bool workspace = args.FirstOrDefault() == "--run-workspace";
            if ((!workspace && (args.Length != 3 || args[0] is not ("--run" or "--run-world"))) || workspace && args.Length != 4)
                throw new ArgumentException("Use --run/--run-world <Core.exe> <JOA> or --run-workspace <Core.exe> <JOA> <synthetic package>.");
            string workspaceFixture = workspace ? Path.GetFullPath(args[3]) : "";
            if (workspace)
            {
                string marker = Path.Combine(workspaceFixture, "test-fixture.json");
                if (!File.Exists(marker) || !JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(marker)).GetProperty("synthetic").GetBoolean())
                    throw new InvalidOperationException("An explicit synthetic Core-written workspace is required.");
            }
            if (Process.GetProcessesByName("Alekrythae Core").Length != 0)
                throw new InvalidOperationException("An existing Core session is running; no tests were started.");
            string core = Path.GetFullPath(args[1]), joa = Path.GetFullPath(args[2]);
            if (!File.Exists(core) || !File.Exists(Path.Combine(joa, "Alekrythae.alek")))
                throw new FileNotFoundException("Core or JOA entry missing.");
            string executable = Environment.ProcessPath!;
            if (!executable.EndsWith("Core.RuntimeIntegrationTests.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Run the built test EXE, not dotnet with a DLL argument.");
            string root = Path.Combine(FindCore(), "test-output", "runtime-" + Guid.NewGuid().ToString("N")[..8] + " ışık '");
            Directory.CreateDirectory(root);
            string hostDirectory = Path.Combine(root, "Host");
            CopyPublishedHost(Path.GetDirectoryName(core)!, hostDirectory);
            core = Path.Combine(hostDirectory, Path.GetFileName(core));
            fixture = Path.Combine(root, "run-settings.json");
            File.WriteAllText(fixture, JsonSerializer.Serialize(new RunSettings(core, joa, root, executable, args[0] == "--run-world", workspaceFixture)));
            string before = NativeDesktop.InputName();
            using var desktop = new NativeDesktop();
            int code = IsolatedProcess.Run(desktop.Name, fixture, 240);
            bool unchanged = NativeDesktop.InputName() == before;
            File.WriteAllText(Path.Combine(root, "isolation.json"), JsonSerializer.Serialize(new
            {
                passed = code == 0 && unchanged, desktop = desktop.Name, inputUnchanged = unchanged,
                productionBootstrap = true, desktopSwitch = false, exitCode = code
            }));
            Console.WriteLine($"Runtime integration: exit={code}; input unchanged={unchanged}; evidence={root}");
            return code == 0 && unchanged ? 0 : 1;
        }
        catch (Exception error)
        {
            if (fixture != null)
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(fixture)!, "error.json"),
                    JsonSerializer.Serialize(new { error = error.ToString() }));
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static string FindCore()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
            if (File.Exists(Path.Combine(folder.FullName, "Alekrythae.sln"))) return folder.FullName;
        throw new DirectoryNotFoundException("Build and run inside the Core source tree.");
    }

    private static void CopyPublishedHost(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source))
        {
            string name = Path.GetFileName(file);
            if (Path.GetExtension(file) is ".exe" or ".dll" or ".png" or ".ico" ||
                name is "Alekrythae Core.deps.json" or "Alekrythae Core.runtimeconfig.json" or "Ensure-WebView2.ps1")
                File.Copy(file, Path.Combine(target, name));
        }
        foreach (string folder in Directory.GetDirectories(source))
        {
            string name = Path.GetFileName(folder);
            if (name is "Resources" or "runtimes" or "tr" or "x64" or "x86" or "arm64")
                CopyPublishedHost(folder, Path.Combine(target, name));
        }
    }
}
