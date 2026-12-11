using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace VibeKit.StudioControls.Windows;

public sealed partial class MainWindow
{
    internal sealed record MonitorInfo(string Id, RectInt32 WorkArea, bool IsPrimary, int Dpi);
    internal sealed record Placement(string Monitor, int X, int Y, int Width, int Height, bool Maximized, int Dpi = 0);

    internal static RectInt32 FitWindow(RectInt32 area, int x, int y, int width, int height)
    {
        width = Math.Clamp(width, 1, area.Width);
        height = Math.Clamp(height, 1, area.Height);
        return new(area.X + Math.Clamp(x, 0, area.Width - width),
            area.Y + Math.Clamp(y, 0, area.Height - height), width, height);
    }

    private void InitializeWindowPlacement()
    {
        TrackPlacement(this, "window-placement.json");
        if (UiSmoke.Enabled)
        {
            var primary = GetMonitors().Single(m => m.IsPrimary);
            var expected = FitWindow(primary.WorkArea, int.MaxValue, int.MaxValue, 1120, 940);
            if (!BoundsOf(this).Equals(expected))
                throw new InvalidOperationException("A disconnected display must restore inside the primary work area.");
        }
    }

    private static RectInt32 BoundsOf(Window window)
    {
        var position = window.AppWindow.Position;
        var size = window.AppWindow.Size;
        return new(position.X, position.Y, size.Width, size.Height);
    }

    private static MonitorInfo MonitorOf(Window window) =>
        ReadMonitor(MonitorFromWindow(WinRT.Interop.WindowNative.GetWindowHandle(window), 2));

    // Positions are relative to the saved monitor's work area. Older main-window records
    // have no DPI and retain their original physical pixel dimensions.
    internal static (MonitorInfo Monitor, RectInt32 Bounds) ResolvePlacement(IReadOnlyList<MonitorInfo> monitors,
        Placement? saved, string? ownerMonitor, RectInt32? ownerBounds, SizeInt32 initialSize)
    {
        string? preferredId = saved?.Monitor ?? ownerMonitor;
        var preferred = monitors.FirstOrDefault(m => string.Equals(m.Id, preferredId, StringComparison.OrdinalIgnoreCase));
        var monitor = preferred ?? monitors.First(m => m.IsPrimary);
        var area = monitor.WorkArea;
        double scale = saved?.Dpi > 0 ? (double)monitor.Dpi / saved.Dpi : 1;
        int Scaled(int value) => (int)Math.Clamp(Math.Round(value * scale), int.MinValue, int.MaxValue);
        int width = saved?.Width > 0 ? Scaled(saved.Width) : initialSize.Width;
        int height = saved?.Height > 0 ? Scaled(saved.Height) : initialSize.Height;
        var center = saved is null && ownerBounds.HasValue ? ownerBounds.Value : area;
        bool keepOffset = saved is not null && (preferred is not null || ownerBounds is null);
        int x = keepOffset ? Scaled(saved!.X) : center.X - area.X + (center.Width - width) / 2;
        int y = keepOffset ? Scaled(saved!.Y) : center.Y - area.Y + (center.Height - height) / 2;
        return (monitor, FitWindow(area, x, y, width, height));
    }

