/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; route desktop modal presentations through the injected window service
 * Human guidance: retain native dialogs and centralize their ownership
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

public sealed partial class DesktopWindow
{
    /// <summary>Shows a custom native modal with the same ownership and lifetime as confirmations.</summary>
    private Task ShowDialogAsync(DesktopDialogKind kind, string title, Func<CancellationToken, Task> show,
        CancellationToken token = default) =>
        _closing || _disposed ? Task.CompletedTask : _dialogs.ShowAsync(new(kind, T(title)), show, token);

    /// <summary>Returns affirmative consent for a one-off native confirmation.</summary>
    private Task<bool> ConfirmAsync(string title, string message, string action, CancellationToken token = default) =>
        _disposed ? Task.FromResult(false) : WindowsDialogs.ConfirmAsync(_dialogs, Shell.XamlRoot, title, message, action, token);
}
