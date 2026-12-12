// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Runtime.InteropServices;

namespace VibeWare.MemoryProtection;

// Run in the watchdog or a separate notification process so closing the app
// releases its memory immediately and leaves the message on the desktop.
internal static class WindowsShutdownNotice
{
    private const uint Warning = 0x30, SetForeground = 0x10000, Topmost = 0x40000;
    internal static bool Italian => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "it";

    internal static string MemoryLimit(string app, long limitBytes)
    {
        decimal gigabytes = limitBytes / 1_000_000_000m;
        return Italian
            ? $"{app} ha superato il limite di memoria di {gigabytes} GB. La protezione ha chiuso l’app."
            : $"{app} exceeded its {gigabytes} GB memory limit. Memory protection closed the app.";
    }

    internal static string Message(string app, string reason) => Italian
        ? $"{reason}\n\nRiavvia {app} per continuare.\nCi scusiamo per l’inconveniente."
        : $"{reason}\n\nPlease restart {app} to continue.\nWe apologize for the inconvenience.";

    internal static void Show(string app, string reason) =>
        MessageBoxW(0, Message(app, reason), app, Warning | SetForeground | Topmost);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);
}