    private static void TrackPlacement(Window window, string fileName, Window? owner = null)
    {
        var app = window.AppWindow;
        var queue = window.DispatcherQueue;
        string path = Path.Combine(LocalSettings.DirectoryPath, fileName);
        var initialSize = owner is null ? new SizeInt32(1120, 940) : app.Size;
        Placement? saved = null;
        try
        {
            if (File.Exists(path)) saved = JsonSerializer.Deserialize<Placement>(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { Diagnostics.Record("placement.load", e); }

        Placement? written = saved;
        MonitorInfo? lastMonitor = null;
        bool finished = false;
        bool restoreAfterMinimize = false;
        void Capture()
        {
            if (app.Presenter is not OverlappedPresenter presenter || presenter.State == OverlappedPresenterState.Minimized) return;
            try
            {
                var monitor = MonitorOf(window);
                lastMonitor = monitor;
                if (presenter.State == OverlappedPresenterState.Maximized)
                {
                    if (saved is not null) saved = saved with { Monitor = monitor.Id, Maximized = true };
                    return;
                }
                var rect = BoundsOf(window);
                if (rect.Width > 0 && rect.Height > 0)
                    saved = new(monitor.Id, rect.X - monitor.WorkArea.X, rect.Y - monitor.WorkArea.Y,
                        rect.Width, rect.Height, false, monitor.Dpi);
            }
            catch (Win32Exception e) { Diagnostics.Record("placement.capture", e); }
        }

        void Restore(bool displayChanged)
        {
            try
            {
                var monitors = GetMonitors();
                if (monitors.Count == 0 || app.Presenter is not OverlappedPresenter presenter) return;
                restoreAfterMinimize = presenter.State == OverlappedPresenterState.Minimized;
                if (restoreAfterMinimize) return;
                var (monitor, bounds) = ResolvePlacement(monitors, saved,
                    owner is not null && saved is null ? MonitorOf(owner).Id : null,
                    owner is null ? null : BoundsOf(owner), initialSize);
                // DisplayArea.Updated can refer to any monitor, including while dragging the timer.
                if (displayChanged && monitor == lastMonitor) return;
                bool maximize = saved?.Maximized == true || presenter.State == OverlappedPresenterState.Maximized;
                if (presenter.State == OverlappedPresenterState.Maximized) presenter.Restore();
                app.MoveAndResize(bounds);
                Capture();
                if (maximize) presenter.Maximize();
            }
            catch (Win32Exception e) { Diagnostics.Record("placement.restore", e); }
        }

        void Save()
        {
            Capture();
            if (saved is null || saved == written) return;
            try
            {
                LocalSettings.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(saved));
                written = saved;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Diagnostics.Record("placement.save", e); }
        }

        Restore(displayChanged: false);
        var timer = queue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(350);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => { if (!finished) Save(); };
        app.Changed += (_, change) =>
        {
            if (finished) return;
            if (restoreAfterMinimize) Restore(displayChanged: true);
            if (change.DidPositionChange || change.DidSizeChange || change.DidPresenterChange) timer.Start();
        };
        var watcher = DisplayArea.CreateWatcher();
        void OnDisplayChanged() => queue.TryEnqueue(() => { if (!finished) Restore(displayChanged: true); });
        watcher.Removed += (_, _) => OnDisplayChanged();
        watcher.Updated += (_, _) => OnDisplayChanged();
        watcher.Start();
        window.Closed += (_, _) =>
        {
            finished = true;
            timer.Stop();
            watcher.Stop();
            Save();
        };
    }

    private void VerifyDetachedTimerPlacement()
    {
        if (!UiSmoke.Enabled || LocalSettings.VerificationDirectory is null || timerWindow is null)
            throw new InvalidOperationException("An isolated timer is required for placement verification.");
        string path = Path.Combine(LocalSettings.VerificationDirectory, "timer-placement.json");
        var monitor = MonitorOf(timerWindow);
        var placed = FitWindow(monitor.WorkArea, 80, 64, 624, 398);
        timerWindow.AppWindow.MoveAndResize(placed);
        timerWindow.Close();
        ShowTimer();
        if (!BoundsOf(timerWindow!).Equals(placed) || MonitorOf(timerWindow!).Id != monitor.Id)
            throw new InvalidOperationException("The timer lost its saved bounds when reopened.");
        timerWindow!.Close();

        var persisted = JsonSerializer.Deserialize<Placement>(File.ReadAllText(path))!;
        var disconnected = persisted with { Monitor = "disconnected-timer-display" };
        LocalSettings.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(disconnected));
        var expected = ResolvePlacement(GetMonitors(), disconnected, null, BoundsOf(this), new(624, 398));
        ShowTimer();
        if (!BoundsOf(timerWindow!).Equals(expected.Bounds) || !MonitorOf(timerWindow!).IsPrimary)
            throw new InvalidOperationException("The timer did not recover on the primary display.");

        timerWindow!.Close();
        File.Delete(path);
        ShowTimer();
        var firstOpen = ResolvePlacement(GetMonitors(), null, MonitorOf(this).Id, BoundsOf(this), timerWindow!.AppWindow.Size);
        if (!BoundsOf(timerWindow).Equals(firstOpen.Bounds))
            throw new InvalidOperationException("A timer with no saved placement did not open centered over Studio Controls.");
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
        int dpi = GetDpiForMonitor(handle, 0, out uint effectiveDpi, out _) == 0 && effectiveDpi > 0
            ? (int)effectiveDpi : 96;
        return new MonitorInfo(string.IsNullOrEmpty(id) ? info.DeviceName : id,
            new RectInt32(area.Left, area.Top, area.Right - area.Left, area.Bottom - area.Top),
            (info.Flags & 1) != 0, dpi);
    }

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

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
