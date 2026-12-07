/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; shared window theme and renderer tokens
 * Human guidance: share typography and palette values across WinUI, Markdown and the map
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace MarkVibe.Windows;

/// <summary>Holds the effective appearance chosen for one workspace window.</summary>
internal sealed record DesktopThemeState(Preferences Preferences, ShellLayout Layout, bool Dark, bool HighContrast);

/// <summary>Serializes the shared, mode-specific visual roles required by the trusted document renderer.</summary>
internal sealed record RendererPaletteTokens(string Paper, string Text, string Muted, string Line, string Accent,
    string AccentSoft, string Code, string SourceText, string SourceMuted, string SourceHeading, string SourceLink,
    string GlassOutline, string GlassHoverOutline);

/// <summary>Represents the global resource values used by the reader, source editor and standalone exports.</summary>
internal sealed record RendererThemeTokens(RendererPaletteTokens Light, RendererPaletteTokens Dark,
    string FontFamily, string MonoFontFamily, string CodeFontFamily, double MetaSize, double ControlSize,
    double BodySize, double SourceSize, double SplitSourceSize, string PrintCode);

/// <summary>Publishes the effective workspace appearance and projects global resources to WebView2.</summary>
internal sealed class DesktopThemeService(DesktopWorkspaceModel model)
{
    private DesktopThemeState? _current;
    private RendererThemeTokens? _rendererTokens;

    /// <summary>Notifies the shell after the effective appearance changes.</summary>
    internal event Action<DesktopThemeState>? Changed;

    /// <summary>Commits the effective appearance for the current Windows theme and workspace preferences.</summary>
    internal DesktopThemeState Update(bool dark, bool highContrast)
    {
        var next = new DesktopThemeState(model.EffectivePreferences, model.Layout, dark, highContrast);
        if (next != _current)
        {
            _current = next;
            Changed?.Invoke(next);
        }
        return next;
    }

    /// <summary>Creates both default palettes at once so the renderer can switch themes without reloading.</summary>
    internal RendererThemeTokens RendererTokens() => _rendererTokens ??= new(
        ReadPalette(dark: false), ReadPalette(dark: true),
        WindowsThemeResources.Family("SharedTextFontFamily"),
        WindowsThemeResources.Family("SharedMonospaceFontFamily"),
        WindowsThemeResources.Family("DocumentCodeFontFamily"),
        WindowsThemeResources.Size("UiTextSize11"), WindowsThemeResources.Size("UiTextSize12"),
        WindowsThemeResources.Size("UiTextSize16"), WindowsThemeResources.Size("UiTextSize20"),
        WindowsThemeResources.Size("UiTextSize17"),
        CssColor((SolidColorBrush)Application.Current.Resources["RendererPrintCodeBrush"]));

    /// <summary>Maps named WinUI resources to the corresponding web renderer roles.</summary>
    private static RendererPaletteTokens ReadPalette(bool dark)
    {
        var palette = WindowsThemeResources.Palette(dark);
        string Read(string name) => CssColor((SolidColorBrush)palette[name]);
        return new(Read("SharedPaperBrush"), Read("RendererTextBrush"), Read("RendererMutedBrush"),
            Read("RendererLineBrush"), Read("RendererAccentBrush"), Read("RendererAccentSoftBrush"),
            Read("RendererCodeBrush"), Read("SourceTextBrush"), Read("SourceMutedBrush"),
            Read("SourceHeadingBrush"), Read("SourceLinkBrush"), Read("ViewerGlassOutlineBrush"),
            Read("ViewerGlassHoverOutlineBrush"));
    }

    /// <summary>Converts Windows brush opacity to an equivalent CSS sRGB color.</summary>
    private static string CssColor(SolidColorBrush brush)
    {
        var color = brush.Color;
        var alpha = (byte)Math.Round(color.A * brush.Opacity);
        var rgb = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        return alpha == byte.MaxValue ? rgb : $"{rgb}{alpha:X2}";
    }
}
