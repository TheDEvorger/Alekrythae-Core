using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using CoreDesktopTests;

namespace CoreRuntimeIntegrationTests;

internal static class CoreProcess
{
    internal static Process Start(RunSettings settings, string entry, bool missingBrowser = false)
    {
        var start = new ProcessStartInfo(settings.CoreExecutable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = settings.FixtureRoot
        };
        start.ArgumentList.Add(entry);
        if (missingBrowser)
            start.Environment["WEBVIEW2_BROWSER_EXECUTABLE_FOLDER"] = Path.Combine(settings.FixtureRoot, "no-browser-here");
        return Process.Start(start) ?? throw new InvalidOperationException("Core did not start.");
    }

    internal static void Exit(Process process, int expectedCode = 0)
    {
        Fixture.Wait(() => process.HasExited, "Core did not exit: " + process.Id);
        process.WaitForExit();
        Fixture.Assert(process.ExitCode == expectedCode, $"Core exit {process.ExitCode}, expected {expectedCode}.");
    }

    internal static void OpenThroughHost(string entry)
    {
        using var pipe = new NamedPipeClientStream(".", "AlekrythaePipeLine.StorageRevision15", PipeDirection.Out);
        pipe.Connect(5000);
        using var writer = new StreamWriter(pipe) { AutoFlush = true };
        writer.WriteLine(entry);
    }

    internal static Process Coordinator(RunSettings settings, int hostId)
    {
        Process? result = null;
        Fixture.Wait(() =>
        {
            var candidates = Process.GetProcessesByName("Alekrythae Core")
                .Where(p => p.Id != hostId && !p.HasExited && p.MainModule?.FileName == settings.CoreExecutable).ToArray();
            result = candidates.SingleOrDefault();
            return result != null;
        }, "Missing independent Unity coordinator.");
        _ = result!.Handle; // Retain a handle so its exit code remains available after shutdown.
        return result!;
    }

    internal static void DismissExpectedError(Process process)
    {
        nint button = 0;
        Fixture.Wait(() =>
        {
            button = WindowDiagnostics.ErrorButton(process.Id);
            return button != 0;
        }, "Expected Core error dialog did not appear.");
        Fixture.Assert(PostMessageW(button, 0xF5, 0, 0), "Could not click this test dialog's OK button.");
    }

    internal static bool Alive(int id)
    {
        try { using var process = Process.GetProcessById(id); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
}
