using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace AlekrythaeCore
{
    /// <summary>
    /// A missing Evergreen Runtime is installed only before opening a new .alek window.
    /// The build and the published Core use the same Authenticode-checked installer script.
    /// </summary>
    internal static class WebView2Prerequisite
    {
        private const string RegistryPath =
            @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";

        internal static bool IsInstalled()
        {
            foreach (RegistryHive hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            {
                foreach (RegistryView view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
                {
                    try
                    {
                        using RegistryKey root = RegistryKey.OpenBaseKey(hive, view);
                        using RegistryKey? key = root.OpenSubKey(RegistryPath, false);
                        string? value = key?.GetValue("pv") as string;
                        if (Version.TryParse(value, out Version? version) &&
                            version.CompareTo(new Version(0, 0, 0, 0)) > 0)
                        {
                            return true;
                        }
                    }
                    catch (Exception ex) when (ex is System.Security.SecurityException ||
                                               ex is UnauthorizedAccessException ||
                                               ex is IOException)
                    {
                        // Unavailable registry view/key is not evidence of a valid Runtime.
                    }
                }
            }
            return false;
        }

        internal static bool EnsureInstalled(out string error)
        {
            error = string.Empty;
            if (IsInstalled()) return true;

            string script = Path.Combine(AppContext.BaseDirectory, "Ensure-WebView2.ps1");
            if (!File.Exists(script))
            {
                error = "Release paketinde Ensure-WebView2.ps1 eksik. Core EXE dosyasını " +
                        "tek başına değil, tam Release klasörüyle kullanın.";
                return false;
            }

            try
            {
                string powerShell = Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.Windows),
                    @"System32\WindowsPowerShell\v1.0\powershell.exe");
                var start = new ProcessStartInfo(powerShell)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                start.ArgumentList.Add("-NoProfile");
                start.ArgumentList.Add("-NonInteractive");
                start.ArgumentList.Add("-ExecutionPolicy");
                start.ArgumentList.Add("Bypass");
                start.ArgumentList.Add("-File");
                start.ArgumentList.Add(script);
                using Process process = Process.Start(start) ??
                    throw new InvalidOperationException("PowerShell başlatılamadı.");

                // Installer emits only short diagnostic lines; both streams are read
                // asynchronously so the child cannot block on a full redirected pipe.
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(10 * 60 * 1000))
                {
                    process.Kill(entireProcessTree: true);
                    error = "WebView2 kurulumu 10 dakika içinde tamamlanmadı.";
                    return false;
                }
                string output = stdout.GetAwaiter().GetResult();
                string diagnostic = stderr.GetAwaiter().GetResult();
                if (process.ExitCode != 0)
                {
                    error = "Microsoft yükleyicisi başarısız oldu (kod " + process.ExitCode + "). " +
                            (string.IsNullOrWhiteSpace(diagnostic) ? output : diagnostic);
                    return false;
                }
                if (!IsInstalled())
                {
                    error = "Yükleme tamamlandı ancak Windows WebView2 Runtime kaydını bulamadık.";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }
    }
}
