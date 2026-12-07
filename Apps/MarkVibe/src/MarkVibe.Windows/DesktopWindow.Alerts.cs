/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native in-app alert presentation; 2026-12-04
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

public sealed partial class DesktopWindow
{
    private DispatcherQueueTimer? _toastTimer;
    private long? _visibleToastId;
    private bool _alertsAttached;

    /// <summary>Subscribes the window’s native toast control to the injected services.</summary>
    private void WireAlerts()
    {
        _alertsAttached = true;
        _alerts.Changed += OnAlertsChanged;
        _dialogs.Changed += OnAlertsChanged;
        WindowToast.CloseButtonClick += CloseToast;
        RenderAlerts();
    }

    /// <summary>Stops toast expiry and prevents queued service updates from reaching a closed window.</summary>
    private void UnwireAlerts()
    {
        _alertsAttached = false;
        _alerts.Changed -= OnAlertsChanged;
        _dialogs.Changed -= OnAlertsChanged;
        WindowToast.CloseButtonClick -= CloseToast;
        _toastTimer?.Stop();
        _toastTimer = null;
    }

    /// <summary>Projects the latest snapshot on the UI thread, including when alerts originate in background work.</summary>
    private void OnAlertsChanged()
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            RenderAlerts();
        }
        else
        {
            DispatcherQueue.TryEnqueue(RenderAlerts);
        }
    }

    /// <summary>Renders the active toast when the window has no modal in front.</summary>
    private void RenderAlerts()
    {
        if (!_alertsAttached || _disposed)
        {
            return;
        }

        var toast = _dialogs.IsShowing ? null : _alerts.Toast;
        if (_visibleToastId == toast?.Id)
        {
            return;
        }

        _toastTimer?.Stop();
        _toastTimer = null;
        _visibleToastId = toast?.Id;
        WindowToast.IsOpen = false;
        if (toast == null)
        {
            return;
        }

        WindowToast.Severity = toast.Severity switch
        {
            DesktopAlertSeverity.Error => InfoBarSeverity.Error,
            DesktopAlertSeverity.Warning => InfoBarSeverity.Warning,
            DesktopAlertSeverity.Success => InfoBarSeverity.Success,
            _ => InfoBarSeverity.Informational
        };
        WindowToast.Message = T(toast.Message);
        WindowToast.IsOpen = true;

        // Capture the toast identity so a queued tick can never clear a replacement.
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(toast.Severity is DesktopAlertSeverity.Error or DesktopAlertSeverity.Warning ? 12 : 7);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => _alerts.DismissToast(toast.Id);
        _toastTimer = timer;
        timer.Start();
    }

    /// <summary>Routes only a deliberate user dismissal through the model.</summary>
    private void CloseToast(InfoBar sender, object args)
    {
        if (_visibleToastId is long id)
        {
            _alerts.DismissToast(id);
        }
    }
}
