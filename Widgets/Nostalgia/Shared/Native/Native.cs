// SPDX-License-Identifier: MIT
using System.Runtime.InteropServices;

namespace VibeWare.EffectsStudio;

internal static partial class Native
{
#if CRTDEGAUSS_ENGINE
    internal const string Engine = "CrtDegaussEngine.dll";
#else
    internal const string Engine = "RetroSoundEngine.dll";
#endif
    internal delegate void Notification(nint message);
    [StructLayout(LayoutKind.Sequential)]
    internal struct State { internal int Active, AllEnabled, Mixed; }

    [DllImport(Engine)] internal static extern int WidgetStart(nint window, int startup, int panelOnly, Notification notify);
    [DllImport(Engine)] internal static extern void WidgetStop();
    [DllImport(Engine)] internal static extern void WidgetRead(out State state);
    [DllImport(Engine)] internal static extern void WidgetEnable(int enabled);
    [DllImport(Engine)] internal static extern void WidgetSuspend(int suspended);
    [DllImport(Engine)] private static extern nint WidgetStatus();
    internal static string Status => Marshal.PtrToStringUni(WidgetStatus()) ?? "";
}
