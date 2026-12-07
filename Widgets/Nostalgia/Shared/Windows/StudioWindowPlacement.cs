// SPDX-License-Identifier: MIT
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace Tools.Widgets;

internal static class StudioWindowPlacement
{
    private sealed record Placement(string Monitor, int X, int Y, int Width, int Height, uint Dpi);

    internal static void Attach(Window window, string productId, int defaultWidth, int defaultHeight)
    {
        var appWindow = window.AppWindow;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VibeWare", "Nostalgia", "WindowPlacement", productId + ".json");

        try
        {
            var displays = DisplayTarget.GetConnected();
            var saved = Read(path);
            var previous = saved is null ? null : displays.FirstOrDefault(d => d.Matches(saved.Monitor));
            var display = previous ?? displays.FirstOrDefault(d => d.IsPrimary);
            if (display is not null)
            {
                // Move the still-hidden window to its destination before asking Windows for its DPI.
                if (DisplayTarget.GetStudioDisplay(displays, hwnd)?.Handle != display.Handle)
                    appWindow.MoveAndResize(Fit(display.WorkArea, defaultWidth, defaultHeight, null, null));

                uint dpi = WindowDpi(hwnd);
                double scale = dpi / (double)(saved?.Dpi ?? 96);
                appWindow.MoveAndResize(Fit(display.WorkArea, (saved?.Width ?? defaultWidth) * scale,
                    (saved?.Height ?? defaultHeight) * scale,
                    previous is null ? null : saved!.X * scale,
                    previous is null ? null : saved!.Y * scale));
            }
        }
        catch (COMException error)
        {
            Serilog.Log.Warning(error, "Could not restore window placement for {Product}", productId);
        }

        var last = Bounds(appWindow);
        (RectInt32 Bounds, uint Dpi)? pending = null;
        var timer = window.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(350);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => SavePending();
        appWindow.Changed += (_, args) =>
        {
            if ((!args.DidPositionChange && !args.DidSizeChange) || !appWindow.IsVisible ||
                appWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored }) return;
            var bounds = Bounds(appWindow);
            if (bounds.Width <= 0 || bounds.Height <= 0 || last.Equals(bounds)) return;
            last = bounds;
            pending = (bounds, WindowDpi(hwnd));
            timer.Stop();
            timer.Start();
        };
        window.Closed += (_, _) =>
        {
            timer.Stop();
            SavePending();
        };

        void SavePending()
        {
            if (pending is not { } position) return;
            var bounds = position.Bounds;
            var monitor = DisplayTarget.GetConnected()
                .OrderByDescending(d => Intersection(bounds, d.Bounds))
                .FirstOrDefault(d => Intersection(bounds, d.Bounds) > 0);
            if (monitor is null) return;
            var placement = new Placement(monitor.Id, bounds.X - monitor.WorkArea.X,
                bounds.Y - monitor.WorkArea.Y, bounds.Width, bounds.Height, position.Dpi);
            try
            {
                Write(path, placement);
                pending = null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Serilog.Log.Warning(error, "Could not save window placement for {Product}", productId);
            }
        }
    }

    private static Placement? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var saved = JsonSerializer.Deserialize<Placement>(File.ReadAllText(path));
            return saved is { Width: > 0, Height: > 0, Dpi: > 0 } && !string.IsNullOrWhiteSpace(saved.Monitor)
                ? saved : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Serilog.Log.Warning(error, "Could not read saved window placement");
            return null;
        }
    }

    private static void Write(string path, Placement placement)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(placement));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static RectInt32 Bounds(AppWindow window) =>
        new(window.Position.X, window.Position.Y, window.Size.Width, window.Size.Height);

    private static RectInt32 Fit(RectInt32 area, double width, double height, double? x, double? y)
    {
        int w = (int)Math.Clamp(Math.Round(width), 1, Math.Max(1, area.Width));
        int h = (int)Math.Clamp(Math.Round(height), 1, Math.Max(1, area.Height));
        int maxX = Math.Max(0, area.Width - w);
        int maxY = Math.Max(0, area.Height - h);
        return new(area.X + (int)Math.Clamp(x ?? maxX / 2, 0, maxX),
            area.Y + (int)Math.Clamp(y ?? maxY / 2, 0, maxY), w, h);
    }

    private static long Intersection(RectInt32 rect, (int X, int Y, int Width, int Height) monitor)
    {
        long width = Math.Min((long)rect.X + rect.Width, (long)monitor.X + monitor.Width) - Math.Max(rect.X, monitor.X);
        long height = Math.Min((long)rect.Y + rect.Height, (long)monitor.Y + monitor.Height) - Math.Max(rect.Y, monitor.Y);
        return Math.Max(0, width) * Math.Max(0, height);
    }

    private static uint WindowDpi(nint window)
    {
        uint dpi = GetDpiForWindow(window);
        return dpi != 0 ? dpi : 96;
    }

    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
}
