/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; apply shared WinUI resource aliases to native templates
 * Human guidance: define colors, typography and styles in global resource dictionaries
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace MarkVibe.Windows;

/// <summary>Resolves shared type sizes and applies theme-specific template aliases to their intended scope.</summary>
internal static class WindowsThemeResources
{
    /// <summary>Reads a named, device-independent size from the application typography dictionary.</summary>
    internal static double Size(string key) => (double)Application.Current.Resources[key];

    /// <summary>Reads the leading font family shared by the native and web renderers.</summary>
    internal static string Family(string key) => ((FontFamily)Application.Current.Resources[key]).Source;

    /// <summary>Resolves an explicit light or dark palette even when the active window overrides Windows' theme.</summary>
    internal static ResourceDictionary Palette(bool dark) =>
        (ResourceDictionary)PaletteResources().ThemeDictionaries[dark ? "Dark" : "Light"];

    /// <summary>Returns the shared palette dictionary that also owns the native template aliases.</summary>
    private static ResourceDictionary PaletteResources() => Application.Current.Resources.MergedDictionaries.Single(
        dictionary => dictionary.ContainsKey("WorkspaceToggleResourceAliases"));

    /// <summary>Applies global aliases in each theme without altering WinUI defaults for unrelated controls.</summary>
    internal static void ApplyAliases(FrameworkElement element, string key)
    {
        var paletteResources = PaletteResources();
        var aliases = (ResourceDictionary)paletteResources[key];
        foreach (var (theme, value) in paletteResources.ThemeDictionaries)
        {
            var palette = (ResourceDictionary)value;
            var themedOverrides = new ResourceDictionary();
            foreach (var (target, source) in aliases)
            {
                themedOverrides[target] = palette.TryGetValue(source, out var resource) ? resource : paletteResources[source];
            }
            element.Resources.ThemeDictionaries[theme] = themedOverrides;
        }
    }
}
