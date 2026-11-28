using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    private sealed record MonitorInfo(string Id, RectInt32 WorkArea, bool IsPrimary);
    private sealed record Placement(string Monitor, int X, int Y, int Width, int Height, bool Maximized);
    private Placement? normalPlacement;
    private DisplayAreaWatcher? displayWatcher;
    private static string PlacementPath => Path.Combine(LocalSettings.DirectoryPath, "window-placement.json");

    internal static RectInt32 FitWindow(RectInt32 area, int x, int y, int width, int height)
    {
        width = Math.Clamp(width, 1, area.Width);
        height = Math.Clamp(height, 1, area.Height);
        return new(area.X + Math.Clamp(x, 0, area.Width - width),
            area.Y + Math.Clamp(y, 0, area.Height - height), width, height);
    }

    private void InitializeWindowPlacement()
    {
        try
        {
            if (File.Exists(PlacementPath))
                normalPlacement = JsonSerializer.Deserialize<Placement>(File.ReadAllText(PlacementPath));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { Diagnostics.Record("placement.load", e); }
        RestorePlacement();
        if (UiSmoke.Enabled)
        {
            var primary = GetMonitors().Single(m => m.IsPrimary);
            var expected = FitWindow(primary.WorkArea, int.MaxValue, int.MaxValue, 1120, 940);
            if (AppWindow.Position.X != expected.X || AppWindow.Position.Y != expected.Y ||
                AppWindow.Size.Width != expected.Width || AppWindow.Size.Height != expected.Height)
                throw new InvalidOperationException("A disconnected display must restore inside the primary work area.");
        }
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(300);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => CapturePlacement();
        AppWindow.Changed += (_, change) =>
        {
            if (change.DidPositionChange || change.DidSizeChange || change.DidPresenterChange) timer.Start();
        };
        displayWatcher = DisplayArea.CreateWatcher();
        displayWatcher.Removed += (_, _) => DispatcherQueue.TryEnqueue(() => { if (!closed) RestorePlacement(); });
        displayWatcher.Updated += (_, _) => DispatcherQueue.TryEnqueue(() => { if (!closed) RestorePlacement(); });
        displayWatcher.Start();
        Closed += (_, _) =>
        {
            timer.Stop();
            displayWatcher.Stop();
            CapturePlacement();
            if (normalPlacement is null) return;
            try { LocalSettings.WriteAtomic(PlacementPath, JsonSerializer.SerializeToUtf8Bytes(normalPlacement)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diagnostics.Record("placement.save", e); }
        };
    }

    private void RestorePlacement()
    {
        try
        {
            var monitors = GetMonitors();
            var saved = normalPlacement;
            var monitor = monitors.FirstOrDefault(m => string.Equals(m.Id, saved?.Monitor, StringComparison.OrdinalIgnoreCase))
                ?? monitors.FirstOrDefault(m => m.IsPrimary);
            if (monitor is null) return;
            var area = monitor.WorkArea;
            int width = saved?.Width > 0 ? saved.Width : 1120;
            int height = saved?.Height > 0 ? saved.Height : 940;
            var bounds = FitWindow(area, saved?.X ?? (area.Width - width) / 2,
                saved?.Y ?? (area.Height - height) / 2, width, height);
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                if (presenter.State == OverlappedPresenterState.Minimized) return;
                bool maximize = saved?.Maximized == true || presenter.State == OverlappedPresenterState.Maximized;
                if (presenter.State == OverlappedPresenterState.Maximized) presenter.Restore();
                AppWindow.MoveAndResize(bounds);
                CapturePlacement();
                if (maximize) presenter.Maximize();
            }
        }
        catch (Win32Exception e) { Diagnostics.Record("placement.restore", e); }
    }

    private void CapturePlacement()
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter || presenter.State == OverlappedPresenterState.Minimized) return;
        try
        {
            var handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var monitor = ReadMonitor(MonitorFromWindow(handle, 2));
            if (presenter.State == OverlappedPresenterState.Maximized)
            {
                if (normalPlacement is not null)
                    normalPlacement = normalPlacement with { Monitor = monitor.Id, Maximized = true };
                return;
            }
            var point = AppWindow.Position;
            var size = AppWindow.Size;
            if (size.Width > 0 && size.Height > 0)
                normalPlacement = new(monitor.Id, point.X - monitor.WorkArea.X, point.Y - monitor.WorkArea.Y,
                    size.Width, size.Height, false);
        }
        catch (Win32Exception e) { Diagnostics.Record("placement.capture", e); }
    }

    private static List<MonitorInfo> GetMonitors()
    {
        var handles = new List<IntPtr>();
        MonitorEnumProc callback = (IntPtr handle, IntPtr dc, ref NativeRect bounds, IntPtr data) =>
        {
            handles.Add(handle);
            return true;
        };
        if (!EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        return handles.Select(ReadMonitor).ToList();
    }

    /// <summary>
    /// Reads stable monitor identity and physical work-area bounds from Windows.
    /// </summary>
    private static MonitorInfo ReadMonitor(IntPtr handle)
    {
        var info = new NativeMonitorInfo { Size = Marshal.SizeOf<NativeMonitorInfo>() };
        if (!GetMonitorInfo(handle, ref info))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        // The interface ID identifies the monitor even if Windows renumbers DISPLAY1/2.
        var id = EnumDisplayDevices(info.DeviceName, 0, ref device, 1) ? device.DeviceId : string.Empty;
        var area = info.WorkArea;
        return new MonitorInfo(string.IsNullOrEmpty(id) ? info.DeviceName : id,
            new RectInt32(area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top),
            (info.Flags & 1) != 0);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    /// <summary>
    /// Carries monitor bounds, work area and display device name from Windows.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeMonitorInfo
    {
        public int Size;
        public NativeRect Monitor, WorkArea;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
    }

    /// <summary>
    /// Carries display interface identifiers supplied by Windows display enumeration.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string RegistryKey;
    }

    /// <summary>
    /// Receives one monitor from native display enumeration while the callback remains rooted.
    /// </summary>
    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, ref NativeRect bounds, IntPtr data);

    /// <summary>
    /// Enumerates attached monitors through the supplied callback.
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    /// <summary>
    /// Reads the selected monitor’s device name and work area.
    /// </summary>
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref NativeMonitorInfo info);

    /// <summary>
    /// Reads the stable display interface identifier used to match saved monitors.
    /// </summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice info, uint flags);

    /// <summary>
    /// Finds the display containing or nearest to the main window.
    /// </summary>
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
}
