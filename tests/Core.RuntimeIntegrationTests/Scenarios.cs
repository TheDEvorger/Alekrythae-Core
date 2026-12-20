using System.Diagnostics;
using System.Text.Json;

namespace CoreRuntimeIntegrationTests;

internal static class Scenarios
{
    internal static void Run(RunSettings settings)
    {
        var results = new List<string>();
        WebViewThenUnity(settings);
        results.Add("default WebView2 -> host pipe -> Unity; repeated Unity open; WebView2 closes independently");
        UnityThenWebView(settings);
        results.Add("Unity -> explicit WebView2; Unity closes independently");
        SeparateRoots(settings);
        results.Add("same entry filename in separate roots uses separate sessions");
        CrashAndRestart(settings);
        results.Add("nonzero Player exit reports failure; same package can restart");
        MissingBrowser(settings);
        results.Add("Unity route runs with unavailable fixed WebView2 runtime path");
        InvalidPackages(settings);
        results.Add("missing Player and invalid runtime fail without executing WebView2 JavaScript");
        File.WriteAllText(Path.Combine(settings.FixtureRoot, "scenarios.json"),
            JsonSerializer.Serialize(new { passed = true, checks = results }));
    }

    private static void WebViewThenUnity(RunSettings settings)
    {
        var web = new Fixture(settings, "web-first"); web.WebView(false);
        var unity = new Fixture(settings, "unity-from-host"); unity.Probe(settings);
        using var host = CoreProcess.Start(settings, web.Entry);
        try { Fixture.Assert(web.WaitForJson(web.Ready).GetProperty("ok").GetBoolean(), "Default WebView2 fixture failed."); }
        catch { WindowDiagnostics.Save(Path.Combine(web.Root, "window-diagnostics.json"), host); throw; }
        CoreProcess.OpenThroughHost(unity.Entry);
        int player = unity.WaitProbe();
        using var coordinator = CoreProcess.Coordinator(settings, host.Id);
        using (var repeat = CoreProcess.Start(settings, unity.Entry)) CoreProcess.Exit(repeat);
        Fixture.Assert(Directory.GetFiles(unity.Root, "started-*.json").Length == 1, "Duplicate Player.");
        File.WriteAllText(web.Stop, "stop");
        CoreProcess.Exit(host);
        Fixture.Assert(File.ReadAllText(Path.Combine(web.Root, "tail.txt")) == "drained before exit", "Final write lost.");
        Fixture.Assert(CoreProcess.Alive(player) && !coordinator.HasExited, "WebView close stopped Unity.");
        File.WriteAllText(unity.ProbeStop, "stop");
        CoreProcess.Exit(coordinator);
        Fixture.Wait(() => !CoreProcess.Alive(player), "Player did not stop.");
    }

    private static void UnityThenWebView(RunSettings settings)
    {
        var unity = new Fixture(settings, "unity-first"); unity.Probe(settings);
        var web = new Fixture(settings, "web-explicit"); web.WebView(true);
        using var coordinator = CoreProcess.Start(settings, unity.Entry);
        unity.WaitProbe();
        using var host = CoreProcess.Start(settings, web.Entry);
        Fixture.Assert(web.WaitForJson(web.Ready).GetProperty("ok").GetBoolean(), "Explicit WebView2 fixture failed.");
        File.WriteAllText(unity.ProbeStop, "stop");
        CoreProcess.Exit(coordinator);
        Fixture.Assert(!host.HasExited, "Unity close stopped WebView2.");
        File.WriteAllText(web.Stop, "stop");
        CoreProcess.Exit(host);
    }

    private static void SeparateRoots(RunSettings settings)
    {
        var first = new Fixture(settings, "root-one"); first.Probe(settings);
        var second = new Fixture(settings, "root-two"); second.Probe(settings);
        using var one = CoreProcess.Start(settings, first.Entry);
        using var two = CoreProcess.Start(settings, second.Entry);
        int firstId = first.WaitProbe(), secondId = second.WaitProbe();
        Fixture.Assert(firstId != secondId, "Distinct packages shared a Player.");
        File.WriteAllText(first.ProbeStop, "stop");
        CoreProcess.Exit(one);
        Fixture.Assert(CoreProcess.Alive(secondId), "Closing one package closed another.");
        File.WriteAllText(second.ProbeStop, "stop");
        CoreProcess.Exit(two);
    }

    private static void CrashAndRestart(RunSettings settings)
    {
        var unity = new Fixture(settings, "crash-restart"); unity.Probe(settings);
        File.WriteAllText(Path.Combine(unity.Root, "probe-exit.txt"), "17");
        using (var coordinator = CoreProcess.Start(settings, unity.Entry))
        {
            unity.WaitProbe();
            File.WriteAllText(unity.ProbeStop, "stop");
            try { CoreProcess.DismissExpectedError(coordinator); CoreProcess.Exit(coordinator, 1); }
            catch { WindowDiagnostics.Save(Path.Combine(unity.Root, "window-diagnostics.json"), coordinator); throw; }
        }
        File.Delete(unity.ProbeStop);
        File.Delete(unity.ProbeReady);
        File.WriteAllText(Path.Combine(unity.Root, "probe-exit.txt"), "0");
        using var restarted = CoreProcess.Start(settings, unity.Entry);
        unity.WaitProbe();
        Fixture.Assert(Directory.GetFiles(unity.Root, "started-*.json").Length == 2, "Package could not restart.");
        File.WriteAllText(unity.ProbeStop, "stop");
        CoreProcess.Exit(restarted);
    }

    private static void MissingBrowser(RunSettings settings)
    {
        var unity = new Fixture(settings, "no-browser"); unity.Probe(settings);
        using var coordinator = CoreProcess.Start(settings, unity.Entry, missingBrowser: true);
        unity.WaitProbe();
        Fixture.Assert(!Directory.Exists(Path.Combine(settings.FixtureRoot, "no-browser-here")),
            "Unexpected WebView2 runtime installation.");
        File.WriteAllText(unity.ProbeStop, "stop");
        CoreProcess.Exit(coordinator);
    }

    private static void InvalidPackages(RunSettings settings)
    {
        string[] headers = {
            "// alek.runtime = unity\n// alek.unity.player = Runtime/Unity/Missing.exe",
            "// alek.runtime = unknown"
        };
        for (int index = 0; index < headers.Length; index++)
        {
            var fixture = new Fixture(settings, "invalid-" + index);
            File.WriteAllText(fixture.Entry, headers[index] +
                "\nwindow.__alekWriteText('unexpected.txt', 'wrong fallback');");
            using var core = CoreProcess.Start(settings, fixture.Entry);
            CoreProcess.DismissExpectedError(core);
            CoreProcess.Exit(core, 1);
            Fixture.Assert(!File.Exists(Path.Combine(fixture.Root, "unexpected.txt")), "Invalid package ran JavaScript.");
        }
    }
}
