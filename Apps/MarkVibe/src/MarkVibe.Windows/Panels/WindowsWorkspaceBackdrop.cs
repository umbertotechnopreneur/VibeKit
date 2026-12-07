/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native Mica for the workspace chrome
 * Human guidance: use Mica in the shell and Acrylic for raised controls
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml.Media;

namespace MarkVibe.Windows;

/// <summary>Creates the base material exposed by the workspace caption, navigation and footer.</summary>
internal static class WindowsWorkspaceBackdrop
{
    /// <summary>Uses the subtle wallpaper tint of standard Mica and lets WinUI manage activation and solid fallbacks.</summary>
    public static SystemBackdrop Create() => new MicaBackdrop { Kind = MicaKind.Base };
}
