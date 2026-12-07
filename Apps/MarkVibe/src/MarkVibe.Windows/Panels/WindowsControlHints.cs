/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; shared pointer and accessibility hints for native controls
 * Human guidance: preserve useful names and descriptions across the Focus controls
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 VBWR E */
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace MarkVibe.Windows;

/// <summary>Applies the same description to pointer and assistive-technology hints.</summary>
internal static class WindowsControlHints
{
    /// <summary>Sets the localized tooltip and accessible help text without changing the accessible name.</summary>
    internal static void SetDescription(FrameworkElement element, string description)
    {
        ToolTipService.SetToolTip(element, description);
        AutomationProperties.SetHelpText(element, description);
    }
}
