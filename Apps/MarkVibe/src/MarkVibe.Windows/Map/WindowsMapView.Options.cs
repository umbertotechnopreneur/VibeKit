/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; responsive native map settings and accessible action rows
 * Human guidance: follow the RetroTerminal and WaterRipple settings layout for map options
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

internal sealed partial class WindowsMapView
{
    private static readonly string[] AttentionModes = ["all", "attention", "missing", "isolated", "changed"];
    private readonly Grid _optionsPanel = new() { RowSpacing = 12 };
    private readonly List<Action> _optionTranslations = [];
    private readonly TextBlock _summary = Label("", "UiTextSize12");
    private readonly ComboBox _distance = new();
    private readonly ComboBox _attention = new();
    private readonly ComboBox _views = new();
    private readonly TextBox _viewName = new() { MaxLength = 64 };
    private readonly ToggleSwitch _depth = new();
    private readonly ToggleSwitch _advanced = new();
    private readonly ToggleSwitch _lens = new();
    private readonly ToggleSwitch _picking = new();
    private readonly Button _referenceButton = new();
    private readonly TextBlock _referenceCaption = Label("");
    private readonly StackPanel _trail = new();
    private Expander _trailSection = null!;
    private Button _restoreView = null!;
    private Button _deleteView = null!;
    private Button _saveLayout = null!;
    private Button _discardLayout = null!;

