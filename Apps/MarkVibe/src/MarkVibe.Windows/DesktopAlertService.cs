/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; per-window status and in-app alerts; 2026-12-04
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
namespace MarkVibe.Windows;

/// <summary>Distinguishes the meaning of an alert independently of its display control.</summary>
internal enum DesktopAlertSeverity { Informational, Success, Warning, Error }

/// <summary>Represents the current toast, including its identity for dismissal and expiry.</summary>
internal sealed record DesktopToast(long Id, string Message, DesktopAlertSeverity Severity);

/// <summary>Owns the current in-app toast for one desktop window.</summary>
internal sealed class DesktopAlertService
{
    private readonly object _gate = new();
    private DesktopToast? _toast;
    private long _nextToastId;

    /// <summary>Notifies the owning window that it can read a new state snapshot.</summary>
    public event Action? Changed;

    /// <summary>Returns the active toast without requiring the window dispatcher.</summary>
    public DesktopToast? Toast
    {
        get { lock (_gate) { return _toast; } }
    }

    /// <summary>Publishes a toast and suppresses repetitions while it is visible.</summary>
    public void ShowToast(string message, DesktopAlertSeverity severity = DesktopAlertSeverity.Informational)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        lock (_gate)
        {
            var toast = _toast;
            if (toast != null && toast.Message == message && toast.Severity == severity)
            {
                return;
            }
            _toast = new(++_nextToastId, message, severity);
        }
        Changed?.Invoke();
    }

    /// <summary>Clears the toast only if the caller still holds its identity.</summary>
    public void DismissToast(long id)
    {
        lock (_gate)
        {
            if (_toast?.Id != id)
            {
                return;
            }
            _toast = null;
        }
        Changed?.Invoke();
    }
}
