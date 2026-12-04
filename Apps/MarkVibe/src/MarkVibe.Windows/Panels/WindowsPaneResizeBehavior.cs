/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; shared native pane resize gestures
 * Human guidance: reuse the resize behavior across the document, assistant and map panes
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 VBWR E */
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;

namespace MarkVibe.Windows;

/// <summary>Routes native splitter movement to the pane that owns its dimensions.</summary>
internal static class WindowsPaneResizeBehavior
{
    /// <summary>Connects preview, completion and keyboard steps with a per-pane readiness condition.</summary>
    internal static void Attach(Thumb grip, double keyboardStep, Action<double> preview, Action<bool> complete,
        Action<double> resizeByKey, Func<bool>? canResize = null)
    {
        grip.DragDelta += (_, args) =>
        {
            if (canResize?.Invoke() != false)
            {
                preview(args.HorizontalChange);
            }
        };
        grip.DragCompleted += (_, args) => complete(args.Canceled);
        grip.KeyDown += (_, args) =>
        {
            if (args.Key is not (VirtualKey.Left or VirtualKey.Right) || canResize?.Invoke() == false)
            {
                return;
            }

            args.Handled = true;
            resizeByKey(args.Key == VirtualKey.Left ? -keyboardStep : keyboardStep);
        };
    }
}