    /// <summary>Creates the map settings surface with a pinned heading and one vertically scrolling list.</summary>
    private Flyout BuildMapOptions()
    {
        var flyout = new Flyout
        {
            Content = _optionsPanel,
            FlyoutPresenterStyle = (Style)Application.Current.Resources["MapOptionsFlyoutPresenterStyle"]
        };
        flyout.Opening += (_, _) => SizeMapOptions();
        AutomationProperties.SetAutomationId(_optionsPanel, "MapOptionsPanel");

        _optionsPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _optionsPanel.RowDefinitions.Add(new RowDefinition());
        var captions = new StackPanel { Spacing = 3 };
        var title = Title("", "UiTextSize18");
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        captions.Children.Add(title);
        captions.Children.Add(_summary);
        var close = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = WindowsThemeResources.Size("UiIconSize12") },
            Style = (Style)Application.Current.Resources["FocusHeaderButtonStyle"],
            VerticalAlignment = VerticalAlignment.Top
        };
        AutomationProperties.SetAutomationId(close, "MapOptionsClose");
        close.Click += (_, _) => flyout.Hide();
        _optionsPanel.Children.Add(new WindowsPanelHeader
        {
            Heading = captions,
            DismissButton = close,
            ColumnGap = 12
        });
        _optionTranslations.Add(() =>
        {
            title.Text = T("Map options");
            AutomationProperties.SetName(_optionsPanel, title.Text);
            SetToolbarHint(close, T("Close"), "Close");
        });

        var groups = new StackPanel { Spacing = 4, Padding = new Thickness(4, 4, 4, 0) };
        var links = AddOptionGroup(groups, "Links", centerFields: true);
        AddOptionRow(links, "Distance", _distance, "MapDistance", "Focus on this page");
        AddOptionRow(links, "Attention highlights", _attention, "MapAttention");
        AddOptionRow(links, "Relation lens", _lens, "MapRelationLens");
        var documents = AddOptionGroup(groups, "Documents", centerFields: true);
        AddOptionRow(documents, "Show connection depth", _depth, "MapDepth");
        AddOptionRow(documents, "Advanced view", _advanced, "MapAdvanced", "Show file size, estimated tokens, characters and words");
        AddOptionRow(documents, "Select documents", _picking, "MapSelectDocuments", "Select documents. Ctrl-click cards or Shift-drag empty canvas.");
        StyleMapAction(_referenceButton, Symbol.Link, _referenceCaption);
        AutomationProperties.SetAutomationId(_referenceButton, "MapAiContext");
        _referenceButton.Click += (_, _) =>
        {
            if (_model is { SelectedPath.Length: > 0 } model)
            {
                ReferenceDocumentCommand(model.SelectedPath).Execute();
            }
        };
        documents.Children.Add(_referenceButton);

        AddViewOptions(groups);
        var layout = AddOptionGroup(groups, "Map arrangement");
        _saveLayout = AddMapAction(layout, ButtonFor("Save layout", () => WithModelAsync(model => SaveQuietlyAsync(model, force: true))),
            "MapSaveLayout", Symbol.Save);
        AddMapAction(layout, ButtonFor("Download layout", () => WithModelAsync(async model => { await SaveCopyAsync(model); })),
            "MapDownloadLayout", Symbol.Download);
        _discardLayout = AddMapAction(layout, ButtonFor("Discard changes", ReloadAsync), "MapDiscardLayout", Symbol.Cancel);
        AddMapAction(layout, ButtonFor("Reset all", ResetAsync), "MapResetLayout", Symbol.Refresh,
            "Restore default card positions, sizes, colors and icons. Your documents and saved viewpoints are kept.");
        var trailContent = AddOptionGroup(groups, "Recent pages", out _trailSection);
        trailContent.Children.Add(_trail);
        _trailSection.Visibility = Visibility.Collapsed;

        var scroll = new ScrollViewer
        {
            Content = groups,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        AutomationProperties.SetAutomationId(scroll, "MapOptionsScroll");
        Grid.SetRow(scroll, 1);
        _optionsPanel.Children.Add(scroll);

        _depth.Toggled += (_, _) => Change(model => model.SetDepth(_depth.IsOn));
        _advanced.Toggled += (_, _) => Change(model => model.SetAdvanced(_advanced.IsOn));
        _lens.Toggled += (_, _) => Change(model => model.SetLens(_lens.IsOn));
        _picking.Toggled += (_, _) => Change(model => model.SetPicking(_picking.IsOn));
        _distance.SelectionChanged += (_, _) =>
        {
            if (_distance.SelectedIndex >= 0)
            {
                Change(model => model.SetDistance(_distance.SelectedIndex));
            }
        };
        _attention.SelectionChanged += (_, _) =>
        {
            if (_attention.SelectedIndex >= 0)
            {
                Change(model => model.SetAttention(AttentionModes[_attention.SelectedIndex]));
            }
        };
        return flyout;
    }

    /// <summary>Connects saved camera positions to the same model commands as keyboard entry and map navigation.</summary>
    private void AddViewOptions(StackPanel groups)
    {
        var saved = AddOptionGroup(groups, "Saved views", centerFields: true);
        AddOptionRow(saved, "View name", _viewName, "MapViewName");
        AddMapAction(saved, ButtonFor("Save view", SaveCurrentView), "MapSaveView", Symbol.Save);
        _viewName.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                SaveCurrentView();
                args.Handled = true;
            }
        };
        AddOptionRow(saved, "Saved views", _views, "MapSavedViews");
        _restoreView = AddMapAction(saved, ButtonFor("Restore view", () =>
        {
            if (_views.SelectedItem is MapViewpoint view)
            {
                Change(model => _canvas.SetCamera(model.RestoreView(view)));
            }
        }), "MapRestoreView", Symbol.Go);
        _deleteView = AddMapAction(saved, ButtonFor("Delete saved view", () =>
        {
            if (_views.SelectedItem is MapViewpoint view)
            {
                Change(model => model.DeleteView(view));
            }
        }), "MapDeleteView", Symbol.Delete);
        _views.SelectionChanged += (_, _) => UpdateViewCommands();
        UpdateViewCommands();
    }

    /// <summary>Creates a translated option group and optionally centers its label and field columns.</summary>
    private StackPanel AddOptionGroup(Panel parent, string key, bool centerFields = false) =>
        AddOptionGroup(parent, key, out _, centerFields);

    /// <summary>Groups map options in a keyboard-accessible disclosure that occupies one row while closed.</summary>
    private StackPanel AddOptionGroup(Panel parent, string key, out Expander group, bool centerFields = false)
    {
        var caption = Title("", "UiTextSize14");
        var content = new StackPanel { Spacing = 4 };
        group = CreateMapExpander(caption);
        group.Content = centerFields ? WindowsSettingsFormRow.Center(content, preferredFieldWidth: 180) : content;
        group.MinHeight = 38;
        group.CornerRadius = new CornerRadius(6);
        _optionTranslations.Add(() => caption.Text = T(key));
        parent.Children.Add(group);
        return content;
    }

    /// <summary>Uses the shared compact field layout while preserving the map setting's secondary help.</summary>
    private void AddOptionRow(StackPanel parent, string label, Control editor, string id, string? help = null)
    {
        var captions = new StackPanel { Spacing = 2 };
        var caption = Label("");
        caption.TextAlignment = TextAlignment.Right;
        captions.Children.Add(caption);
        var hint = help == null ? null : Label("", "UiTextSize12");
        if (hint != null)
        {
            hint.TextAlignment = TextAlignment.Right;
            captions.Children.Add(hint);
        }
        editor.MinWidth = 0;
        if (editor is ToggleSwitch toggle)
        {
            toggle.OnContent = null;
            toggle.OffContent = null;
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
        }
        else
        {
            editor.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        if (editor is ComboBox choice)
        {
            choice.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            var template = ReferenceEquals(choice, _views) ? "MapOptionNameTemplate" : "MapOptionValueTemplate";
            choice.ItemTemplate = (DataTemplate)Application.Current.Resources[template];
        }
        AutomationProperties.SetAutomationId(editor, id);
        AutomationProperties.SetLabeledBy(editor, caption);
        _optionTranslations.Add(() =>
        {
            var localizedLabel = T(label);
            WindowsSettingsFormRow.SetCaption(caption, localizedLabel);
            if (hint != null && help != null)
            {
                hint.Text = T(help);
            }
            SetToolbarHint(editor, localizedLabel, help ?? label);
        });
        parent.Children.Add(WindowsSettingsFormRow.Create(captions, editor, compact: true));
    }

    /// <summary>Registers a translated command row and keeps the existing button's activation and error handling.</summary>
    private Button AddMapAction(StackPanel parent, Button command, string id, Symbol symbol, string? help = null)
    {
        var key = (string)command.Tag;
        var caption = Label("");
        StyleMapAction(command, symbol, caption);
        AutomationProperties.SetAutomationId(command, id);
        _optionTranslations.Add(() =>
        {
            caption.Text = T(key);
            SetToolbarHint(command, caption.Text, help ?? key);
        });
        parent.Children.Add(command);
        return command;
    }

    /// <summary>Uses a full-width native button with a wrapping caption and a secondary glyph.</summary>
    private static void StyleMapAction(Button command, Symbol symbol, TextBlock caption)
    {
        var content = new Grid { ColumnSpacing = 12 };
        content.ColumnDefinitions.Add(new ColumnDefinition());
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(caption);
        var icon = new SymbolIcon(symbol);
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        Grid.SetColumn(icon, 1);
        content.Children.Add(icon);
        command.Content = content;
        command.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        command.HorizontalAlignment = HorizontalAlignment.Stretch;
        command.Padding = new Thickness(8, 6, 8, 6);
        if (Application.Current.Resources.TryGetValue("SubtleButtonStyle", out var style) && style is Style actionStyle)
        {
            command.Style = actionStyle;
        }
    }

    /// <summary>Refreshes map options and all choice translations while the model update guard is active.</summary>
    private void LocalizeMapOptions()
    {
        foreach (var translate in _optionTranslations)
        {
            translate();
        }
        _distance.ItemsSource = new[] { T("All documents"), T("1 link away"), T("2 links away"), T("3 links away") };
        _attention.ItemsSource = new[] { T("Off"), T("Needs attention"), T("Missing links"), T("Isolated documents"), T("Changed this session") };
    }

    /// <summary>Sizes the popup inside the available viewport, including presenter padding and placement margins.</summary>
    private void SizeMapOptions()
    {
        _optionsPanel.Width = Math.Clamp(ActualWidth - 48, 0, 420);
        _optionsPanel.MaxHeight = Math.Clamp(ActualHeight - _chrome.ActualHeight - 56, 0, 550);
    }
}
