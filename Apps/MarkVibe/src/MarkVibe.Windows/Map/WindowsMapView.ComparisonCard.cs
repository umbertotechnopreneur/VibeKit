/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; extracted the native document comparison card
 * Human guidance: reuse the shared panel heading and retain the comparison layout
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace MarkVibe.Windows;

internal sealed partial class WindowsMapView
{
    /// <summary>Displays one comparison document with a pinned heading and an independently scrolling preview.</summary>
    private sealed class ComparisonCard : UserControl
    {
        private readonly StackPanel _body = new() { Padding = new Thickness(14, 9, 14, 54), Spacing = 7 };

        /// <summary>Identifies the document whose active revision supplies the preview.</summary>
        internal string DocumentPath { get; }

        /// <summary>Creates the card with its catalog introduction and the caller's open action.</summary>
        internal ComparisonCard(MapExplorationDocument document, Brush surface, Button open)
        {
            DocumentPath = document.Path;
            IsTabStop = false;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            VerticalContentAlignment = VerticalAlignment.Stretch;
            _body.Children.Add(Label(document.Introduction, "UiTextSize16"));

            var title = Title(Path.GetFileName(document.Path), "UiTextSize15");
            var captions = new StackPanel { Spacing = 2 };
            captions.Children.Add(title);
            captions.Children.Add(Label(document.Title, "UiTextSize13"));

            open.Content = new FontIcon { Glyph = "\uE8E5", FontSize = WindowsThemeResources.Size("UiIconSize14") };
            open.Style = (Style)Application.Current.Resources["SubtleButtonStyle"];
            var header = new WindowsPanelHeader
            {
                Heading = captions,
                Actions = open,
                HeaderPadding = new Thickness(14, 10, 8, 8),
                ColumnGap = 6
            };

            var scroll = new ScrollViewer
            {
                Content = _body,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                ZoomMode = ZoomMode.Disabled
            };
            Content = new Border
            {
                Style = (Style)Application.Current.Resources["MapPanelStyle"],
                Background = surface,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Child = new WindowsDocumentPreviewFrame { Header = header, Body = scroll }
            };
        }

        /// <summary>Shows up to 28 supported sections and keeps the introduction when the document has none.</summary>
        internal void ShowPreview(MarkdownModel document)
        {
            var rows = new List<TextBlock>();
            var listEnd = -1;
            foreach (var element in document.Elements.OrderBy(item => item.SourceStart))
            {
                if (rows.Count == 28)
                {
                    break;
                }
                if (element.Kind.StartsWith("heading-", StringComparison.Ordinal))
                {
                    var heading = element.Quote.TrimStart('#', ' ').TrimEnd('#', ' ');
                    if (!heading.Equals(document.Title, StringComparison.Ordinal) && heading.Length > 0)
                    {
                        var caption = Title(heading, "UiTextSize19");
                        caption.Margin = new Thickness(0, 7, 0, 1);
                        AutomationProperties.SetHeadingLevel(caption, AutomationHeadingLevel.Level2);
                        rows.Add(caption);
                    }
                }
                else if (element.Kind == "list-item")
                {
                    listEnd = Math.Max(listEnd, element.SourceEnd);
                    rows.Add(Label("• " + element.Quote.TrimStart('-', '+', '*', ' '), "UiTextSize16"));
                }
                else if ((element.Kind is "paragraph" or "quote") && element.SourceStart >= listEnd && element.Quote.Length > 0)
                {
                    rows.Add(Label(element.Quote, "UiTextSize16"));
                }
            }
            if (rows.Count == 0)
            {
                return;
            }
            _body.Children.Clear();
            foreach (var row in rows)
            {
                _body.Children.Add(row);
            }
        }
    }
}
