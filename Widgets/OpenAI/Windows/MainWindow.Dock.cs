using System.ComponentModel;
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

    private void RestoreWindowPlacement()
    {
        if (settings.WindowPlacement is not { Width: > 0, Height: > 0 } saved) return;
        var displays = WindowDisplays.GetAll();
        var display = displays.FirstOrDefault(item => string.Equals(item.Id, saved.MonitorId, StringComparison.OrdinalIgnoreCase));
        bool fallback = display is null;
        display ??= displays.FirstOrDefault(item => item.Primary) ?? displays.FirstOrDefault();
        if (display is null) return;
        AppWindow.MoveAndResize(WindowDisplays.Restore(saved, display, fallback));
        if (fallback) SaveWindowPlacement();
    }

    private void SaveWindowPlacement()
    {
        var display = WindowDisplays.ForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        if (display is null) return;
        var position = AppWindow.Position;
        var size = AppWindow.Size;
        if (size.Width <= 0 || size.Height <= 0) return;
        var placement = new WindowPlacement(display.Id, position.X - display.WorkArea.X,
            position.Y - display.WorkArea.Y, size.Width, size.Height);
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
                SaveWindowPlacement();
                if (!desktopAppBar.TryGetMonitorBounds(out _))
                {
                    DockFailed("Windows could not find a display for the docked widget.");
                    return;
                }
                var position = AppWindow.Position;
                var size = AppWindow.Size;
                floatingBounds = new RectInt32(position.X, position.Y, size.Width, size.Height);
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
        RequestWidgetFit();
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
