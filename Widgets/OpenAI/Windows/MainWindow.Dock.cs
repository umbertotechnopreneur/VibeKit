using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using global::Windows.Graphics;

namespace OpenAIUsage.Windows;

public sealed partial class MainWindow
{
    private DesktopAppBar? desktopAppBar;
    private RectInt32? floatingBounds, dockBounds;
    private string? dockedEdge;
    private string? dockError;
    private bool trackingPlacement;
    private WindowPlacement? observedPlacement;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    private RectInt32? ResolveSavedPlacement()
    {
        if (settings.WindowPlacement is not { Width: > 0, Height: > 0 } saved) return null;
        var displays = WindowDisplays.GetAll();
        var display = displays.FirstOrDefault(item => string.Equals(item.Id, saved.MonitorId, StringComparison.OrdinalIgnoreCase));
        bool fallback = display is null;
        display ??= displays.FirstOrDefault(item => item.Primary) ?? displays.FirstOrDefault();
        return display is null ? null : WindowDisplays.Restore(saved, display, fallback);
    }

    private void RestoreWindowBounds(RectInt32 bounds)
    {
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (WindowDisplays.ReadWindowBounds(hwnd) is { } current && current.Equals(bounds)) return;
        const uint keepOrderAndFocus = 0x0004 | 0x0010;
        if (!SetWindowPos(hwnd, 0, bounds.X, bounds.Y, bounds.Width, bounds.Height, keepOrderAndFocus))
            AppWindow.MoveAndResize(bounds);
    }

    private WindowPlacement? ReadWindowPlacement()
    {
        if (IsDocked || !AppWindow.IsVisible ||
            AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored }) return null;
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (WindowDisplays.ReadWindowBounds(hwnd) is not { Width: > 0, Height: > 0 } bounds ||
            WindowDisplays.ForWindow(hwnd) is not { } display) return null;
        // Expanding the comparison is temporary. Persist the floating summary geometry.
        return new(display.Id, bounds.X - display.WorkArea.X, SummaryY(bounds.Y) - display.WorkArea.Y,
            bounds.Width, Math.Max(1, bounds.Height - costExpansionPixels));
    }

    private void SaveWindowPlacement()
    {
        var placement = ReadWindowPlacement();
        if (placement is null || placement == observedPlacement) return;
        observedPlacement = placement;
        if (placement == settings.WindowPlacement) return;
        var next = settings.Copy();
        next.WindowPlacement = placement;
        settings = next;
        settingsWriter.Queue(next);
    }

    private bool IsDocked => dockedEdge is not null;
    private bool DockedVertically => dockedEdge is "left" or "right";

    private void RestorePreferredDock()
    {
        if (!IsDocked && dockError is null && settings.DockPosition is "top" or "bottom" or "left" or "right")
            DockWidget(settings.DockPosition);
    }

    private void DockWidget(string edge)
    {
        if (closed || exitPending || !root.IsLoaded || dockedEdge == edge) return;
        dockError = null;
        bool wasTracking = trackingPlacement;
        trackingPlacement = false;
        try
        {
            desktopAppBar ??= new DesktopAppBar(WinRT.Interop.WindowNative.GetWindowHandle(this), DispatcherQueue, QueueLayout);
            if (!IsDocked)
            {
                if (wasTracking) SaveWindowPlacement();
                if (!desktopAppBar.TryGetMonitorBounds(out _))
                {
                    DockFailed("Windows could not find a display for the docked widget.");
                    return;
                }
                var position = AppWindow.Position;
                var size = AppWindow.Size;
                floatingBounds = new RectInt32(position.X, SummaryY(position.Y), size.Width, Math.Max(1, size.Height - costExpansionPixels));
                costAnchor = null;
                if (AppWindow.Presenter is OverlappedPresenter presenter)
                {
                    presenter.IsResizable = false;
                    presenter.SetBorderAndTitleBar(false, false);
                }
            }
            dockedEdge = edge;
            dockBounds = null;
            FitWindow();
        }
        catch (Win32Exception error)
        {
            DockFailed(error.Message);
        }
        finally { trackingPlacement = wasTracking; }
        if (IsDocked)
        {
            if (settings.DockPosition != edge) UpdateSettings(next => next.DockPosition = edge);
            SyncOwnedWindowZOrder(settingsWindow);
            SyncOwnedWindowZOrder(activeDialog);
        }
        RefreshMenuState();
        UpdateMenuStatus();
    }

    private bool ApplyDockBounds(int thickness)
    {
        if (!desktopAppBar!.TryReserve(dockedEdge!, thickness, out var bounds))
        {
            DockFailed("Windows could not reserve space for the widget.");
            return false;
        }
        if (!desktopAppBar.TryPlace(bounds))
        {
            DockFailed("Windows could not position the widget in the reserved space.");
            return false;
        }
        dockBounds = bounds;
        ApplyDockWindowShape(bounds.Width, bounds.Height);
        return true;
    }

    private void UndockWidget()
    {
        LeaveDock();
        dockError = null;
        SaveWindowPlacement();
        if (settings.DockPosition is not null) UpdateSettings(next => next.DockPosition = null);
        RefreshMenuState();
        UpdateMenuStatus();
    }

    private void LeaveDock()
    {
        if (!IsDocked) return;
        bool wasTracking = trackingPlacement;
        trackingPlacement = false;
        desktopAppBar!.Release();
        dockedEdge = null;
        dockBounds = null;
        ClearDockWindowShape();
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(true, false);
            presenter.IsResizable = true;
        }
        ApplyTopmost();
        if (floatingBounds is { } bounds)
        {
            var workArea = DisplayArea.GetFromRect(bounds, DisplayAreaFallback.Nearest).WorkArea;
            bounds.Width = Math.Min(bounds.Width, workArea.Width);
            bounds.Height = Math.Min(bounds.Height, workArea.Height);
            bounds.X = Math.Clamp(bounds.X, workArea.X, workArea.X + workArea.Width - bounds.Width);
            bounds.Y = Math.Clamp(bounds.Y, workArea.Y, workArea.Y + workArea.Height - bounds.Height);
            AppWindow.MoveAndResize(bounds);
        }
        floatingBounds = null;
        trackingPlacement = wasTracking;
        RequestWidgetFit(AppWindow.ClientSize);
    }

    private void DockFailed(string message)
    {
        LeaveDock();
        dockError = message;
        Diagnostics.Record("window.dock.failed", message);
        tray?.NotifyError(message);
        RefreshMenuState();
        UpdateMenuStatus();
    }
}
