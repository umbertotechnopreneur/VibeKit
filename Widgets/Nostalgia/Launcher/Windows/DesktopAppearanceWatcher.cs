// SPDX-License-Identifier: MIT
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.UI.ViewManagement;
using WinRT.Interop;

namespace VibeWare.Nostalgia;

internal sealed class DesktopAppearanceWatcher : IDisposable
{
    private const uint SubclassId = 0x4E534441;
    private const uint WmSystemColorChange = 0x0015;
    private const uint WmSettingChange = 0x001A;
    private const uint WmNcDestroy = 0x0082;
    private const uint WmThemeChanged = 0x031A;
    private const uint WmDwmColorizationColorChanged = 0x0320;
    private const uint SpiSetDesktopWallpaper = 0x0014;

    private readonly nint hwnd;
    private readonly DispatcherQueue dispatcher;
    private readonly Action changed;
    private readonly SubclassProc subclassProc;
    private readonly UISettings? colorSettings;
    private readonly FileSystemWatcher? wallpaperWatcher;
    private bool subclassInstalled;
    private volatile bool disposed;

    public DesktopAppearanceWatcher(Window window, Action changed)
    {
        hwnd = WindowNative.GetWindowHandle(window);
        dispatcher = window.DispatcherQueue;
        this.changed = changed;
        subclassProc = OnWindowMessage;
        subclassInstalled = SetWindowSubclass(hwnd, subclassProc, SubclassId, 0);
        if (!subclassInstalled)
            Serilog.Log.Warning("Could not subscribe to desktop appearance window messages");

        try
        {
            var settings = new UISettings();
            settings.ColorValuesChanged += OnColorValuesChanged;
            colorSettings = settings;
        }
        catch (COMException error)
        {
            Serilog.Log.Warning(error, "Could not watch Windows UI colors");
        }

        wallpaperWatcher = WatchWallpaperCache();
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        RemoveSubclass();
        wallpaperWatcher?.Dispose();
        if (colorSettings is not null)
        {
            try { colorSettings.ColorValuesChanged -= OnColorValuesChanged; }
            catch (COMException error) { Serilog.Log.Warning(error, "Could not detach the Windows UI color listener"); }
        }
    }

    private nint OnWindowMessage(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == WmNcDestroy)
            RemoveSubclass();
        else if (message is WmSystemColorChange or WmThemeChanged or WmDwmColorizationColorChanged ||
                 (message == WmSettingChange && IsAppearanceSetting(wParam, lParam)))
            QueueChange();

        return DefSubclassProc(window, message, wParam, lParam);
    }

    private void RemoveSubclass()
    {
        if (!subclassInstalled)
            return;

        RemoveWindowSubclass(hwnd, subclassProc, SubclassId);
        subclassInstalled = false;
    }

    private static bool IsAppearanceSetting(nuint action, nint area)
    {
        return action == SpiSetDesktopWallpaper ||
               (area != 0 && Marshal.PtrToStringUni(area) is "ImmersiveColorSet" or "Wallpaper");
    }

    private void OnColorValuesChanged(UISettings sender, object args) => QueueChange();

    private FileSystemWatcher? WatchWallpaperCache()
    {
        // Settings and slideshows can change the image without a wallpaper broadcast.
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrEmpty(appData))
            return null;

        var themesPath = Path.Combine(appData, "Microsoft", "Windows", "Themes");
        if (!Directory.Exists(themesPath))
            return null;

        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(themesPath)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName,
            };
            watcher.Filters.Add("TranscodedWallpaper*");
            watcher.Filters.Add("CachedImage*");
            watcher.Filters.Add("CachedFiles");
            watcher.Changed += OnWallpaperCacheChanged;
            watcher.Created += OnWallpaperCacheChanged;
            watcher.Deleted += OnWallpaperCacheChanged;
            watcher.Renamed += OnWallpaperCacheChanged;
            watcher.Error += OnWallpaperWatcherError;
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            watcher?.Dispose();
            Serilog.Log.Warning(error, "Could not watch the Windows wallpaper cache");
            return null;
        }
    }

    private void OnWallpaperCacheChanged(object sender, FileSystemEventArgs args) => QueueChange();

    private void OnWallpaperWatcherError(object sender, ErrorEventArgs args)
    {
        var error = args.GetException();
        Serilog.Log.Warning(error, "The Windows wallpaper cache watcher reported an error");
        if (error is InternalBufferOverflowException)
            QueueChange();
    }

    private void QueueChange()
    {
        if (!disposed)
        {
            dispatcher.TryEnqueue(() =>
            {
                if (!disposed)
                    changed();
            });
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint SubclassProc(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
}
