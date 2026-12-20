using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CoreDesktopTests;

namespace CoreRuntimeIntegrationTests;

internal static class WindowDiagnostics
{
    internal static nint ErrorButton(int processId)
    {
        nint button = 0;
        EnumWindows((window, _) =>
        {
            uint thread = WindowNative.GetWindowThreadProcessId(window, out uint owner);
            if (owner != processId || !Text(window).Contains("Core")) return true;
            Fixture.Assert(WindowNative.DesktopName(thread) == NativeDesktop.CurrentThreadName(),
                "Error dialog escaped this private desktop.");
            EnumChildWindows(window, (child, _) =>
            {
                var name = new StringBuilder(128);
                GetClassNameW(child, name, name.Capacity);
                if (name.ToString() == "Button" && IsWindowEnabled(child)) button = child;
                return true;
            }, 0);
            return true;
        }, 0);
        return button;
    }

    internal static void Save(string path, Process process)
    {
        var windows = new List<object>();
        EnumWindows((window, _) =>
        {
            uint thread = WindowNative.GetWindowThreadProcessId(window, out uint owner);
            if (owner != process.Id) return true;
            var children = new List<string>();
            EnumChildWindows(window, (child, _) => { children.Add(Text(child)); return true; }, 0);
            windows.Add(new { title = Text(window), desktop = WindowNative.DesktopName(thread), children });
            return true;
        }, 0);
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            pid = process.Id, exited = process.HasExited, windows, descendants = ProcessTree.Descendants(process.Id)
        }));
    }

    private static string Text(nint window)
    {
        var buffer = new StringBuilder(4096);
        SendMessageTimeoutW(window, 0xD, buffer.Capacity, buffer, 2, 1000, out _);
        return buffer.ToString();
    }

    private delegate bool WindowCallback(nint window, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, WindowCallback callback, nint parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint window, StringBuilder name, int count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeoutW(nint window, uint message, int wParam,
        StringBuilder text, uint flags, uint timeout, out nint result);
}
