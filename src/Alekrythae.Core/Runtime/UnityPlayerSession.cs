using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace AlekrythaeCore.Runtime;

// Maintained by Core; JOA uses the same runtime routing sources.

public static class UnityPlayerSession
{
    public static void Run(UnityLaunchPlan plan)
    {
        string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(plan.EntryPath.ToUpperInvariant())));
        using var mutex = new Mutex(false, "Local\\Alek.Unity." + identity);
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\Alek.Unity.Activate." + identity);
        bool owns;
        try { owns = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { owns = true; }
        if (!owns) { activate.Set(); return; }
        try
        {
            using var process = Process.Start(plan.StartInfo()) ?? throw new InvalidOperationException("Unity başlatılamadı.");
            // Polling is bounded and sleeps in the kernel; no renderer or WPF dispatcher is created here.
            while (!process.WaitForExit(250))
            {
                if (!activate.WaitOne(0)) continue;
                process.Refresh();
                IntPtr window = process.MainWindowHandle;
                if (window == IntPtr.Zero) continue;
                ShowWindowAsync(window, 9); SetForegroundWindow(window);
            }
            if (process.ExitCode != 0) throw new InvalidOperationException("Unity hata koduyla kapandı: " + process.ExitCode);
        }
        finally { mutex.ReleaseMutex(); }
    }
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
}
