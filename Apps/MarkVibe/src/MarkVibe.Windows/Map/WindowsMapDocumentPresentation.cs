/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; shared title and path styles for native map documents
 * Human guidance: reuse document presentation and retain each surface's interaction
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarkVibe.Windows;

/// <summary>Shares the native document text styles across suggestions, compact cards and inspector links.</summary>
internal sealed class WindowsMapDocumentPresentation
{
    /// <summary>Provides lightweight title and path content for the native suggestion list.</summary>
    internal DataTemplate SuggestionTemplate => (DataTemplate)Application.Current.Resources["MapDocumentSuggestionTemplate"];

    /// <summary>Provides compact cards with an intro and the host used by the recycled inline preview.</summary>
    internal DataTemplate CompactTemplate => (DataTemplate)Application.Current.Resources["MapDocumentCompactTemplate"];

    /// <summary>Creates a wrapping title for a document link or route step in the inspector.</summary>
    internal TextBlock InspectorTitle(string title) => new()
    {
        Text = title,
        Style = (Style)Application.Current.Resources["MapInspectorDocumentTitleStyle"]
    };

    /// <summary>Creates the path label, including any destination anchor supplied by the inspector.</summary>
    internal TextBlock InspectorPath(string path) => new()
    {
        Text = path,
        Style = (Style)Application.Current.Resources["MapInspectorDocumentPathStyle"]
    };

    /// <summary>Creates the same monospace path used by the compact cards for the customization preview.</summary>
    internal TextBlock PreviewPath(string path) => new()
    {
        Text = path,
        Style = (Style)Application.Current.Resources["MapDocumentMonospacePathStyle"]
    };
}
