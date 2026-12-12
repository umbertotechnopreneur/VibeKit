// SPDX-License-Identifier: MIT
using System.ComponentModel;
using System.Diagnostics;
using VibeWare.MemoryProtection;

namespace VibeWare.Nostalgia;

internal static class MemoryLimitNotice
{
    // Combined memory budget of the two capture studios.
    internal const long LimitBytes = 2_000_000_000;
    private const string Argument = "--memory-limit-notice";
    private const string AppName = "Nostalgia";

    internal static void Start()
    {
        try
        {
            using var notice = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList = { Argument, Environment.ProcessId.ToString() }
            });
            if (notice is not null) return;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException)
        {
            Serilog.Log.Warning(error, "Could not start the memory limit notice");
        }

        // Best effort if Windows cannot start a process. Never block the shutdown timer.
        new Thread(Show) { IsBackground = true }.Start();
    }

    internal static bool TryShow(string[] args)
    {
        if (args is not [Argument, var id] || !int.TryParse(id, out int pid) || pid <= 0) return false;
        try
        {
            // Allow the watchdog's five-second grace period and release the single-instance lock.
            using var launcher = Process.GetProcessById(pid);
            launcher.WaitForExit(6000);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            // The launcher may have already exited.
        }
        Show();
        return true;
    }

    private static void Show() =>
        WindowsShutdownNotice.Show(AppName, WindowsShutdownNotice.MemoryLimit(AppName, LimitBytes));
}
