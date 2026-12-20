using System;
using System.Diagnostics;
using System.Windows;

namespace AlekrythaeCore.Runtime;

// Maintained by Core; JOA uses the same runtime routing sources.

public static class UnityRuntimeEntry
{
    // Called before the WebView2 host, global pipe and tray are initialized.
    public static bool TryRun(string[] arguments)
    {
        if (arguments.Length == 0) return false;
        try
        {
            var directive = AlekRuntimeDirective.Read(arguments[0]);
            if (directive == null) return false;
            UnityPlayerSession.Run(UnityLaunchPlan.Create(arguments[0], directive));
        }
        catch (Exception error) { Environment.ExitCode = 1; ShowError(error); }
        return true;
    }
    // Opening a Unity package from an existing Core tray must not block other app windows.
    public static bool TryOpenInBackground(string entryPath)
    {
        var directive = AlekRuntimeDirective.Read(entryPath);
        if (directive == null) return false;
        _ = UnityLaunchPlan.Create(entryPath, directive);
        // A dedicated native coordinator outlives the tray host if its last WebView window closes.
        var info = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("Core yolu bulunamadı."))
            { UseShellExecute = false };
        info.ArgumentList.Add(entryPath);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Unity Core oturumu başlatılamadı.");
        return true;
    }
    private static void ShowError(Exception error) => MessageBox.Show("Unity uygulaması açılamadı:\n\n" + error.Message,
        "Ałek’ryŧhæ Core · Unity", MessageBoxButton.OK, MessageBoxImage.Error);
}
