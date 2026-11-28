// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Tools.Widgets;

public static class BetaExpiry
{
    private const string Releases = "https://github.com/umbertotechnopreneur/VibeKit/releases?q=nostalgia";

    public static void Run(string product, Action<ApplicationInitializationCallback> start,
        ApplicationInitializationCallback initialize, Action? stopEffect = null)
    {
        var value = Assembly.GetEntryAssembly()?.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "NostalgiaBetaBuildUtc")?.Value;
        var valid = DateTimeOffset.TryParseExact(value, "O", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var built);
        var deadline = valid ? built.AddDays(14) : DateTimeOffset.MinValue;
        if (DateTimeOffset.UtcNow >= deadline)
        {
            ShowUpdate(product);
            return;
        }

        bool expired = false;
        DispatcherQueueTimer? timer = null;
        try
        {
            start(args =>
            {
                timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
                timer.Interval = TimeSpan.FromSeconds(15);
                timer.Tick += (_, _) =>
                {
                    if (DateTimeOffset.UtcNow < deadline) return;
                    expired = true;
                    timer.Stop();
                    try { stopEffect?.Invoke(); }
                    finally { Application.Current.Exit(); }
                };
                timer.Start();
                initialize(args);
            });
        }
        finally { timer?.Stop(); }
        if (expired) ShowUpdate(product);
    }

    private static void ShowUpdate(string product)
    {
        if (MessageBoxW(0, $"This beta build of {product} has expired. Download an update to continue.\n\n{Releases}\n\nOpen the download page?",
            product, 0x34) != 6) return;
        try { Process.Start(new ProcessStartInfo(Releases) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);
}
