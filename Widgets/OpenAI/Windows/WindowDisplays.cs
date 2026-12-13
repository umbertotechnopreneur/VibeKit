using System.Runtime.InteropServices;
using global::Windows.Graphics;

namespace OpenAIUsage.Windows;

// Monitor interface paths identify the physical display even when desktop coordinates change.
internal static class WindowDisplays
{
    internal sealed record Display(string Id, RectInt32 WorkArea, bool Primary);

    internal static List<Display> GetAll()
    {
        var displays = new List<Display>();
        MonitorCallback callback = (nint monitor, nint dc, ref NativeRect bounds, nint data) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info)) return true;
            var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            string id = EnumDisplayDevices(info.Device, 0, ref device, 1) && !string.IsNullOrWhiteSpace(device.DeviceId)
                ? device.DeviceId : info.Device;
            displays.Add(new(id, info.Work.ToRect(), (info.Flags & 1) != 0));
            return true;
        };
        EnumDisplayMonitors(0, 0, callback, 0);
        GC.KeepAlive(callback);
        return displays;
    }

    internal static Display? ForWindow(nint hwnd)
    {
        nint monitor = MonitorFromWindow(hwnd, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == 0 || !GetMonitorInfo(monitor, ref info)) return null;
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        string id = EnumDisplayDevices(info.Device, 0, ref device, 1) && !string.IsNullOrWhiteSpace(device.DeviceId)
            ? device.DeviceId : info.Device;
        return new(id, info.Work.ToRect(), (info.Flags & 1) != 0);
    }

    internal static RectInt32 Restore(WindowPlacement saved, Display display, bool fallback)
    {
        var area = display.WorkArea;
        var bounds = saved.Fit(area.X, area.Y, area.Width, area.Height, fallback);
        return new(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }

    internal static RectInt32? ReadWindowBounds(nint hwnd) =>
        GetWindowRect(hwnd, out var bounds) ? bounds.ToRect() : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly RectInt32 ToRect() => new(Left, Top, Right - Left, Bottom - Top);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }
    private delegate bool MonitorCallback(nint monitor, nint dc, ref NativeRect bounds, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out NativeRect bounds);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string device, uint index, ref DisplayDevice display, uint flags);
}
