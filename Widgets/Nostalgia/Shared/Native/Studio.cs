// SPDX-License-Identifier: MIT
using System.Diagnostics;
using System.Runtime.InteropServices;
using Serilog;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tools.Widgets;

namespace VibeWare.EffectsStudio;

internal sealed partial class Studio : Window
{
    private readonly Native.Notification notification;
    private readonly DispatcherQueueTimer timer;
    private readonly WidgetTrayIcon tray;
    private readonly WidgetCloseDialog closeDialog = new();
    private StudioPanel? panel;
    private string? lastStatus;
    private bool quitting;
    internal bool IsQuitting => quitting;
    internal bool HasTray => tray.IsVisible;

    internal Studio(bool startup, bool panelOnly)
    {
        long started = Stopwatch.GetTimestamp();
        Title = "VibeWare – " + Product;
        string iconPath = Path.Combine(AppContext.BaseDirectory, Identifier + ".ico");
        notification = OnNotification;
        if (Native.WidgetStart(WinRT.Interop.WindowNative.GetWindowHandle(this), startup ? 1 : 0, panelOnly ? 1 : 0, notification) == 0)
            throw new InvalidOperationException(Native.Status);
        var engineElapsed = Stopwatch.GetElapsedTime(started);

        // The tray reads its theme from the owner's content even before the studio is opened.
        Content = new Grid { RequestedTheme = StudioPanel.SavedTheme() };
        var menu = new WidgetTrayMenu(this, Reveal, () => Reveal(selectSettings: true, showSplash: false), ShowAbout,
            Quit,
            () => (IsEffectActive(), true),
            enabled => Change(() => Native.WidgetEnable(enabled ? 1 : 0)), AddTrayCommands);
        tray = new WidgetTrayIcon(this, Product, iconPath, menu, Reveal);
        try { tray.Show(); }
        catch (System.ComponentModel.Win32Exception)
        {
            Log.Warning("The notification area is unavailable");
        }
        AppWindow.Closing += OnClosing;
        timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        var control = new EffectControl(Identifier, DispatcherQueue, IsEffectActive, SetEffectFromLauncher);
        Closed += (_, _) =>
        {
            control.Dispose();
            quitting = true;
            timer.Stop();
            Native.WidgetStop();
            tray.Dispose();
        };
        Refresh();
        Log.Information("Studio controller initialized EngineMs={EngineMs} TotalMs={TotalMs}",
            (int)engineElapsed.TotalMilliseconds, (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (quitting) return;
        args.Cancel = true;
        if (closeDialog.FocusIfOpen(this) || Content is not FrameworkElement { XamlRoot: not null } || panel is null) return;
        try
        {
            var choice = await closeDialog.ChooseAsync(this, Product, HasTray);
            if (quitting) return;
            if (choice == WidgetCloseChoice.Quit) Quit();
            else if (choice == WidgetCloseChoice.Minimize)
            {
                if (HasTray) sender.Hide();
                else panel.ShowError("The notification area is unavailable. The window is still open.");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            if (!quitting)
            {
                Log.Warning(ex, "Could not display the close dialog");
                panel.ShowError("Could not show the close options.");
            }
        }
    }

    private void Quit()
    {
        if (quitting || closeDialog.RequestQuitIfOpen()) return;
        quitting = true;
        Close();
    }

    internal void Reveal() => Reveal(showSplash: false);

    internal void Reveal(bool showSplash, bool selectSettings = false)
    {
        if (quitting || GetPanel() is not { } current) return;
        if (selectSettings) current.SelectSettings();
        if (!HasTray) current.ShowError("The notification area is unavailable. Keep this window open to use the effect.");
        if (showSplash) StartupSplash.Attach(this, Product, Identifier + ".ico");
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Refresh();
        Activate();
    }

    private static bool IsEffectActive()
    {
        Native.WidgetRead(out var state);
        return state.Active != 0;
    }

    internal void SetEffectFromLauncher(bool enabled) =>
        Change(() =>
        {
            if (!enabled || !IsEffectActive()) Native.WidgetEnable(enabled ? 1 : 0);
        });

    private StudioPanel? GetPanel()
    {
        if (panel is not null) return panel;
        try
        {
            long started = Stopwatch.GetTimestamp();
            AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, Identifier + ".ico"));
            panel = new StudioPanel(this);
            Log.Information("Studio panel constructed ElapsedMs={ElapsedMs}", (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return panel;
        }
        catch (Exception error)
        {
            Log.Error(error, "Could not open the studio for {Product}", Product);
            App.ShowError(error.Message);
            if (!HasTray) Quit();
            return null;
        }
    }

    private void Refresh()
    {
        string detail = Native.Status;
        if (lastStatus != detail)
        {
            lastStatus = detail;
            Log.Information("Effect status {Status}", detail);
        }
        if (panel is not null && AppWindow.IsVisible)
        {
            Native.WidgetRead(out var state);
            panel.Refresh(state, detail);
        }
    }

    internal void Change(Action action)
    {
        if (quitting) return;
        action();
        Refresh();
    }

    private void OnNotification(nint message)
    {
        string text = Marshal.PtrToStringUni(message) ?? "";
        DispatcherQueue.TryEnqueue(() =>
        {
            if (quitting || !HasTray) return;
            try { tray.Notify(Product, text, silent: true); }
            catch (System.ComponentModel.Win32Exception) { Log.Warning("The notification area could not display the effect notice"); }
        });
    }

    internal void ShowAbout()
    {
        if (quitting || GetPanel() is null) return;
        WidgetAboutWindow.Show(this, new WidgetIdentity(
            Identifier, Product, typeof(Studio).Assembly.GetName().Version!, Description, Identifier + ".ico",
            "https://github.com/umbertotechnopreneur/VibeKit/tree/main/Widgets/Nostalgia/" + Identifier, "MIT License"));
    }
}
