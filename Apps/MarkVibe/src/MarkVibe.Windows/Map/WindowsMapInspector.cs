/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; standalone native map inspector
 * Human guidance: use one inspector in both compact and docked map layouts
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.UI;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Contains the document and related items shown by the inspector.</summary>
internal sealed record MapInspectorSnapshot(
    DocumentCard Document,
    string? Statistics,
    IReadOnlyList<MapInspectorLink> Incoming,
    IReadOnlyList<MapInspectorLink> Outgoing,
    IReadOnlyList<MapInspectorLink> Route,
    string RouteStart,
    string RouteMessage,
    string ReferenceLabel,
    IReadOnlyList<MapInspectorFolder> Folders);

/// <summary>Describes a link or route step, including whether its target is available.</summary>
internal sealed record MapInspectorLink(string Title, string Path, string Anchor, bool Available);

/// <summary>Describes a folder island and its current collapsed state.</summary>
internal sealed record MapInspectorFolder(MapFolder Folder, bool Collapsed);

/// <summary>Identifies the owner's command requested by an inspector action.</summary>
internal enum MapInspectorAction
{
    OpenDocument,
    ReadHere,
    FollowLink,
    FocusLink,
    StartRoute,
    FinishRoute,
    ClearRoute,
    CustomizeCard,
    ToggleReference,
    ToggleFolder
}

/// <summary>Carries a requested command and its document or folder target.</summary>
internal readonly record struct MapInspectorCommand(MapInspectorAction Action, string Path, string Anchor = "");

/// <summary>Presents the selected map document and related controls in either inspector placement.</summary>
internal sealed class WindowsMapInspector : UserControl
{
    private readonly StackPanel _body = new() { Spacing = 7, Margin = new Thickness(12) };
    private readonly WindowsMapDocumentPresentation _documents = new();
    private readonly List<(ContentControl Host, bool Incoming)> _linkIcons = [];
    private readonly Func<Color, FrameworkElement> _createLinkIcon;
    private Color _incomingInk;
    private Color _outgoingInk;
    private bool _incomingOpen;
    private bool _outgoingOpen;
    private bool _outlineOpen;
    private bool _routeOpen;
    private bool _actionsOpen;

    /// <summary>Creates the inspector and accepts a factory for the existing themed map icon.</summary>
    internal WindowsMapInspector(Func<Color, FrameworkElement> createLinkIcon)
    {
        _createLinkIcon = createLinkIcon;
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Content = _body;
    }

    /// <summary>Resets disclosures when loading a different workspace.</summary>
    internal void ResetSections() =>
        _incomingOpen = _outgoingOpen = _outlineOpen = _routeOpen = _actionsOpen = false;

    /// <summary>Clears the previous document and releases its command handlers.</summary>
    internal void Clear()
    {
        _body.Children.Clear();
        _linkIcons.Clear();
    }

    /// <summary>Applies the legend's resolved colors to mounted and future link icons.</summary>
    internal void SetLinkColors(Color incoming, Color outgoing)
    {
        if (_incomingInk == incoming && _outgoingInk == outgoing)
        {
            return;
        }

        _incomingInk = incoming;
        _outgoingInk = outgoing;
        foreach (var (host, isIncoming) in _linkIcons)
        {
            host.Content = LinkIcon(isIncoming);
        }
    }

