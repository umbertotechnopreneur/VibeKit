/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; reusable list row for openable, removable documents
 * Human guidance: reuse the document selection controls in the map and assistant
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 VBWR E */
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace MarkVibe.Windows;

/// <summary>Groups native open and remove actions with an optional document status.</summary>
internal sealed class WindowsRemovableDocumentRow : UserControl
{
    /// <summary>Arranges the supplied actions in reading order, wrapping when room is limited.</summary>
    internal WindowsRemovableDocumentRow(ButtonBase open, ButtonBase remove, TextBlock? details = null, double spacing = 8)
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var row = new NativeWrapPanel { Spacing = spacing };
        row.Children.Add(open);
        if (details is not null)
        {
            row.Children.Add(details);
        }

        row.Children.Add(remove);
        Content = row;
    }
}
