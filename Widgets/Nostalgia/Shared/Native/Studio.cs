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
    private StudioPanel? panel;
    private string? lastStatus;
    private bool quitting;
    internal bool IsQuitting => quitting;

    internal Studio()
    {
        long started = Stopwatch.GetTimestamp();
        Title = "VibeWare – " + Product;
        notification = OnNotification;
        if (Native.WidgetStart(WinRT.Interop.WindowNative.GetWindowHandle(this), 0, 1, notification) == 0)
            throw new InvalidOperationException(Native.Status);
        var engineElapsed = Stopwatch.GetElapsedTime(started);

        // Delay panel construction until the user opens it.
        Content = new Grid { RequestedTheme = SuiteSettings.Theme };
        AppWindow.Closing += OnClosing;
        timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        Closed += (_, _) =>
        {
            quitting = true;
            timer.Stop();
            Native.WidgetStop();
        };
        Refresh();
        Log.Information("Studio controller initialized EngineMs={EngineMs} TotalMs={TotalMs}",
            (int)engineElapsed.TotalMilliseconds, (int)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (quitting) return;
        args.Cancel = true;
        sender.Hide();
    }

    internal Task QuitAsync()
    {
        if (!quitting)
        {
            quitting = true;
            Close();
        }
        return Task.CompletedTask;
    }

    internal void Reveal() => Reveal(showSplash: false);

    internal void Reveal(bool showSplash, bool selectSettings = false)
    {
        if (quitting || GetPanel() is not { } current) return;
        if (selectSettings) current.SelectSettings();
        if (showSplash) StartupSplash.Attach(this, Product, Identifier + ".ico");
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Refresh();
        Activate();
    }

    internal static bool IsEffectActive()
    {
        Native.WidgetRead(out var state);
        return state.Active != 0;
    }

    internal void SetEffectFromLauncher(bool enabled) =>
        Change(() =>
        {
            if (!enabled || !IsEffectActive()) Native.WidgetEnable(enabled ? 1 : 0);
        });

    internal void SetSuspended(bool suspended)
    {
        if (!quitting) Native.WidgetSuspend(suspended ? 1 : 0);
    }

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
            throw;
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
            if (!quitting) panel?.ShowError(text);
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