    /// <summary>Renders the current document and forwards native command requests to the owner.</summary>
    internal void Show(MapInspectorSnapshot? state, Action<MapInspectorCommand> request,
        Func<MapInspectorLink, MenuFlyout?> createLinkMenu)
    {
        Clear();
        if (state is not { } snapshot)
        {
            _body.Children.Add(Label(T("No documents in this map")));
            return;
        }

        var card = snapshot.Document;
        var heading = Label(card.Title, "UiTextSize20");
        heading.FontWeight = FontWeights.SemiBold;
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        var captions = new StackPanel { Spacing = 2 };
        captions.Children.Add(heading);
        captions.Children.Add(Label(card.Path, "UiTextSize13"));
        var header = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 1, 0, 5) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        var icon = new SymbolIcon(Symbol.Document) { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        header.Children.Add(icon);
        Grid.SetColumn(captions, 1);
        header.Children.Add(captions);
        _body.Children.Add(header);
        if (card.Introduction.Length > 0)
        {
            _body.Children.Add(Label(card.Introduction));
        }
        if (snapshot.Statistics != null)
        {
            _body.Children.Add(Label(snapshot.Statistics, "UiTextSize12"));
        }
        var primary = new NativeWrapPanel { Spacing = 8, Margin = new Thickness(0, 3, 0, 5) };
        primary.Children.Add(CommandButton("Open document", () => request(new(MapInspectorAction.OpenDocument, card.Path))));
        primary.Children.Add(CommandButton("Read here", () => request(new(MapInspectorAction.ReadHere, card.Path))));
        _body.Children.Add(primary);

        _body.Children.Add(LinkSection("Links to this page", true, snapshot.Incoming, request, createLinkMenu));
        _body.Children.Add(LinkSection("Links from this page", false, snapshot.Outgoing, request, createLinkMenu));

        var headings = card.Headings.Take(12).ToArray();
        if (headings.Length > 0)
        {
            var caption = T("Outline") + " · " + headings.Length.ToString(System.Globalization.CultureInfo.CurrentCulture);
            _body.Children.Add(Section(caption, BuildOutline, _outlineOpen, open => _outlineOpen = open));
        }

        var start = snapshot.RouteStart.Length > 0 ? T("Route start: {0}", snapshot.RouteStart) : null;
        var result = snapshot.RouteMessage.Length > 0 ? T(snapshot.RouteMessage, Math.Max(0, snapshot.Route.Count - 1)) : null;
        _body.Children.Add(Section(T("Route"), BuildRoute, _routeOpen, open => _routeOpen = open, result ?? start));
        _body.Children.Add(Section(T("More actions"), BuildActions, _actionsOpen, open => _actionsOpen = open));

        if (snapshot.Folders.Count > 0)
        {
            var folders = new StackPanel { Spacing = 4 };
            foreach (var island in snapshot.Folders)
            {
                var folder = island.Folder;
                var name = folder.Path.Length == 0 ? "Workspace" : folder.Path;
                var label = $"{(island.Collapsed ? "Expand" : "Collapse")} {name} ({folder.Count})";
                var button = new Button { Content = T(label), VerticalAlignment = VerticalAlignment.Center };
                ToolTipService.SetToolTip(button, T(label));
                button.Click += (_, _) => request(new(MapInspectorAction.ToggleFolder, folder.Path));
                folders.Children.Add(button);
            }
            _body.Children.Add(new Expander
            {
                Header = T("Folder islands"),
                Content = folders,
                HorizontalAlignment = HorizontalAlignment.Stretch
            });
        }

        /// <summary>Shows a bounded list of headings following the owner's existing reader behavior.</summary>
        StackPanel BuildOutline()
        {
            var rows = new StackPanel { Spacing = 4 };
            foreach (var heading in headings)
            {
                var row = CommandButton(heading.Text, () => request(new(MapInspectorAction.FollowLink, card.Path, heading.Id)), localized: false);
                row.HorizontalAlignment = HorizontalAlignment.Stretch;
                row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                rows.Children.Add(row);
            }
            return rows;
        }

        /// <summary>Creates route commands and clickable steps only when the section is expanded.</summary>
        StackPanel BuildRoute()
        {
            var panel = new StackPanel { Spacing = 5 };
            if (result != null && start != null)
            {
                panel.Children.Add(Label(start));
            }
            var commands = new NativeWrapPanel { Spacing = 6 };
            commands.Children.Add(CommandButton("Set route start", () => request(new(MapInspectorAction.StartRoute, card.Path))));
            if (start != null)
            {
                commands.Children.Add(CommandButton("Find route to this document", () => request(new(MapInspectorAction.FinishRoute, card.Path))));
                commands.Children.Add(CommandButton("Clear route", () => request(new(MapInspectorAction.ClearRoute, card.Path))));
            }
            panel.Children.Add(commands);
            if (result != null)
            {
                panel.Children.Add(Label(T("Connections in either direction")));
                foreach (var link in snapshot.Route)
                {
                    panel.Children.Add(LinkRow(link, incoming: false, request, createLinkMenu, center: true));
                }
            }
            return panel;
        }

        /// <summary>Exposes card appearance and the current AI context action.</summary>
        StackPanel BuildActions()
        {
            var panel = new StackPanel { Spacing = 4 };
            panel.Children.Add(CommandButton("Customize card", () => request(new(MapInspectorAction.CustomizeCard, card.Path))));
            panel.Children.Add(CommandButton(snapshot.ReferenceLabel, () => request(new(MapInspectorAction.ToggleReference, card.Path))));
            return panel;
        }
    }

    /// <summary>Shows a native disclosure with an optional summary visible when collapsed.</summary>
    private static Expander Section(string title, Func<FrameworkElement> buildContent, bool expanded,
        Action<bool> expansionChanged, string? summary = null)
    {
        var header = new StackPanel { Spacing = 2 };
        header.Children.Add(Label(title));
        if (summary != null)
        {
            header.Children.Add(Label(summary, "UiTextSize12"));
        }
        var name = summary == null ? title : title + " · " + summary;
        return Section(header, name, buildContent, expanded, expansionChanged);
    }

