// SPDX-License-Identifier: MIT
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Serilog;

namespace Tools.Widgets;

public static class SuiteSettings
{
    private const string RegistryPath = @"HKEY_CURRENT_USER\Software\VibeWare\Nostalgia\Settings";
    private static event Action? AppearanceChanged;
    public const int MinAnimationFps = 15, MaxAnimationFps = 120;
    public const int MinCaptureFps = 5, MaxCaptureFps = 60;
    public const int MinRecoveryDelay = 30, MaxRecoveryDelay = 300;
    public static event Action? RecoveryChanged;
    public static event Action? FrameLimitsChanged;

    public static ElementTheme Theme { get; private set; } = (ElementTheme)Read(nameof(Theme), 0, 2);
    public static bool Acrylic { get; private set; } = Read(nameof(Acrylic), 0, 1) != 0;
    public static int AnimationFps { get; private set; } = Read(nameof(AnimationFps), 60, MaxAnimationFps, MinAnimationFps);
    public static int CaptureFps { get; private set; } = Read(nameof(CaptureFps), 30, MaxCaptureFps, MinCaptureFps);
    public static int RecoveryDelay { get; private set; } = Read(nameof(RecoveryDelay), 60, MaxRecoveryDelay, MinRecoveryDelay);
    public static bool AutomaticRecovery { get; private set; } = Read(nameof(AutomaticRecovery), 1, 1) != 0;

    public static void SetTheme(ElementTheme theme)
    {
        if (theme == Theme) return;
        Write(nameof(Theme), (int)theme);
        Theme = theme;
        AppearanceChanged?.Invoke();
    }

    public static void SetAcrylic(bool enabled)
    {
        if (enabled == Acrylic) return;
        Write(nameof(Acrylic), enabled ? 1 : 0);
        Acrylic = enabled;
        AppearanceChanged?.Invoke();
    }

    public static void SetAutomaticRecovery(bool enabled)
    {
        if (enabled == AutomaticRecovery) return;
        Write(nameof(AutomaticRecovery), enabled ? 1 : 0);
        AutomaticRecovery = enabled;
        RecoveryChanged?.Invoke();
    }

    public static void SetRecoveryDelay(int seconds)
    {
        seconds = Math.Clamp(seconds, MinRecoveryDelay, MaxRecoveryDelay);
        if (seconds == RecoveryDelay) return;
        Write(nameof(RecoveryDelay), seconds);
        RecoveryDelay = seconds;
    }

    public static void SetAnimationFps(int fps)
    {
        fps = Math.Clamp(fps, MinAnimationFps, MaxAnimationFps);
        if (fps == AnimationFps) return;
        Write(nameof(AnimationFps), fps);
        AnimationFps = fps;
        FrameLimitsChanged?.Invoke();
    }

    public static void SetCaptureFps(int fps)
    {
        fps = Math.Clamp(fps, MinCaptureFps, MaxCaptureFps);
        if (fps == CaptureFps) return;
        Write(nameof(CaptureFps), fps);
        CaptureFps = fps;
        FrameLimitsChanged?.Invoke();
    }

    internal static void AttachAppearance(Window window, Grid root)
    {
        root.Style = (Style)Application.Current.Resources["WindowSurfaceStyle"];

        void Apply()
        {
            root.RequestedTheme = Theme;
            if (Acrylic == (window.SystemBackdrop is DesktopAcrylicBackdrop)) return;
            root.ClearValue(Panel.BackgroundProperty);
            try
            {
                window.SystemBackdrop = Acrylic ? new DesktopAcrylicBackdrop() : null;
                if (window.SystemBackdrop is not null)
                    root.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            }
            catch (COMException error)
            {
                Log.Debug(error, "Acrylic is unavailable for {Window}", window.Title);
                window.SystemBackdrop = null;
            }
        }

        Apply();
        AppearanceChanged += Apply;
        window.Closed += (_, _) => AppearanceChanged -= Apply;
    }

    private static int Read(string name, int fallback, int max, int min = 0)
    {
        try
        {
            return Registry.GetValue(RegistryPath, name, null) is int value && value >= min && value <= max
                ? value : fallback;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            Log.Warning(error, "Could not read Nostalgia setting {Setting}", name);
            return fallback;
        }
    }

    private static void Write(string name, int value) => Registry.SetValue(RegistryPath, name, value, RegistryValueKind.DWord);
}
