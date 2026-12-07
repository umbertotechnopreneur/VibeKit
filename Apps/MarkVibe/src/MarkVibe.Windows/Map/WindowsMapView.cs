/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; WinUI map toolbar, inspector and native graph interactions
 * Modified with AI: OpenAI Codex; separated the map inspector and shared its link colors with the map legend
 * Human guidance: retain the complete document navigation and layout tools in the main Windows application
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Windows.Devices.Input;
using Windows.Foundation;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Presents the Windows map model through native toolbars, controls and a Win2D drawing surface.</summary>
internal sealed partial class WindowsMapView : UserControl, IDisposable
{
    private readonly DesktopDialogService _dialogs;
    private readonly WindowsMapModelFactory _models;
    private readonly WindowsGraphCanvas _canvas = new();
    private readonly WindowsViewerZoomBar _zoomBar = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(16, 0, 16, 14),
        Visibility = Visibility.Collapsed
    };
    private (double Percentage, bool CanZoomOut, bool CanZoomIn, bool CanFit)? _shownZoom;
    private readonly bool _touchOnly = new TouchCapabilities().TouchPresent > 0 && new MouseCapabilities().MousePresent == 0;
    private readonly CommandBar _toolbar = new()
    {
        DefaultLabelPosition = CommandBarDefaultLabelPosition.Right,
        OverflowButtonVisibility = CommandBarOverflowButtonVisibility.Auto,
        IsDynamicOverflowEnabled = true,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalContentAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(Colors.Transparent),
        Padding = new Thickness(0)
    };
    private readonly AppBarButton _fitButton = new() { Icon = new SymbolIcon(Symbol.FullScreen), DynamicOverflowOrder = 4 };
    private readonly AppBarButton _arrangeButton = new() { Icon = new SymbolIcon(Symbol.Sort), DynamicOverflowOrder = 2 };
    private readonly AppBarButton _optionsButton = new() { Icon = new SymbolIcon(Symbol.Setting), DynamicOverflowOrder = 1 };
    private readonly AppBarToggleButton _inspectorToggle = new() { Icon = new FontIcon { Glyph = "\uE946" }, DynamicOverflowOrder = 3 };
    private readonly StackPanel _legend = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 14,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false
    };
    private readonly TextBlock _incomingCaption = new() { FontSize = WindowsThemeResources.Size("UiTextSize12") };
    private readonly TextBlock _outgoingCaption = new() { FontSize = WindowsThemeResources.Size("UiTextSize12") };
    private readonly SolidColorBrush _incomingInk = new();
    private readonly SolidColorBrush _outgoingInk = new();
    private bool _highContrast;
    private readonly NativeWrapPanel _arrangements = new() { Spacing = 6 };
    private readonly StackPanel _picked = new() { Orientation = Orientation.Horizontal, Spacing = 5 };
    private readonly ScrollViewer _pickedScroll;
    private readonly WindowsMapInspector _inspector = new(ink => CardIcon(MapLayoutCodec.DefaultIcon, ink));
    private readonly Border _chrome = new()
    {
        Padding = new Thickness(12, 2, 12, 2),
        Margin = new Thickness(12, 12, 12, 0),
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Top
    };
    private readonly HashSet<string> _referencePaths = new(StringComparer.Ordinal);
    private readonly WindowsMapDocumentPresentation _documentPresentation = new();
    private readonly AutoSuggestBox _search = new() { Width = 220, TextMemberPath = "Title", QueryIcon = new SymbolIcon(Symbol.Find) };
    private readonly TextBlock _searchFeedback = new() { Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly ToggleButton _folders = new() { Content = "Folders" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ListView _compact = new() { IsItemClickEnabled = true, Visibility = Visibility.Collapsed };
    private readonly Border _comparison = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(10), Padding = new Thickness(12), CornerRadius = new CornerRadius(8) };
    private readonly StackPanel _comparisonDocuments = new()
    {
        Orientation = Orientation.Horizontal,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        Spacing = 12
    };
    private readonly ScrollViewer _comparisonScroll = new()
    {
        HorizontalScrollMode = ScrollMode.Enabled,
        VerticalScrollMode = ScrollMode.Enabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        ZoomMode = ZoomMode.Enabled,
        MinZoomFactor = .1f,
        MaxZoomFactor = 4
    };
    private readonly WindowsViewerZoomBar _comparisonZoomBar = new() { Margin = new Thickness(0, 0, 0, 4) };
    private readonly TextBlock _comparisonTitle = Title("");
    private Button? _comparisonClose;
    private CancellationTokenSource? _comparisonRead;
    private IReadOnlyList<MapExplorationDocument> _displayedComparison = [];
    private IReadOnlyList<MapExplorationDocument> _displayedPicked = [];
    private IReadOnlyList<MapExplorationDocument> _displayedTrail = [];
    private readonly ColumnDefinition _inspectorColumn = new() { Width = new GridLength(292) };
    private readonly Thumb _split = new()
    {
        Style = (Style)Application.Current.Resources["PaneResizeGripStyle"],
        HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(-3, 0, 0, 0)
    };
    private readonly ScrollViewer _inspectorScroll;
    private CancellationToken _workspaceLifetime;
    private WindowsMapModel? _model;
    private bool _refreshing;
    private bool _reloading;
    private bool _details;
    private bool _compactDetails;
    private bool _acrylic;
    private string _graphFont = "system";
    private WindowsMapPalette _palette = WindowsMapPalette.Dark;
    private double _inspectorWidth = 292;
    private int _loadGeneration;
    private MapSnapshot? _inspectorSnapshot;
    private (string? Path, string? Color, string? Icon, bool Advanced, MapAtlasSettings? Atlas) _inspectorPresentation;

    public event Action<string, string>? OpenDocument;
    public event Action<string, string>? PreviewDocument;
    public Func<FileMenuTarget, IReadOnlyList<DocumentMenuItem>>? FileActions { get; set; }
    public Func<FileMenuTarget, MenuFlyout?>? CreateLinkMenu { get; set; }
    public event Action<FileMenuTarget, string>? FileActionRequested;
    public event Action<string>? DocumentSelected;
    public event Action<IReadOnlyList<string>>? AddToAiContext;
    public event Action<string>? ToggleAiContext;
    public event Action<string>? StatusChanged;
    public event Action<double>? InspectorWidthChanged;
    public Func<bool>? IsPreviewOpen { get; set; }

    /// <summary>Reads the effective document revision through the owning workspace.</summary>
    public Func<string, CancellationToken, Task<MarkdownModel>>? ReadComparisonDocument { get; set; }

    /// <summary>Reports the space occupied by the visible graph commands.</summary>
    public double PreviewTop => _chrome.Visibility == Visibility.Visible
        ? _chrome.ActualHeight + _chrome.Margin.Top + _chrome.Margin.Bottom : 0;

    /// <summary>Creates native map chrome and routes every graph gesture to an application model command.</summary>
    public WindowsMapView(DesktopDialogService dialogs, WindowsMapModelFactory models)
    {
        _dialogs = dialogs;
        _models = models;
        var root = new Grid();
        var chrome = new StackPanel { Spacing = 3 };
        chrome.Children.Add(_toolbar);
        chrome.Children.Add(_searchFeedback);
        _pickedScroll = ScrollRow(_picked);
        _pickedScroll.Visibility = Visibility.Collapsed;
        chrome.Children.Add(_pickedScroll);
        chrome.Children.Add(_status);
        _status.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _chrome.Child = chrome;
        WindowsViewerGlass.Attach(_chrome, _canvas, _compact);
        _chrome.Loaded += (_, _) => UpdateChromeInset();
        _chrome.SizeChanged += (_, _) => UpdateChromeInset();

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(_inspectorColumn);
        body.Children.Add(_canvas);
        body.Children.Add(_compact);
        BuildComparison();
        WindowsViewerGlass.Attach(_comparison, _canvas, _compact);
        body.Children.Add(_comparison);
        Grid.SetColumn(_split, 1);
        AutomationProperties.SetAutomationId(_split, "MapInspectorGrip");
        AutomationProperties.SetName(_split, "Resize map inspector");
        WindowsPaneResizeBehavior.Attach(_split, 20, PreviewInspectorResize,
            _ => InspectorWidthChanged?.Invoke(_inspectorWidth),
            change =>
            {
                PreviewInspectorResize(change);
                InspectorWidthChanged?.Invoke(_inspectorWidth);
            });
        _inspectorScroll = new ScrollViewer
        {
            Content = _inspector,
            Visibility = Visibility.Collapsed,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        _inspectorScroll.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Escape && _compact.Visibility == Visibility.Visible && _compactDetails)
            {
                HideCompactInspector();
                _inspectorToggle.Focus(FocusState.Keyboard);
                args.Handled = true;
            }
        };
        Grid.SetColumn(_inspectorScroll, 1);
        body.Children.Add(_inspectorScroll);
        body.Children.Add(_chrome);
        body.Children.Add(_legend);
        body.Children.Add(_split);
        body.Children.Add(_zoomBar);
        _zoomBar.AddShadowReceiver(_canvas);
        _zoomBar.ZoomOutRequested += () => _canvas.StepZoom(zoomIn: false);
        _zoomBar.ZoomInRequested += () => _canvas.StepZoom(zoomIn: true);
        _zoomBar.FitHorizontalRequested += _canvas.FitHorizontal;
        _zoomBar.FitVerticalRequested += _canvas.FitVertical;
        _zoomBar.Loaded += (_, _) => UpdateZoomBarArea();
        _zoomBar.LayoutUpdated += (_, _) => UpdateZoomBarArea();
        root.Children.Add(body);
        Content = root;
        SizeChanged += (_, _) => UpdateViewport();
        _canvas.SizeChanged += (_, args) =>
        {
            UpdateZoomBarArea();
            UpdateZoomBar();
            if (_details && args.NewSize.Width < args.PreviousSize.Width && _canvas.Visibility == Visibility.Visible)
            {
                _canvas.KeepSelectionVisible(args.PreviousSize, args.NewSize);
            }
        };
        Unloaded += (_, _) => SuspendInteractions();
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
        {
            if (Visibility == Visibility.Collapsed)
            {
                SuspendInteractions();
            }
        });
        ConfigureCompactList();

        BuildToolbar();
        SetAppearance(ActualTheme == ElementTheme.Dark, acrylic: false);
        ApplyLanguage();
        UiStrings.Changed += ApplyLanguage;
        _canvas.Selected += path => Select(path, false);
        _canvas.Opened += path => OpenDocumentCommand(path).Execute();
        _canvas.PreviewLink += edge => ReadHereCommand(edge.Target, edge.Anchor).Execute();
        _canvas.ReadHere += path => ReadHereCommand(path).Execute();
        _canvas.Moved += (path, x, y) => Change(model => model.Move(path, x, y));
        _canvas.Resized += (path, width, height) => Change(model => model.Resize(path, width, height));
        _canvas.Picked += path => Change(model => model.TogglePick(path));
        _canvas.RectanglePicked += (paths, append) => Change(model => model.Pick(paths, append));
        _canvas.FolderToggled += path => Change(model => model.ToggleFolder(path));
        _canvas.ContextMenu += ShowCardMenu;
        _canvas.ViewportDrawn += () =>
        {
            UpdateZoomBar();
            PreviewPlacementChanged?.Invoke();
        };

        /// <summary>Previews the inspector width as its leading edge moves.</summary>
        void PreviewInspectorResize(double horizontalChange) => RestoreInspectorWidth(_inspectorWidth - horizontalChange);
    }

    /// <summary>Restores the shell model's preferred inspector width within schema limits.</summary>
    public void RestoreInspectorWidth(double width)
    {
        _inspectorWidth = double.IsFinite(width) ? Math.Clamp(width, 220, 600) : 292;
        UpdateViewport();
    }

    /// <summary>Refreshes reference membership only when the authoritative workspace collection changes.</summary>
    public void SetReferencePaths(IReadOnlyList<string> paths)
    {
        if (_referencePaths.SetEquals(paths))
        {
            return;
        }
        _referencePaths.Clear();
        _referencePaths.UnionWith(paths);
        _canvas.SetReferencePaths(paths);
        _inspectorSnapshot = null;
        RenderModel();
    }

    /// <summary>Loads the workspace layout after the shell has a complete catalog inventory.</summary>
    public async Task LoadAsync(WorkspaceInfo workspace, DocumentCatalog catalog, string? selectedPath,
        IReadOnlyList<string> visitedPaths, CancellationToken token)
    {
        if (_model?.IsCurrent(workspace, catalog) == true)
        {
            Refresh(selectedPath);
            return;
        }
        var generation = ++_loadGeneration;
        var model = _models.Create(workspace, catalog);
        model.SetDepth(_depth.IsOn);
        model.SetAdvanced(_advanced.IsOn);
        model.SeedTrail(visitedPaths);
        await model.ReloadAsync(selectedPath, token);
        token.ThrowIfCancellationRequested();
        if (_loadGeneration != generation)
        {
            return;
        }
        _workspaceLifetime = token;
        _model = model;
        _inspectorSnapshot = null;
        _inspector.ResetSections();
        ClearSearch();
        RenderModel();
        UpdateZoomBar();
        _canvas.Fit();
        _canvas.AnimateEntrance();
        await SaveQuietlyAsync(model);
    }

    /// <summary>Refreshes map metadata or records a successfully opened document without reading source from the view.</summary>
    public void Refresh(string? selectedPath)
    {
        if (_model != null)
        {
            Change(current => current.Refresh(selectedPath));
        }
    }

    /// <summary>Detaches a workspace after the shell has resolved outstanding map edits.</summary>
    public void Clear()
    {
        SuspendInteractions();
        _referencePaths.Clear();
        _canvas.SetReferencePaths([]);
        _loadGeneration++;
        _model = null;
        UpdateLegendVisibility();
        _canvas.Clear();
        UpdateZoomBar();
        _compact.ItemsSource = null;
        _inspector.Clear();
        _inspectorSnapshot = null;
        _inspectorPresentation = default;
        _picked.Children.Clear();
        _trail.Children.Clear();
        _pickedScroll.Visibility = _trailSection.Visibility = Visibility.Collapsed;
        _comparison.Visibility = Visibility.Collapsed;
        _comparisonRead?.Cancel();
        _comparisonDocuments.Children.Clear();
        _chrome.Visibility = Visibility.Visible;
        _displayedComparison = _displayedPicked = _displayedTrail = [];
        ClearSearch();
        PresentStatus("");
        _summary.Text = "";
    }

    /// <summary>Flushes pending edits and gives the owner an explicit way to keep or discard unpublished layout changes.</summary>
    public async Task<bool> ConfirmLeaveAsync(CancellationToken token)
    {
        if (_model is not { } model)
        {
            return true;
        }
        await model.SaveAsync(token);
        if (!model.Dirty)
        {
            return true;
        }
        var request = new DesktopDialogRequest(DesktopDialogKind.UnsavedMapLayout, T("Unsaved map layout"),
            T("Save a separate copy or explicitly discard your layout changes before leaving this workspace."),
            T("Save a copy…"), T("Discard"), T("Stay here"));
        var choice = await WindowsDialogs.ShowChoiceAsync(_dialogs, XamlRoot, request, token);
        return _model == model && (choice == ContentDialogResult.Secondary ||
            choice == ContentDialogResult.Primary && await SaveCopyAsync(model));
    }

    /// <summary>Populates native arrangement, exploration, search and viewpoint controls in keyboard order.</summary>
    private void BuildToolbar()
    {
        _toolbar.Content = _search;
        _search.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(_toolbar, "MapToolbar");
        AutomationProperties.SetAutomationId(_search, "MapSearch");
        AutomationProperties.SetAutomationId(_fitButton, "Fit");
        AutomationProperties.SetAutomationId(_arrangeButton, "MapArrange");
        AutomationProperties.SetAutomationId(_optionsButton, "MapOptions");
        AutomationProperties.SetAutomationId(_inspectorToggle, "MapDetails");
        AutomationProperties.SetAutomationId(_legend, "MapRelationLegend");
        _toolbar.PrimaryCommands.Add(_fitButton);
        _toolbar.PrimaryCommands.Add(_arrangeButton);
        _toolbar.PrimaryCommands.Add(_optionsButton);
        _toolbar.PrimaryCommands.Add(_inspectorToggle);
        _fitButton.Click += (_, _) => _canvas.Fit();
        _arrangeButton.Flyout = MapMenu(_arrangements);
        _optionsButton.Flyout = BuildMapOptions();
        WindowsPaperSurface.AttachFlyout(_arrangeButton.Flyout);
        WindowsPaperSurface.AttachFlyout(_optionsButton.Flyout);
        _inspectorToggle.Checked += (_, _) => SetInspectorOpen(open: true);
        _inspectorToggle.Unchecked += (_, _) => SetInspectorOpen(open: false);
        _legend.Children.Add(CreateLegendKey(_incomingCaption, _incomingInk, incoming: true));
        _legend.Children.Add(CreateLegendKey(_outgoingCaption, _outgoingInk, incoming: false));

        foreach (var preset in new[] { "Star", "Circle", "Grid", "Tree" })
        {
            _arrangements.Children.Add(ButtonFor(preset, () => Arrange(preset.ToLowerInvariant())));
        }
        _arrangements.Children.Add(_folders);
        _folders.Click += (_, _) => Arrange("folders");
        _search.ItemTemplate = _documentPresentation.SuggestionTemplate;
        _search.TextChanged += (_, args) =>
        {
            if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
            {
                return;
            }
            var query = _search.Text.Trim();
            var results = _model?.Search(query) ?? [];
            _search.ItemsSource = results;
            _searchFeedback.Visibility = query.Length > 0 && results.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        _search.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Escape && _search.Text.Length > 0)
            {
                ClearSearch();
                args.Handled = true;
            }
        };
        _search.QuerySubmitted += (_, args) =>
        {
            var card = args.ChosenSuggestion as DocumentCard ?? _model?.Search(args.QueryText).FirstOrDefault();
            if (card != null)
            {
                _searchFeedback.Visibility = Visibility.Collapsed;
                Select(card.Path, true);
            }
            else if (!string.IsNullOrWhiteSpace(args.QueryText))
            {
                _searchFeedback.Visibility = Visibility.Visible;
            }
        };

    }

    /// <summary>Applies an arrangement and animates the measured viewport into the resulting layout.</summary>
    private void Arrange(string preset)
    {
        Change(model => model.Arrange(preset), animateArrangement: true);
        _canvas.Fit();
        _canvas.AnimateEntrance();
    }

    /// <summary>Clears the query and its feedback without changing the selected page.</summary>
    private void ClearSearch()
    {
        _search.Text = "";
        _search.ItemsSource = null;
        _search.IsSuggestionListOpen = false;
        _searchFeedback.Visibility = Visibility.Collapsed;
    }

    /// <summary>Disables viewpoint actions when they have no target.</summary>
    private void UpdateViewCommands()
    {
        _restoreView.IsEnabled = _views.SelectedItem is MapViewpoint;
        _deleteView.IsEnabled = _restoreView.IsEnabled;
    }

    /// <summary>Applies the inspector state from native pointer, keyboard or automation toggles.</summary>
    private void SetInspectorOpen(bool open)
    {
        var compact = _compact.Visibility == Visibility.Visible;
        if (open == (compact ? _compactDetails : _details))
        {
            return;
        }
        if (compact)
        {
            _compactDetails = open;
        }
        else
        {
            _details = open;
        }
        UpdateViewport();
    }

    /// <summary>Clears the compact inspector overlay so the inline reader can take its place.</summary>
    public void HideCompactInspector()
    {
        if (_compactDetails)
        {
            _compactDetails = false;
            UpdateViewport();
        }
    }

    /// <summary>Updates native labels from the shared language catalog while leaving document titles literal.</summary>
    private void ApplyLanguage()
    {
        _refreshing = true;
        _inspectorSnapshot = null;
        _displayedComparison = _displayedPicked = _displayedTrail = [];
        try
        {
            foreach (var button in _arrangements.Children.OfType<Button>())
            {
                if (button.Tag is string label)
                {
                    if (button.Content is string)
                    {
                        button.Content = T(label);
                    }
                    SetCommandHint(button, CommandHint(label));
                }
            }
            _search.PlaceholderText = T("Find a document");
            _comparisonTitle.Text = T("Compare documents");
            if (_comparisonClose != null)
            {
                SetToolbarHint(_comparisonClose, T("Close"), "Close");
            }
            AutomationProperties.SetName(_toolbar, T("Map toolbar"));
            _fitButton.Label = T("Fit map");
            _arrangeButton.Label = T("Arrange");
            _optionsButton.Label = T("Map options");
            _inspectorToggle.Label = T("Details");
            SetToolbarHint(_fitButton, _fitButton.Label, "Fit document map");
            SetToolbarHint(_arrangeButton, _arrangeButton.Label, "Map arrangement");
            SetToolbarHint(_optionsButton, _optionsButton.Label, "Map options");
            SetToolbarHint(_inspectorToggle, _inspectorToggle.Label, "Document preview");
            _incomingCaption.Text = T("Incoming");
            _outgoingCaption.Text = T("Outgoing");
            _searchFeedback.Text = T("No matching documents");
            AutomationProperties.SetName(_split, T("Resize document preview"));
            _folders.Content = T("Folders");
            SetCommandHint(_folders, "Group by folder");
            SetCommandHint(_split, "Resize document preview");
            SetToolbarHint(_search, _search.PlaceholderText, "Find a document");
            LocalizeMapOptions();
        }
        finally
        {
            _refreshing = false;
        }
        RenderModel();
    }

    /// <summary>Updates one document selection and optionally reveals and navigates its camera location.</summary>
    private void Select(string path, bool center)
    {
        DocumentSelected?.Invoke(path);
        Change(model => model.Select(path, center));
        if (center)
        {
            if (_compact.Visibility == Visibility.Visible && _model?.Document(path) is { } card)
            {
                _compact.ScrollIntoView(card);
            }
            else
            {
                _canvas.Center(path);
            }
        }
    }

    /// <summary>Invokes a managed edit and refreshes the view from the accepted model snapshot.</summary>
    private async void Change(Action<WindowsMapModel> command, bool animateArrangement = false)
    {
        if (_refreshing || _reloading || _model is not { } model)
        {
            return;
        }
        try
        {
            command(model);
            RenderModel(animateArrangement);
            await SaveQuietlyAsync(model);
        }
        catch (Exception error) when (error is WorkspaceException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            PresentStatus(error.Message);
            _canvas.Show(model);
        }
    }

    /// <summary>Updates local controls, the inspector and graph from the current intermediate data model.</summary>
    private void RenderModel(bool animateArrangement = false)
    {
        if (_model is not { } model)
        {
            return;
        }
        _refreshing = true;
        try
        {
            var stats = model.Exploration;
            _depth.IsOn = model.Depth;
            _advanced.IsOn = model.Advanced;
            _lens.IsOn = stats.LensEnabled;
            UpdateLegendVisibility();
            _picking.IsOn = stats.SelectionEnabled;
            _folders.IsChecked = model.Atlas.FolderGroups;
            var referenceLabel = ReferenceLabel(model.SelectedPath);
            _referenceCaption.Text = T(referenceLabel);
            _referenceButton.IsEnabled = model.SelectedPath.Length > 0;
            SetToolbarHint(_referenceButton, T(referenceLabel), referenceLabel);
            _distance.SelectedIndex = model.Atlas.FocusDepth;
            _attention.SelectedIndex = Math.Max(0, Array.IndexOf(AttentionModes, stats.AttentionMode));
            var views = model.Atlas.Views ?? [];
            if (!ReferenceEquals(_views.ItemsSource, views))
            {
                var selectedView = (_views.SelectedItem as MapViewpoint)?.Name;
                _views.ItemsSource = views;
                _views.SelectedItem = views.FirstOrDefault(view => view.Name == selectedView) ?? views.FirstOrDefault();
                _views.IsEnabled = views.Count > 0;
                UpdateViewCommands();
            }
            var snapshot = model.Snapshot;
            var culture = System.Globalization.CultureInfo.GetCultureInfo(UiStrings.Language);
            _summary.Text = T("{0} of {1} documents · {2} links", snapshot.Nodes.Count.ToString("N0", culture),
                snapshot.TotalDocuments.ToString("N0", culture), snapshot.Edges.Count.ToString("N0", culture)) +
                (stats.IndexComplete ? "" : " · " + T("Index incomplete")) +
                (stats.AttentionMode == "all" ? "" : " · " + T("{0} flagged", stats.AttentionCount.ToString("N0", culture)));
            if (!ReferenceEquals(_compact.ItemsSource, model.Cards))
            {
                _compact.ItemsSource = model.Cards;
            }
            _compact.SelectedItem = model.Document(model.SelectedPath);
            _canvas.Show(model, animateArrangement);
            RenderShelves(stats);
            RenderComparison(stats);
            UpdateInspector(model);
            PresentStatus(model.Message);
            UpdateLayoutCommands(model);
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>Shows selected and recently visited documents without changing catalog or visit history.</summary>
    private void RenderShelves(MapExplorationSnapshot stats)
    {
        if (!stats.Picked.SequenceEqual(_displayedPicked))
        {
            _displayedPicked = stats.Picked;
            _picked.Children.Clear();
            _pickedScroll.Visibility = stats.Picked.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (stats.Picked.Count > 0)
            {
                _picked.Children.Add(Label(T("{0} selected", stats.Picked.Count)));
                foreach (var document in stats.Picked)
                {
                    var open = ButtonFor(document.Title, () => Select(document.Path, true), localized: false);
                    var remove = ButtonFor("×", () => Change(model => model.TogglePick(document.Path)), "Remove " + document.Title);
                    _picked.Children.Add(new WindowsRemovableDocumentRow(open, remove, spacing: 5));
                }
                _picked.Children.Add(ButtonFor("Clear", () => Change(model => model.Pick([], false))));
                if (stats.Picked.Count >= 2)
                {
                    _picked.Children.Add(ButtonFor("Compare documents", () => Change(model => model.SetCompare(true))));
                }
                _picked.Children.Add(ButtonFor("Add to AI context", () => AddToAiContext?.Invoke(stats.Picked.Select(document => document.Path).ToArray())));
            }
        }

        if (stats.Trail.SequenceEqual(_displayedTrail))
        {
            return;
        }
        _displayedTrail = stats.Trail;
        _trail.Children.Clear();
        _trailSection.Visibility = stats.Trail.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var document in stats.Trail)
        {
            var command = ButtonFor(document.Title, () => Select(document.Path, true), localized: false);
            StyleMapAction(command, Symbol.Document, Label(document.Title));
            AutomationProperties.SetName(command, document.Title);
            ToolTipService.SetToolTip(command, document.Path);
            _trail.Children.Add(command);
        }
    }

    /// <summary>Refreshes the visible inspector only when its data or presentation changed.</summary>
    private void UpdateInspector(WindowsMapModel model)
    {
        if (_inspectorScroll.Visibility != Visibility.Visible)
        {
            return;
        }
        var cardStyle = model.Layout.Nodes.GetValueOrDefault(model.SelectedPath);
        var presentation = (model.SelectedPath, cardStyle?.Color, cardStyle?.Icon, model.Advanced, model.Layout.Atlas);
        if (!ReferenceEquals(_inspectorSnapshot, model.Snapshot) || _inspectorPresentation != presentation)
        {
            _inspector.Show(CreateInspectorSnapshot(model), command => ExecuteInspectorCommand(model, command),
                link => CreateInspectorLinkMenu(model, link));
            _inspectorSnapshot = model.Snapshot;
            _inspectorPresentation = presentation;
        }
    }

    /// <summary>Projects the current card and resolved relationships for the inspector without exposing the map model.</summary>
    private MapInspectorSnapshot? CreateInspectorSnapshot(WindowsMapModel model)
    {
        if (model.Document(model.SelectedPath) is not { } card)
        {
            return null;
        }

        var map = model.Snapshot;
        var atlas = model.Atlas;
        var relations = model.DocumentRelations(card.Path);
        var incoming = relations.Incoming.Select(document => new MapInspectorLink(document.Title, document.Path, "", true)).ToArray();
        var outgoing = relations.Outgoing.Select(link => ResolveLink(link.Path, link.Anchor, Path.GetFileName(link.Path))).ToArray();
        var route = (map.Route ?? []).Select(path => ResolveLink(path, "", path)).ToArray();
        IReadOnlyList<MapInspectorFolder> folders = atlas.FolderGroups && map.Folders != null
            ? map.Folders.Select(folder => new MapInspectorFolder(folder,
                atlas.CollapsedFolders?.Contains(folder.Path, StringComparer.Ordinal) == true)).ToArray()
            : [];
        return new MapInspectorSnapshot(card, model.Advanced ? WindowsGraphCanvas.Statistics(card.Statistics) : null,
            incoming, outgoing, route, model.RouteStart, map.RouteMessage, ReferenceLabel(card.Path), folders);

        /// <summary>Provides catalog titles and missing-target state for a captured link or route step.</summary>
        MapInspectorLink ResolveLink(string path, string anchor, string fallbackTitle)
        {
            var document = model.Document(path);
            return new MapInspectorLink(document?.Title ?? fallbackTitle, path, anchor, document != null);
        }
    }

    /// <summary>Routes inspector intents through the current model and existing map and reader commands.</summary>
    private void ExecuteInspectorCommand(WindowsMapModel model, MapInspectorCommand command)
    {
        if (!ReferenceEquals(_model, model))
        {
            return;
        }

        switch (command.Action)
        {
            case MapInspectorAction.OpenDocument:
                OpenDocumentCommand(command.Path).Execute();
                break;
            case MapInspectorAction.ReadHere:
                ReadHereCommand(command.Path).Execute();
                break;
            case MapInspectorAction.FollowLink:
            case MapInspectorAction.FocusLink:
                if (model.Document(command.Path) == null)
                {
                    PresentStatus(T("Missing document") + " · " + command.Path);
                }
                else if (command.Action == MapInspectorAction.FocusLink)
                {
                    FocusDocumentCommand(command.Path).Execute();
                }
                else
                {
                    OpenFromInspector(command.Path, command.Anchor);
                }
                break;
            case MapInspectorAction.StartRoute:
                Change(state => state.StartRoute());
                break;
            case MapInspectorAction.FinishRoute:
                Change(state => state.FinishRoute());
                break;
            case MapInspectorAction.ClearRoute:
                Change(state => state.ClearRoute());
                break;
            case MapInspectorAction.CustomizeCard:
                ShowCardMenu(command.Path, _inspectorScroll);
                break;
            case MapInspectorAction.ToggleReference:
                ReferenceDocumentCommand(command.Path).Execute();
                break;
            case MapInspectorAction.ToggleFolder:
                Change(state => state.ToggleFolder(command.Path));
                break;
        }
    }

    /// <summary>Creates the existing file menu and map commands for a link in the captured workspace.</summary>
    private MenuFlyout? CreateInspectorLinkMenu(WindowsMapModel model, MapInspectorLink link)
    {
        if (!ReferenceEquals(_model, model) || CreateLinkMenu?.Invoke(new FileMenuTarget(model.WorkspaceId, link.Path, link.Title)) is not { } menu)
        {
            return null;
        }

        menu.Items.Insert(0, MenuItem(FocusDocumentCommand(link.Path)));
        menu.Items.Insert(0, MenuItem(OpenDocumentCommand(link.Path, link.Anchor)));
        menu.Items.Insert(0, MenuItem(ReadHereCommand(link.Path, link.Anchor)));
        return menu;
    }

    /// <summary>Stretches a native map disclosure and its content while letting each caller provide the heading.</summary>
    private static Expander CreateMapExpander(FrameworkElement heading) => new()
    {
        Header = heading,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };

    /// <summary>Follows inspector links in the open preview, or opens the normal reader if that preview is closed.</summary>
    private void OpenFromInspector(string path, string anchor)
    {
        var command = IsPreviewOpen?.Invoke() == true ? ReadHereCommand(path, anchor) : OpenDocumentCommand(path, anchor);
        command.Execute();
    }

    /// <summary>Hosts the native comparison beside the graph's existing navigation and shelves.</summary>
    private void BuildComparison()
    {
        var panel = new Grid { RowSpacing = 8 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition());
        _comparisonTitle.FontSize = WindowsThemeResources.Size("UiTextSize21");
        _comparisonTitle.FontWeight = FontWeights.SemiBold;
        AutomationProperties.SetHeadingLevel(_comparisonTitle, AutomationHeadingLevel.Level1);
        _comparisonClose = ButtonFor("×", () => Change(model => model.SetCompare(false)), T("Close"), localized: false);
        panel.Children.Add(new WindowsPanelHeader
        {
            Heading = _comparisonTitle,
            DismissButton = _comparisonClose,
            ColumnGap = 8
        });
        _comparisonScroll.Content = _comparisonDocuments;
        _comparisonScroll.ViewChanged += (_, _) => UpdateComparisonZoom();
        _comparisonScroll.SizeChanged += (_, _) => SizeComparisonCards();
        _comparisonDocuments.SizeChanged += (_, _) => UpdateComparisonZoom();
        var viewer = new Grid();
        viewer.Children.Add(_comparisonScroll);
        viewer.Children.Add(_comparisonZoomBar);
        _comparisonZoomBar.AddShadowReceiver(_comparisonScroll);
        _comparisonZoomBar.ZoomOutRequested += () => StepComparisonZoom(1 / 1.25f);
        _comparisonZoomBar.ZoomInRequested += () => StepComparisonZoom(1.25f);
        _comparisonZoomBar.FitHorizontalRequested += () => FitComparison(horizontal: true);
        _comparisonZoomBar.FitVerticalRequested += () => FitComparison(horizontal: false);
        Grid.SetRow(viewer, 1);
        panel.Children.Add(viewer);
        _comparison.Child = panel;
        _comparison.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Escape)
            {
                Change(model => model.SetCompare(false));
                args.Handled = true;
            }
        };
    }

    /// <summary>Displays scrollable comparison cards while loading their current document sections.</summary>
    private void RenderComparison(MapExplorationSnapshot stats)
    {
        var wasOpen = _comparison.Visibility == Visibility.Visible;
        _comparison.Visibility = stats.CompareOpen ? Visibility.Visible : Visibility.Collapsed;
        _chrome.Visibility = stats.CompareOpen ? Visibility.Collapsed : Visibility.Visible;
        if (wasOpen != stats.CompareOpen)
        {
            UpdateChromeInset();
            UpdateLegendVisibility();
        }
        UpdateZoomBar();
        if (!stats.CompareOpen)
        {
            if (wasOpen)
            {
                _comparisonRead?.Cancel();
                _comparisonDocuments.Children.Clear();
            }
            return;
        }
        if (wasOpen && stats.Picked.SequenceEqual(_displayedComparison))
        {
            return;
        }

        _comparisonRead?.Cancel();
        _displayedComparison = stats.Picked;
        _comparisonDocuments.Children.Clear();
        var previews = new List<ComparisonCard>();
        foreach (var document in stats.Picked)
        {
            var command = OpenDocumentCommand(document.Path);
            var open = ButtonFor(command.LabelKey, command.Execute);
            var card = new ComparisonCard(document, ComparisonBrush(_palette.CardBackground), open);
            previews.Add(card);
            _comparisonDocuments.Children.Add(card);
        }
        SizeComparisonCards();
        if (!wasOpen)
        {
            _comparisonClose?.Focus(FocusState.Programmatic);
        }
        if (ReadComparisonDocument is { } read)
        {
            _ = LoadComparisonAsync(previews, read);
        }
    }

    /// <summary>Uses an opaque readable comparison surface in the active map or Windows contrast palette.</summary>
    private SolidColorBrush ComparisonBrush(Color color)
    {
        if (_highContrast)
        {
            var systemColors = new global::Windows.UI.ViewManagement.UISettings();
            color = systemColors.GetColorValue(global::Windows.UI.ViewManagement.UIColorType.Background);
        }
        return new SolidColorBrush(color);
    }

    /// <summary>Sizes two cards to the visible comparison area and leaves additional selections reachable by scrolling.</summary>
    private void SizeComparisonCards()
    {
        var width = Math.Clamp((_comparisonScroll.ActualWidth - _comparisonDocuments.Spacing - 4) / 2, 255, 620);
        var height = Math.Clamp(_comparisonScroll.ActualHeight - 5, 230, 730);
        foreach (var card in _comparisonDocuments.Children.OfType<ComparisonCard>())
        {
            card.Width = width;
            card.Height = height;
        }
        UpdateComparisonZoom();
    }

    /// <summary>Loads a bounded set of catalog document sections without starting another renderer for each card.</summary>
    private async Task LoadComparisonAsync(IReadOnlyList<ComparisonCard> previews,
        Func<string, CancellationToken, Task<MarkdownModel>> read)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_workspaceLifetime);
        _comparisonRead = request;
        try
        {
            foreach (var card in previews)
            {
                request.Token.ThrowIfCancellationRequested();
                try
                {
                    var document = await read(card.DocumentPath, request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    card.ShowPreview(document);
                }
                catch (Exception error) when (error is WorkspaceException or IOException or UnauthorizedAccessException)
                {
                    // The available catalog introduction remains readable if a local file cannot be opened.
                }
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // Another selection, workspace or closed pane owns the comparison now.
        }
        finally
        {
            if (ReferenceEquals(_comparisonRead, request))
            {
                _comparisonRead = null;
            }
        }
    }

    /// <summary>Keeps the independent comparison zoom synchronized with native gestures and buttons.</summary>
    private void UpdateComparisonZoom()
    {
        var zoom = _comparisonScroll.ZoomFactor;
        var canFit = _comparisonDocuments.ActualWidth > 0 && _comparisonDocuments.ActualHeight > 0;
        _comparisonZoomBar.UpdateZoom(zoom * 100, canFit && zoom > _comparisonScroll.MinZoomFactor,
            canFit && zoom < _comparisonScroll.MaxZoomFactor);
        _comparisonZoomBar.SetFitAvailability(canFit && _comparisonScroll.ViewportWidth > 0,
            canFit && _comparisonScroll.ViewportHeight > 0);
    }

    /// <summary>Scales the comparison previews while keeping the same point near the viewport center.</summary>
    private void StepComparisonZoom(float step)
    {
        var oldZoom = _comparisonScroll.ZoomFactor;
        var zoom = Math.Clamp(oldZoom * step, _comparisonScroll.MinZoomFactor, _comparisonScroll.MaxZoomFactor);
        var halfWidth = _comparisonScroll.ViewportWidth / 2;
        var halfHeight = _comparisonScroll.ViewportHeight / 2;
        var left = (_comparisonScroll.HorizontalOffset + halfWidth) * zoom / oldZoom - halfWidth;
        var top = (_comparisonScroll.VerticalOffset + halfHeight) * zoom / oldZoom - halfHeight;
        _comparisonScroll.ChangeView(Math.Max(0, left), Math.Max(0, top), zoom, disableAnimation: true);
    }

    /// <summary>Fits one measured dimension of the comparison card group without affecting the graph camera.</summary>
    private void FitComparison(bool horizontal)
    {
        var extent = horizontal ? _comparisonDocuments.ActualWidth : _comparisonDocuments.ActualHeight;
        var available = horizontal ? _comparisonScroll.ViewportWidth : _comparisonScroll.ViewportHeight;
        if (extent <= 0 || available <= 0)
        {
            return;
        }
        var zoom = Math.Clamp((float)(available / extent), _comparisonScroll.MinZoomFactor, _comparisonScroll.MaxZoomFactor);
        _comparisonScroll.ChangeView(horizontal ? 0 : null, horizontal ? null : 0, zoom, disableAnimation: true);
    }

    /// <summary>Saves the camera and selects the matching viewpoint for immediate restore or delete.</summary>
    private void SaveCurrentView()
    {
        var name = _viewName.Text.Trim();
        if (name.Length == 0)
        {
            _viewName.Focus(FocusState.Programmatic);
            return;
        }
        Change(model => model.SaveView(name, _canvas.CaptureCamera()));
        if (_model?.Atlas.Views?.FirstOrDefault(view => view.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } saved)
        {
            _views.SelectedItem = saved;
        }
    }

    /// <summary>Confirms a complete appearance and coordinate reset before applying it to the model.</summary>
    private async Task ResetAsync()
    {
        if (_model is not { } model || !await ConfirmAsync("Reset map layout?", "Restore default card positions, sizes, colors and icons. Your documents and saved viewpoints are kept.", "Reset all") || _model != model)
        {
            return;
        }
        Change(current => current.Reset(), animateArrangement: true);
        _canvas.Fit();
    }

    /// <summary>Returns to the on-disk revision only after confirmation to discard the pending changes.</summary>
    private async Task ReloadAsync()
    {
        if (_model is not { } model || !await ConfirmAsync("Discard layout changes?", "Reload the map layout currently stored in this folder.", "Discard changes") || _model != model)
        {
            return;
        }
        _reloading = true;
        IsEnabled = false;
        SuspendInteractions();
        try
        {
            await model.ReloadAsync(model.SelectedPath, _workspaceLifetime);
            if (_model == model)
            {
                RenderModel();
                _canvas.Fit();
            }
        }
        finally
        {
            IsEnabled = true;
            _reloading = false;
        }
    }

    /// <summary>Asks for a separate location and writes a validated map copy atomically.</summary>
    private async Task<bool> SaveCopyAsync(WindowsMapModel model)
    {
        if (XamlRoot is not { } root)
        {
            return false;
        }
        var picker = new FileSavePicker { SuggestedFileName = "markvibe-map" };
        picker.FileTypeChoices.Add("MarkVibe map layout", [".json"]);
        var id = root.ContentIslandEnvironment.AppWindowId;
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Win32Interop.GetWindowFromWindowId(id));
        var destination = await picker.PickSaveFileAsync();
        if (destination == null)
        {
            return false;
        }
        try
        {
            await model.SaveCopyAsync(destination.Path, _workspaceLifetime);
        }
        catch (Exception error) when (error is WorkspaceException or IOException or UnauthorizedAccessException)
        {
            PresentStatus(error.Message);
            return false;
        }
        PresentStatus("Layout copy saved");
        return true;
    }

    /// <summary>Drains model autosaves without applying messages from a replaced workspace.</summary>
    private async Task SaveQuietlyAsync(WindowsMapModel model, bool force = false)
    {
        if (!force && !model.Dirty)
        {
            return;
        }
        var token = _workspaceLifetime;
        try
        {
            await model.SaveAsync(token, force);
            if (ReferenceEquals(_model, model))
            {
                PresentStatus(model.Message);
                UpdateLayoutCommands(model);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The session has already been replaced or the window closed.
        }
    }

    /// <summary>Reflects the current write capability and whether changes can be discarded.</summary>
    private void UpdateLayoutCommands(WindowsMapModel model)
    {
        _saveLayout.Visibility = model.CanWrite ? Visibility.Visible : Visibility.Collapsed;
        _discardLayout.Visibility = model.Dirty ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Publishes the latest model status in the map and the desktop shell.</summary>
    private void PresentStatus(string message)
    {
        _status.Text = T(message);
        _status.Visibility = message.Length > 0 && message != "Layout saved" ? Visibility.Visible : Visibility.Collapsed;
        if (message.Length > 0)
        {
            StatusChanged?.Invoke(message);
        }
    }

    /// <summary>Switches to list scrolling in narrow windows and sizes the search and inspector to the viewport.</summary>
    private void UpdateViewport()
    {
        var compact = _touchOnly || ActualWidth < 640;
        var menuWidth = Math.Clamp(ActualWidth - 56, 220, 420);
        SizeMapOptions();
        _arrangements.Width = Math.Min(320, menuWidth);
        if (compact && _canvas.Visibility == Visibility.Visible)
        {
            SuspendInteractions();
        }
        _compact.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        _canvas.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        _fitButton.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        UpdateZoomBar();
        var showInspector = compact ? _compactDetails : _details;
        var dockInspector = showInspector && !compact;
        _inspectorScroll.Visibility = showInspector ? Visibility.Visible : Visibility.Collapsed;
        _inspectorToggle.IsChecked = showInspector;
        Grid.SetColumn(_inspectorScroll, compact ? 0 : 1);
        _inspectorScroll.HorizontalAlignment = compact ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        _inspectorScroll.Width = compact ? Math.Min(_inspectorWidth, Math.Max(0, ActualWidth - 20)) : double.NaN;
        _split.Visibility = dockInspector ? Visibility.Visible : Visibility.Collapsed;
        var inspectorWidth = dockInspector ? Math.Min(_inspectorWidth, Math.Max(220, ActualWidth * .48)) : 0;
        _inspectorColumn.Width = new GridLength(inspectorWidth);
        var chromeWidth = ActualWidth - inspectorWidth - _chrome.Margin.Left - _chrome.Margin.Right;
        var toolWidth = Math.Max(0, chromeWidth - _chrome.Padding.Left - _chrome.Padding.Right - _chrome.BorderThickness.Left - _chrome.BorderThickness.Right);
        _toolbar.MaxWidth = toolWidth;
        _search.Width = Math.Min(Math.Max(0, toolWidth - 48), Math.Clamp(toolWidth * .32, 120, 220));
        UpdateLegendVisibility();
        if (showInspector && _model is { } model)
        {
            UpdateInspector(model);
        }
        UpdateChromeInset();
    }

    /// <summary>Projects the graph camera without displaying graph controls over a compact document list or comparison.</summary>
    private void UpdateZoomBar()
    {
        var show = _model != null && _canvas.Visibility == Visibility.Visible && _comparison.Visibility != Visibility.Visible;
        var visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (_zoomBar.Visibility != visibility)
        {
            _zoomBar.Visibility = visibility;
            UpdateZoomBarArea();
        }
        if (!show)
        {
            return;
        }

        var align = _canvas.ActualWidth < 620 || IsPreviewOpen?.Invoke() == true
            ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        if (_zoomBar.HorizontalAlignment != align)
        {
            _zoomBar.HorizontalAlignment = align;
        }
        var state = (Percentage: Math.Round(_canvas.ZoomPercentage, 1), _canvas.CanZoomOut, _canvas.CanZoomIn,
            CanFit: _canvas.CanAdjustZoom);
        if (_shownZoom == state)
        {
            return;
        }
        _shownZoom = state;
        _zoomBar.UpdateZoom(state.Percentage, state.CanZoomOut, state.CanZoomIn);
        _zoomBar.SetFitAvailability(state.CanFit, state.CanFit);
    }

    /// <summary>Passes the measured floating control bounds to the camera and hit-testing model.</summary>
    private void UpdateZoomBarArea()
    {
        var covered = _zoomBar.IsLoaded && _canvas.IsLoaded && _zoomBar.Visibility == Visibility.Visible &&
            _zoomBar.ActualWidth > 0 && _zoomBar.ActualHeight > 0
            ? _zoomBar.TransformToVisual(_canvas).TransformBounds(new Rect(0, 0, _zoomBar.ActualWidth, _zoomBar.ActualHeight))
            : default;
        _canvas.SetZoomBarArea(covered);
    }

    /// <summary>Places the transparent legend over the graph and reserves only the toolbar strip for layout and input.</summary>
    private void UpdateChromeInset()
    {
        var inset = PreviewTop;
        var covered = _chrome.IsLoaded && _chrome.Visibility == Visibility.Visible &&
            _canvas.IsLoaded && _canvas.Visibility == Visibility.Visible
            ? _chrome.TransformToVisual(_canvas).TransformBounds(new Rect(0, 0, _chrome.ActualWidth, _chrome.ActualHeight))
            : default;
        _canvas.SetToolbarArea(inset, covered);
        _legend.Margin = new Thickness(16, inset + 6, 0, 0);
        _compact.Margin = new Thickness(0, inset, 0, 0);
        _inspectorScroll.Margin = _compact.Visibility == Visibility.Visible ? new Thickness(0, inset, 10, 10) : new Thickness(0);
        _comparison.Margin = new Thickness(10, Math.Max(10, inset), 10, 10);
        PreviewPlacementChanged?.Invoke();
    }

    /// <summary>Applies the selected palette, material and independent graph font without changing the map.</summary>
    public void SetAppearance(bool dark, bool acrylic, string graphPalette = "system", string graphFont = "system")
    {
        var family = UiFontCatalog.Normalize(graphFont);
        if (_graphFont != family)
        {
            _graphFont = family;
            _canvas.SetGraphFont(family);
            if (family == "system")
            {
                _compact.ClearValue(Control.FontFamilyProperty);
            }
            else
            {
                _compact.FontFamily = new FontFamily(family);
            }
        }
        var palette = WindowsMapPalette.Resolve(graphPalette, dark);
        var highContrast = new global::Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        var contrastInk = highContrast
            ? new global::Windows.UI.ViewManagement.UISettings().GetColorValue(global::Windows.UI.ViewManagement.UIColorType.Foreground)
            : default;
        if (ReferenceEquals(_palette, palette) && _acrylic == acrylic && _highContrast == highContrast &&
            (!highContrast || _incomingInk.Color == contrastInk) && _canvas.Background != null)
        {
            return;
        }
        _palette = palette;
        _acrylic = acrylic;
        _highContrast = highContrast;
        var theme = dark ? ElementTheme.Dark : ElementTheme.Light;
        _arrangements.RequestedTheme = theme;
        _optionsPanel.RequestedTheme = theme;
        _canvas.SetAppearance(palette, MapSurface(palette.Canvas));
        if (acrylic && !highContrast)
        {
            _comparison.ClearValue(Border.BackgroundProperty);
        }
        else
        {
            _comparison.Background = ComparisonBrush(palette.Canvas);
        }
        _inspectorScroll.Style = (Style)Application.Current.Resources[acrylic ? "AcrylicMapInspectorStyle" : "MapInspectorStyle"];
        if (highContrast)
        {
            _incomingInk.Color = _outgoingInk.Color = contrastInk;
            _incomingCaption.Foreground = _outgoingCaption.Foreground = _incomingInk;
        }
        else
        {
            _incomingInk.Color = palette.IncomingColor;
            _outgoingInk.Color = palette.OutgoingColor;
            _incomingCaption.Foreground = _outgoingCaption.Foreground = new SolidColorBrush(palette.CardText);
        }
        _inspector.SetLinkColors(_incomingInk.Color, _outgoingInk.Color);
        _compact.Background = new SolidColorBrush(palette.Canvas);
    }

    /// <summary>Provides graph material with a matching opaque fallback when transparency is unavailable.</summary>
    private Brush MapSurface(Color color) => _acrylic && !_highContrast
        ? new AcrylicBrush { TintColor = color, TintOpacity = .42, TintLuminosityOpacity = .48, FallbackColor = color }
        : ComparisonBrush(color);

    /// <summary>Groups secondary graph commands in a native, scrollable flyout.</summary>
    private static Flyout MapMenu(FrameworkElement content) => new()
    {
        Content = new ScrollViewer
        {
            Content = content,
            MaxHeight = 460,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        }
    };

    /// <summary>Draws one direction key with the same stroke convention used for the selected document's edges.</summary>
    private static StackPanel CreateLegendKey(TextBlock caption, Brush ink, bool incoming)
    {
        var geometry = incoming
            ? "M2,6 H7 M10,6 H14 M17,6 H22 M6,2 L2,6 L6,10"
            : "M2,6 H22 M18,2 L22,6 L18,10";
        var marker = (Microsoft.UI.Xaml.Shapes.Path)XamlReader.Load($"""
            <Path xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  Data="{geometry}" Width="24" Height="12" StrokeThickness="1.6"
                  StrokeStartLineCap="Round" StrokeEndLineCap="Round" StrokeLineJoin="Round" />
            """);
        marker.Stroke = ink;
        marker.IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(marker, AccessibilityView.Raw);
        var key = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        key.Children.Add(marker);
        key.Children.Add(caption);
        return key;
    }

    /// <summary>Shows the relation key only when the graph can display links to a selected document.</summary>
    private void UpdateLegendVisibility()
    {
        var visible = _comparison.Visibility != Visibility.Visible && _canvas.Visibility == Visibility.Visible && _lens.IsOn
            && _model is { SelectedPath.Length: > 0, Snapshot.Edges.Count: > 0 };
        _legend.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Pairs a localized visible command name with native hover and screen-reader help.</summary>
    private static void SetToolbarHint(FrameworkElement element, string caption, string help)
    {
        var description = T(help);
        AutomationProperties.SetName(element, caption);
        WindowsControlHints.SetDescription(element, description);
    }

    /// <summary>Gives each layout preset the descriptive keyboard and pointer label used by the graph.</summary>
    private static string CommandHint(string label) => label switch
    {
        "Star" => "Arrange around the most connected page",
        "Circle" => "Arrange in a circle",
        "Grid" => "Arrange in a grid",
        "Tree" => "Arrange as a tree",
        "Folders" => "Group by folder",
        _ => label
    };

    /// <summary>Provides a localized tooltip and accessible command name.</summary>
    private static void SetCommandHint(FrameworkElement element, string label)
    {
        ToolTipService.SetToolTip(element, T(label));
        AutomationProperties.SetName(element, T(label));
    }

    /// <summary>Invokes an asynchronous native action for the current map while handling UI-bound failures.</summary>
    private async Task WithModelAsync(Func<WindowsMapModel, Task> action)
    {
        if (_model is { } model)
        {
            await action(model);
        }
    }

    /// <summary>Dismisses the options flyout before presenting the map confirmation in its owning window.</summary>
    private Task<bool> ConfirmAsync(string title, string message, string command)
    {
        _optionsButton.Flyout?.Hide();
        return WindowsDialogs.ConfirmAsync(_dialogs, XamlRoot, title, message, command, _workspaceLifetime);
    }

    /// <summary>Allows long, optional action lists to scroll without widening the map.</summary>
    private static ScrollViewer ScrollRow(StackPanel row) => new()
    {
        Content = row, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
    };

    /// <summary>Builds a readable native action with an optional descriptive automation name.</summary>
    private static Button ButtonFor(string label, Action action, string? automationName = null, bool localized = true)
    {
        var button = new Button { Content = localized ? T(label) : label, Tag = localized ? label : null, VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(button, automationName ?? (localized ? T(CommandHint(label)) : label));
        if (automationName != null)
        {
            AutomationProperties.SetName(button, automationName);
        }
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>Creates an asynchronous native action and reports expected local failures in the map status.</summary>
    private Button ButtonFor(string label, Func<Task> action)
    {
        var button = new Button { Content = T(label), Tag = label, VerticalAlignment = VerticalAlignment.Center };
        SetCommandHint(button, CommandHint(label));
        button.Click += async (_, _) =>
        {
            try
            {
                await action();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or WorkspaceException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                PresentStatus(error.Message);
            }
            catch (OperationCanceledException) when (_workspaceLifetime.IsCancellationRequested)
            {
                // The current workspace no longer owns this command.
            }
        };
        return button;
    }

    /// <summary>Creates one native flyout item with a scoped presentation command.</summary>
    private static MenuFlyoutItem MenuItem(MapDocumentCommand command)
    {
        var item = new MenuFlyoutItem { Text = T(command.LabelKey) };
        ToolTipService.SetToolTip(item, item.Text);
        item.Click += (_, _) => command.Execute();
        return item;
    }

    /// <summary>Creates a wrapping native label for document metadata and status.</summary>
    private static TextBlock Label(string text, string size = "UiTextSize14") => new()
    {
        Text = text, FontSize = WindowsThemeResources.Size(size), FontWeight = FontWeights.Normal,
        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
    };

    /// <summary>Creates a native section heading.</summary>
    private static TextBlock Title(string text, string size = "UiTextSize17") => new()
    {
        Text = text, FontSize = WindowsThemeResources.Size(size), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap
    };

    /// <summary>Releases Win2D resources when the owning native desktop window closes.</summary>
    public void Dispose()
    {
        UiStrings.Changed -= ApplyLanguage;
        _comparisonRead?.Cancel();
        _canvas.Dispose();
    }
}