    /// <summary>Builds content once when expanded and retains the section's native interaction.</summary>
    private static Expander Section(FrameworkElement header, string name, Func<FrameworkElement> buildContent,
        bool expanded, Action<bool> expansionChanged)
    {
        var section = new Expander
        {
            Header = header,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(section, name);
        section.Expanding += (_, _) =>
        {
            section.Content ??= buildContent();
            expansionChanged(true);
        };
        section.Collapsed += (_, _) => expansionChanged(false);
        if (expanded)
        {
            section.Content = buildContent();
            section.IsExpanded = true;
        }
        return section;
    }

    /// <summary>Creates a keyboard-focusable command with a native caption that wraps in narrow space.</summary>
    private static Button CommandButton(string label, Action action, bool localized = true)
    {
        var caption = localized ? T(label) : label;
        var button = new Button { Content = Label(caption), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(button, caption);
        ToolTipService.SetToolTip(button, caption);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>Displays direction and link count, creating rows only when the section is expanded.</summary>
    private Expander LinkSection(string title, bool incoming, IReadOnlyList<MapInspectorLink> links,
        Action<MapInspectorCommand> request, Func<MapInspectorLink, MenuFlyout?> createLinkMenu)
    {
        var count = links.Count.ToString(System.Globalization.CultureInfo.CurrentCulture);
        var name = T(title) + " · " + count;
        var heading = Label((incoming ? "← " : "→ ") + name);
        return Section(heading, name, BuildRows, incoming ? _incomingOpen : _outgoingOpen, expanded =>
        {
            if (incoming)
            {
                _incomingOpen = expanded;
            }
            else
            {
                _outgoingOpen = expanded;
            }
        });

        /// <summary>Creates the first batch and a native action for additional links.</summary>
        StackPanel BuildRows()
        {
            var rows = new StackPanel { Spacing = 5 };
            if (links.Count == 0)
            {
                rows.Children.Add(Label(T("No links yet")));
                return rows;
            }
            const int batchSize = 40;
            var rendered = 0;
            var more = new Button { Content = T("Show more links") };
            more.Click += (_, _) => AppendBatch(moveFocus: true);
            AppendBatch(moveFocus: false);
            return rows;

            /// <summary>Appends the next batch and moves focus from the replaced footer button.</summary>
            void AppendBatch(bool moveFocus)
            {
                rows.Children.Remove(more);
                Button? first = null;
                var end = Math.Min(rendered + batchSize, links.Count);
                for (; rendered < end; rendered++)
                {
                    var row = LinkRow(links[rendered], incoming, request, createLinkMenu);
                    first ??= row;
                    rows.Children.Add(row);
                }
                if (rendered < links.Count)
                {
                    AutomationProperties.SetName(more, T("Show more links") + " · " + T("{0} of {1}", rendered, links.Count));
                    rows.Children.Add(more);
                }
                if (moveFocus)
                {
                    first?.Focus(FocusState.Programmatic);
                }
            }
        }
    }

    /// <summary>Builds one focusable link with title, destination and its native file actions.</summary>
    private Button LinkRow(MapInspectorLink link, bool incoming, Action<MapInspectorCommand> request,
        Func<MapInspectorLink, MenuFlyout?> createLinkMenu, bool center = false)
    {
        var action = center ? MapInspectorAction.FocusLink : MapInspectorAction.FollowLink;
        var text = new StackPanel { Spacing = 3 };
        text.Children.Add(_documents.InspectorTitle(link.Title));
        var reference = link.Path + (link.Anchor.Length > 0 ? "#" + link.Anchor : "");
        text.Children.Add(_documents.InspectorPath(reference));
        var content = new Grid { ColumnSpacing = 8 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition());
        var icon = new ContentControl
        {
            Content = LinkIcon(incoming),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            IsHitTestVisible = false,
            IsTabStop = false
        };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        _linkIcons.Add((icon, incoming));
        content.Children.Add(icon);
        Grid.SetColumn(text, 1);
        content.Children.Add(text);
        var row = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center
        };
        row.Click += (_, _) => request(new(action, link.Path, link.Anchor));
        var description = link.Available ? reference : reference + " · " + T("Missing document");
        AutomationProperties.SetName(row, link.Title + " · " + description);
        ToolTipService.SetToolTip(row, description);
        if (!link.Available)
        {
            text.Children.Add(Label(T("Missing document")));
            return row;
        }

        row.ContextRequested += (_, args) =>
        {
            if (createLinkMenu(link) is not { } menu)
            {
                return;
            }
            if (args.TryGetPosition(row, out var point))
            {
                menu.ShowAt(row, new FlyoutShowOptions { Position = point });
            }
            else
            {
                menu.ShowAt(row);
            }
            args.Handled = true;
        };
        return row;
    }

    /// <summary>Creates a decorative link icon colored consistently with its direction key.</summary>
    private FrameworkElement LinkIcon(bool incoming)
    {
        var icon = _createLinkIcon(incoming ? _incomingInk : _outgoingInk);
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        return icon;
    }

    /// <summary>Creates wrapping metadata text using shared typography.</summary>
    private static TextBlock Label(string text, string size = "UiTextSize14") => new()
    {
        Text = text,
        FontSize = WindowsThemeResources.Size(size),
        FontWeight = FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center
    };
}
