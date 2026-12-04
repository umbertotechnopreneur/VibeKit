/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; WinUI 3 native MarkVibe shell
 * Human guidance: migrate in place with an independent data model and focused WebView2 renderers
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using MarkVibe.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using Windows.UI.ViewManagement;
using WinRT.Interop;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Presentational Windows shell over the workspace, map and AI models.</summary>
public sealed partial class DesktopWindow : Window
{
    private const double CompactSidebarBreakpoint = 760;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly AccessibilitySettings _accessibility = new();
    private bool _tracksContrastChanges;
    private readonly DesktopOptions _options;
    private readonly DesktopWorkspaceModel _model;
    private readonly DesktopCommandService _commands;
    private readonly DesktopDialogService _dialogs;
    private readonly DesktopAlertService _alerts;
    private readonly DesktopThemeService _theme;
    private readonly DesktopNavigationService _navigation;
    private readonly DesktopDocumentFiles _documentFiles;
    private readonly CurrentDocumentWatcher _watcher;
    private readonly DesktopPageSearchService _pageSearch;
    private readonly DesktopFindService _documentFind;
    private readonly DocumentRendererEnvironment _documentEnvironment;
    private readonly DocumentRendererRequests _rendererRequests;
    private readonly WindowsMapModelFactory _mapModels;
    private readonly MarkdownFileAssociations _associations;
    private readonly WindowsFolderBreadcrumb _breadcrumbs;
    private readonly WindowsViewerGlass _previewGlass;
    private readonly AiConnectionService _connections;
    private readonly WindowsAiSession _ai;
    private DocumentWebView? _reader;
    private DocumentWebView? _preview;
    private WindowsMapView? _map;
    private WindowsAiPanel? _assistantPanel;
    private DesktopWorkspace? _mapWorkspace;
    private CancellationTokenSource? _previewCancellation;
    private double? _dragWidth;
    private double? _dragSourceRatio;
    private bool _loaded;
    private bool _outline;
    private bool _navigatorOpen;
    private bool _syncingNavigatorToggles;
    private Control? _navigatorInvoker;
    private bool _changingWorkspace;
    private bool _syncingViewSelector;
    private bool _closing;
    private bool _closeApproved;
    private bool _disposed;
    private RectInt32? _viewSelectorInputRegion;

    /// <summary>Shows native controls before creating a renderer or scanning an opened folder.</summary>
    internal DesktopWindow(DesktopOptions options, DesktopWorkspaceModel model, DesktopCommandService commands,
        DesktopDialogService dialogs, DesktopAlertService alerts, DesktopThemeService theme,
        DesktopNavigationService navigation, DesktopDocumentFiles documentFiles, CurrentDocumentWatcher watcher,
        DesktopPageSearchService pageSearch, DesktopFindService documentFind, AiConnectionService connections, WindowsAiSession assistant,
        DocumentRendererEnvironment documentEnvironment, DocumentRendererRequests rendererRequests,
        WindowsMapModelFactory mapModels, MarkdownFileAssociations associations)
    {
        _options = options;
        _model = model;
        _commands = commands;
        _dialogs = dialogs;
        _alerts = alerts;
        _theme = theme;
        _navigation = navigation;
        _documentFiles = documentFiles;
        _watcher = watcher;
        _pageSearch = pageSearch;
        _documentFind = documentFind;
        _connections = connections;
        _ai = assistant;
        _documentEnvironment = documentEnvironment;
        _rendererRequests = rendererRequests;
        _mapModels = mapModels;
        _associations = associations;
        var language = CultureInfo.CurrentUICulture.Name;
        SetLanguage(_model.Preferences.Language, language);
        InitializeComponent();
        WireAlerts();
        WindowsThemeResources.ApplyAliases(WorkArea, "WorkspaceToggleResourceAliases");
        WindowsThemeResources.ApplyAliases(FindResults, "FindResultsSelectionResourceAliases");
        ConfigurePaneResizing();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "MarkVibe.ico"));
        ApplyShellMenuIcons();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(FocusTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        WindowsPaperSurface.AttachFlyout(ShellMenu);
        WindowsPaperSurface.AttachFlyout(FolderCommandsMenu);
        SystemBackdrop = WindowsWorkspaceBackdrop.Create();
        _previewGlass = WindowsViewerGlass.Attach(PreviewOverlay, MapSlot, ReaderViewport);
        Viewport.SizeChanged += (_, _) => QueuePreviewPlacement();
        ResizeForDisplay();
        _watcher.Changed += HandleDiskChange;
        _pageSearch.ProgressChanged += UpdatePageSearchStatus;
        _pageSearch.Completed += UpdateTree;
        _documentFind.ResultsChanged += DisplayFindMatches;
        _ai.Changed += SyncMapReferencePaths;
        _model.CatalogChanged += CatalogChanged;

        var footer = new WindowsFooter();
        footer.AboutRequested += () => _ = RunAsync(AboutAsync);
        FooterSlot.Children.Add(footer);
        _breadcrumbs = new WindowsFolderBreadcrumb();
        _breadcrumbs.NavigateRequested += NavigateFromBreadcrumb;
        _breadcrumbs.ExploreRequested += RevealFromBreadcrumb;
        BreadcrumbSlot.Children.Add(_breadcrumbs);
        _model.CurrentDocumentChanged += UpdateBreadcrumb;
        _theme.Changed += ApplyThemeState;
        ApplyPresentation();
        SyncControls();
        InstallShortcuts();
        Shell.ActualThemeChanged += (_, _) =>
        {
            ApplyWindowColors();
            _ = RunAsync(RefreshRendererAppearanceAsync);
        };
        try
        {
            _accessibility.HighContrastChanged += OnHighContrastChanged;
            _tracksContrastChanges = true;
        }
        catch (COMException error) when (error.HResult == unchecked((int)0x80070490))
        {
            // Some desktops can report contrast at layout time but do not expose its notification service.
        }
        AppWindow.Closing += Closing;
        Closed += ClosedWindow;
    }

    /// <summary>Fits the initial workspace to its monitor while preserving its reading width at higher DPI.</summary>
    private void ResizeForDisplay()
    {
        var scale = GetDpiForWindow(WindowNative.GetWindowHandle(this)) / 96d;
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        AppWindow.Resize(new SizeInt32(
            Math.Min(work.Width, (int)Math.Round(1350 * scale)),
            Math.Min(work.Height, (int)Math.Round(880 * scale))));
    }

    /// <summary>Returns the effective DPI of this per-monitor-aware window before its XAML root loads.</summary>
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(IntPtr window);

    /// <summary>Restores the native session or handles a file association after the first shell layout.</summary>
    private async void ShellLoaded(object sender, RoutedEventArgs args)
    {
        if (_loaded)
        {
            return;
        }
        _loaded = true;
        WindowsUiFont.ApplyTo(Shell);
        ApplyGeometry();
        if (_model.Layout.AiOpen)
        {
            EnsureAssistantPanel();
            _ = RunAsync(_ => _ai.ActivateAsync());
        }
        if (_options.Document is { } requested)
        {
            await RunAsync(token => OpenLocationAsync(requested, "files", false, token));
        }
        else if (_model.Preferences.RememberLastDocument && _model.Files.Session is { Entry: { } } session)
        {
            ResumeButton.Visibility = Visibility.Visible;
            await RunAsync(token => SwitchWorkspaceAsync(session.Root, session.Entry.Path, session.Entry, token));
        }
        if (!_disposed)
        {
            await RunAsync(token => _associations.OfferAsync(Shell.XamlRoot, token));
        }
    }

    /// <summary>Applies native shortcuts while leaving the renderer responsible for text selection and editing keys.</summary>
    private void InstallShortcuts()
    {
        AddShortcut(VirtualKey.O, VirtualKeyModifiers.Control, () => _ = RunAsync(PickFileAsync));
        AddShortcut(VirtualKey.O, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => _ = RunAsync(PickFolderAsync));
        AddShortcut(VirtualKey.F, VirtualKeyModifiers.Control, () => ShowFind());
        AddShortcut((VirtualKey)0xBC, VirtualKeyModifiers.Control, () => _ = RunAsync(SettingsAsync));
        AddShortcut(VirtualKey.I, VirtualKeyModifiers.Control, () => _ = RunAsync(token => SetAssistantOpenAsync(!_model.Layout.AiOpen, token)));
        AddShortcut(VirtualKey.F3, VirtualKeyModifiers.None, () => _ = RunAsync(token => MoveFindAsync(1, token)));
        AddShortcut(VirtualKey.F3, VirtualKeyModifiers.Shift, () => _ = RunAsync(token => MoveFindAsync(-1, token)));
        AddShortcut(VirtualKey.Left, VirtualKeyModifiers.Menu, () =>
            _ = RunAsync(HasMapPreviewFocus() ? BackMapPreviewAsync : token => GoHistoryAsync(-1, token)));
        AddShortcut(VirtualKey.Right, VirtualKeyModifiers.Menu, () => _ = RunAsync(token => GoHistoryAsync(1, token)));
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (accelerator, args) =>
        {
            if (_model.Find.IsOpen)
            {
                _ = RunAsync(_ => CloseFindAsync(restoreFocus: _findPaneOpen));
                args.Handled = true;
            }
            else if (CloseNavigator(restoreFocus: true))
            {
                args.Handled = true;
            }
            else if (PreviewOverlay.Visibility == Visibility.Visible)
            {
                DismissPreview();
                args.Handled = true;
            }
        };
        Shell.KeyboardAccelerators.Add(escape);
    }

    /// <summary>Registers one native command accelerator on the owning shell.</summary>
    private void AddShortcut(VirtualKey key, VirtualKeyModifiers modifiers, Action action)
    {
        var shortcut = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        shortcut.Invoked += (_, args) => { action(); args.Handled = true; };
        Shell.KeyboardAccelerators.Add(shortcut);
    }

    /// <summary>Runs a user command under the window lifetime and displays only meaningful failures.</summary>
    private async Task RunAsync(Func<CancellationToken, Task> operation)
    {
        if (_disposed)
        {
            return;
        }
        try
        {
            await operation(_lifetime.Token);
        }
        catch (OperationCanceledException)
        {
            // Closing or a newer command supersedes this action.
        }
        catch (Exception error)
        {
            DesktopLog.Error("desktop.command-failed", error);
            if (!_disposed)
            {
                _alerts.ShowToast(error.Message, DesktopAlertSeverity.Error);
            }
        }
    }

    /// <summary>Sets native theme and persisted pane geometry.</summary>
    private void ApplyPresentation()
    {
        var preferences = _model.Preferences;
        Shell.RequestedTheme = preferences.Appearance switch
        {
            "dark" => ElementTheme.Dark,
            "light" => ElementTheme.Light,
            _ => ElementTheme.Default
        };
        ApplyWindowColors();
        _theme.Update(IsDark, _accessibility.HighContrast);
        ApplyGeometry();
        UpdateLabels();
    }

    /// <summary>Applies the model's shared theme to the native shell and any realized map.</summary>
    private void ApplyThemeState(DesktopThemeState state)
    {
        var preferences = state.Preferences;
        _map?.SetAppearance(state.Dark, preferences.Acrylic, preferences.GraphPalette, preferences.GraphFont);
        if (WindowsUiFont.Select(preferences.UiFont))
        {
            WindowsUiFont.ApplyTo(Shell);
        }
    }

    /// <summary>Matches the native caption to the shell material and keeps system colors in Contrast themes.</summary>
    private void ApplyWindowColors()
    {
        var dark = Shell.ActualTheme == ElementTheme.Dark;
        var titleBar = AppWindow.TitleBar;
        titleBar.PreferredTheme = dark ? TitleBarTheme.Dark : TitleBarTheme.Light;
        global::Windows.UI.Color? captionBackground = _accessibility.HighContrast ? null : Microsoft.UI.Colors.Transparent;
        titleBar.ButtonBackgroundColor = captionBackground;
        titleBar.ButtonInactiveBackgroundColor = captionBackground;
    }

    /// <summary>Updates the shell on its UI thread when Windows changes the contrast setting.</summary>
    private void OnHighContrastChanged(AccessibilitySettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_disposed)
            {
                ApplyWindowColors();
                _ = RunAsync(RefreshRendererAppearanceAsync);
            }
        });

    /// <summary>Fits the native title bar, transient navigation and assistant to the window.</summary>
    private void ApplyGeometry()
    {
        var layout = _model.Layout;
        var width = Shell.ActualWidth;
        var compact = IsCompactWorkspace;
        PlaceViewSelector();
        if (_model.Workspace == null)
        {
            _navigatorOpen = false;
            _navigatorInvoker = null;
        }
        Sidebar.Visibility = _navigatorOpen ? Visibility.Visible : Visibility.Collapsed;
        FindPane.Visibility = _findPaneOpen ? Visibility.Visible : Visibility.Collapsed;
        var panelOpen = _navigatorOpen || _findPaneOpen;
        NavigationColumn.Width = new GridLength(panelOpen && !compact ? 328 : 0);
        Grid.SetColumn(Sidebar, compact ? 2 : 1);
        Grid.SetColumnSpan(Sidebar, compact ? 2 : 1);
        Grid.SetColumn(FindPane, compact ? 2 : 1);
        Grid.SetColumnSpan(FindPane, compact ? 2 : 1);
        SyncNavigatorToggles();

        var assistantOverlay = compact && layout.AiOpen && !_navigatorOpen && !_findPaneOpen;
        var dockedAssistant = !compact && layout.AiOpen;
        var assistantWidth = dockedAssistant ? Math.Min(layout.AiWidth, AssistantWidthLimit) : 0;
        var documentVisible = !compact || (!panelOpen && !assistantOverlay);
        DocumentArea.Visibility = documentVisible ? Visibility.Visible : Visibility.Collapsed;
        if (_reader is { } reader)
        {
            reader.Control.IsTabStop = documentVisible && _model.View != "map";
        }
        Grid.SetColumn(AiSlot, assistantOverlay ? 2 : 3);
        Grid.SetColumnSpan(AiSlot, assistantOverlay ? 2 : 1);
        AiColumn.Width = new GridLength(assistantWidth);
        AiGrip.Visibility = dockedAssistant ? Visibility.Visible : Visibility.Collapsed;
        AiSlot.Visibility = assistantOverlay || dockedAssistant ? Visibility.Visible : Visibility.Collapsed;
        AiButton.Text = T(layout.AiOpen ? "Close assistant" : "Open assistant");
        Hint(AiButton, layout.AiOpen ? "Close assistant" : "Open assistant");
        SetSplitGeometry(_dragSourceRatio ?? layout.SourceRatio);
        if (_loaded && _navigatorOpen && _navigationRefreshPending)
        {
            UpdateTree();
        }
    }

    /// <summary>Centers the single mode selector, moving it below the native caption at compact widths.</summary>
    private void PlaceViewSelector()
    {
        var width = Shell.ActualWidth;
        var scale = Shell.XamlRoot?.RasterizationScale ?? 1;
        var captionGutter = Math.Max(AppWindow.TitleBar.LeftInset, AppWindow.TitleBar.RightInset) / scale;
        var centerWidth = width - 2 * Math.Max(148, captionGutter + 12);
        var inline = width >= CompactSidebarBreakpoint && ViewSelection.DesiredSize.Width <= centerWidth;
        var row = inline ? 0 : 1;
        if (Grid.GetRow(ViewSelection) != row)
        {
            Grid.SetRow(ViewSelection, row);
        }
    }

    /// <summary>Passes pointer input through the caption only where the mode selector sits.</summary>
    private void ViewSelectionLayoutUpdated(object sender, object args)
    {
        if (_disposed || ViewSelection.XamlRoot is not { } root)
        {
            return;
        }
        PlaceViewSelector();
        var active = Grid.GetRow(ViewSelection) == 0 && ViewSelection.Visibility == Visibility.Visible &&
            ViewSelection.ActualWidth > 0;
        RectInt32? region = null;
        if (active)
        {
            var bounds = ViewSelection.TransformToVisual(Shell).TransformBounds(
                new global::Windows.Foundation.Rect(0, 0, ViewSelection.ActualWidth, ViewSelection.ActualHeight));
            var scale = root.RasterizationScale;
            var left = (int)Math.Floor(bounds.Left * scale);
            var top = (int)Math.Floor(bounds.Top * scale);
            region = new RectInt32(left, top, (int)Math.Ceiling(bounds.Right * scale) - left,
                (int)Math.Ceiling(bounds.Bottom * scale) - top);
        }
        if (Nullable.Equals(region, _viewSelectorInputRegion))
        {
            return;
        }
        _viewSelectorInputRegion = region;
        var input = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        if (region is { } boundsInPixels)
        {
            input.SetRegionRects(NonClientRegionKind.Passthrough, [boundsInPixels]);
        }
        else
        {
            input.ClearRegionRects(NonClientRegionKind.Passthrough);
        }
    }

    /// <summary>Indicates that the open-file and open-folder actions occupy the document area.</summary>
    private bool ShowsWelcome => _model.Document == null && _model.View != "map";

    /// <summary>Uses a full-width navigator or assistant when adjacent content would be too narrow.</summary>
    private bool IsCompactWorkspace => Shell.ActualWidth > 0 && Shell.ActualWidth < CompactSidebarBreakpoint;

    /// <summary>Bounds the preferred assistant width, which can be displayed narrower in compact windows.</summary>
    private double AssistantWidthLimit => Shell.ActualWidth > 0 ? Math.Clamp(Shell.ActualWidth * .47, 300, 600) : 600;

    /// <summary>Mirrors the selected navigator tab without treating projected checks as user input.</summary>
    private void SyncNavigatorToggles()
    {
        _syncingNavigatorToggles = true;
        try
        {
            RailPagesButton.IsChecked = _navigatorOpen && !_outline;
            RailOutlineButton.IsChecked = _navigatorOpen && _outline;
            FindButton.IsChecked = _findPaneOpen;
        }
        finally
        {
            _syncingNavigatorToggles = false;
        }
    }

    /// <summary>Closes the transient navigator and optionally restores keyboard focus to the command that opened it.</summary>
    private bool CloseNavigator(bool restoreFocus = false)
    {
        if (!_navigatorOpen)
        {
            return false;
        }
        var invoker = _navigatorInvoker;
        _navigatorOpen = false;
        _navigatorInvoker = null;
        ApplyGeometry();
        if (restoreFocus)
        {
            invoker?.Focus(FocusState.Programmatic);
        }
        return true;
    }

    /// <summary>Updates localized shell labels after a preference change.</summary>
    private void UpdateLabels()
    {
        OpenFileButton.Text = T("Open file");
        OpenFolderButton.Text = T("Open folder");
        SetIconLabel(SettingsButton, "Settings");
        WindowsUiFont.ApplyTo(OpenMenu);
        SetIconLabel(OpenMenuButton, "Open");
        SetIconLabel(RailOutlineButton, "Outline");
        SetIconLabel(RailPagesButton, "Pages");
        SetIconLabel(FindButton, "Find in document");
        SetIconLabel(ShellMenuButton, "More commands");
        RecentButton.Text = T("Recent");
        SetIconLabel(AboutButton, "About MarkVibe");
        ReadButton.Text = T("Read");
        SourceButton.Text = T("Source");
        SplitButton.Text = T("Split");
        SplitSourceLabel.Text = T("Source pane");
        SplitPreviewLabel.Text = T("Preview");
        MapButton.Text = T("Map");
        ExportButton.Text = T("Export");
        PagesButton.Text = T("Pages");
        UpdatePageSearchLabels();
        OutlineButton.Text = T("Outline");
        Hint(OpenMenuButton, "Open");
        Hint(RailOutlineButton, "Outline");
        Hint(RailPagesButton, "Pages");
        PlaceViewSelector();
        WorkspaceNamesWarning.Text = T("Some files or folders were skipped because of unsupported or ambiguous names. Rename them and reopen the workspace.");
        AutomationProperties.SetName(FolderCommandsButton, T("Folder commands"));
        GoUpFolderMenuItem.Text = T("Go up one folder");
        RefreshFolderMenuItem.Text = T("Refresh folder");
        WindowsUiFont.ApplyTo(FolderCommandsMenu);
        FindTitle.Text = T("Find in document");
        SetIconLabel(FindQuery, "Find in document");
        SetIconLabel(FindPreviousButton, "Previous match");
        SetIconLabel(FindNextButton, "Next match");
        SetIconLabel(FindCloseButton, "Close");
        AutomationProperties.SetName(FindResults, T("Search results"));
        FindEmpty.Text = T("Enter a term to start searching.");
        WelcomeFileLabel.Text = T("Open file");
        WelcomeFolderLabel.Text = T("Open folder");
        AutomationProperties.SetName(WelcomeOpenFile, WelcomeFileLabel.Text);
        AutomationProperties.SetName(WelcomeOpenFolder, WelcomeFolderLabel.Text);
        Hint(WelcomeOpenFile, "Open file", "Ctrl+O");
        Hint(WelcomeOpenFolder, "Open folder", "Ctrl+Shift+O");
        ResumeButton.Content = T("Reopen last workspace");
        SetIconLabel(PreviewCloseButton, "Close");
        SetIconLabel(PreviewOpenButton, "Open document");
        SetIconLabel(PreviewBackButton, "Back");
        AiButton.Text = T(_model.Layout.AiOpen ? "Close assistant" : "Open assistant");
        Hint(ShellMenuButton, "More commands");
        WindowsUiFont.ApplyTo(ShellMenu);
        BackButton.Text = T("Back");
        ForwardButton.Text = T("Forward");
        Hint(BackButton, "Back", "Alt+←");
        Hint(ForwardButton, "Forward", "Alt+→");
        Hint(OpenFileButton, "Open file", "Ctrl+O");
        Hint(OpenFolderButton, "Open folder", "Ctrl+Shift+O");
        Hint(FindButton, "Find in document", "Ctrl+F");
        Hint(SettingsButton, "Settings", "Ctrl+,");
        Hint(RecentButton, "Recent");
        Hint(ExportButton, "Export");
        Hint(AiButton, _model.Layout.AiOpen ? "Close assistant" : "Open assistant", "Ctrl+I");
        Hint(AboutButton, "About MarkVibe");
        Hint(ReadButton, "Read Markdown");
        Hint(SourceButton, "Show Markdown source");
        Hint(SplitButton, "Source and preview");
        Hint(MapButton, "Document map");
        Hint(PagesButton, "Pages");
        Hint(OutlineButton, "Outline");
        Hint(FolderCommandsButton, "Folder commands");
        Hint(GoUpFolderMenuItem, "Go up one folder");
        Hint(RefreshFolderMenuItem, "Refresh folder");
        Hint(ResumeButton, "Reopen last workspace");
        Hint(FindPreviousButton, "Previous match", "Shift+F3");
        Hint(FindNextButton, "Next match", "F3");
        Hint(FindCloseButton, "Close", "Esc");
        Hint(PreviewCloseButton, "Close", "Esc");
        Hint(PreviewBackButton, "Back", "Alt+←");
        Hint(PreviewOpenButton, "Open document");
    }

    /// <summary>Keeps pointer hints and screen-reader help aligned with the active language and shortcut.</summary>
    private static void Hint(FrameworkElement control, string label, string? shortcut = null)
    {
        var description = shortcut == null ? T(label) : $"{T(label)} ({shortcut})";
        WindowsControlHints.SetDescription(control, description);
    }

    /// <summary>Gives an icon-only command its localized accessible label.</summary>
    private static void SetIconLabel(Control command, string label) => AutomationProperties.SetName(command, T(label));

    /// <summary>Mirrors only capabilities, labels and selection from the authoritative model.</summary>
    private void SyncControls()
    {
        var workspace = _model.Workspace;
        var document = workspace?.Document;
        var view = _model.View;
        var hasDocument = document != null;
        WorkspaceName.Text = workspace?.Info.Name ?? string.Empty;
        ToolTipService.SetToolTip(WorkspaceName, WorkspaceName.Text);
        WorkspaceNamesWarning.Visibility = workspace?.Info.SkippedNames == true ? Visibility.Visible : Visibility.Collapsed;
        Title = hasDocument ? document!.Title + " — MarkVibe" : "MarkVibe";
        GoUpFolderMenuItem.IsEnabled = workspace is { Info.Capabilities.CanOpenParent: true };
        RefreshFolderMenuItem.IsEnabled = workspace != null;
        FolderCommandsButton.IsEnabled = GoUpFolderMenuItem.IsEnabled || RefreshFolderMenuItem.IsEnabled;
        ReadButton.IsEnabled = hasDocument;
        SourceButton.IsEnabled = hasDocument;
        SplitButton.IsEnabled = hasDocument && (Shell.ActualWidth == 0 || Shell.ActualWidth >= 1050);
        MapButton.IsEnabled = workspace is { InventoryReady: true } && workspace.Catalog.DocumentCount > 0;
        FindButton.IsEnabled = hasDocument;
        RailPagesButton.IsEnabled = workspace != null;
        RailOutlineButton.IsEnabled = hasDocument;
        ExportButton.IsEnabled = hasDocument;
        _syncingViewSelector = true;
        DocumentToolbar.SelectedItem = view switch
        {
            "source" => SourceButton,
            "split" => SplitButton,
            "map" => MapButton,
            _ => ReadButton
        };
        _syncingViewSelector = false;
        ViewSelection.Visibility = hasDocument || MapButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        BackButton.IsEnabled = _model.CanGoBack;
        ForwardButton.IsEnabled = _model.CanGoForward;
        ReaderViewport.Visibility = hasDocument || _reader != null ? Visibility.Visible : Visibility.Collapsed;
        ReaderViewport.Opacity = view == "map" ? 0 : 1;
        ReaderViewport.IsHitTestVisible = view != "map";
        if (_reader is { } reader)
        {
            // Keep the renderer available for exports while the map owns keyboard input.
            reader.Control.IsTabStop = DocumentArea.Visibility == Visibility.Visible && view != "map";
        }
        SplitLabels.Visibility = SplitChrome.Visibility =
            hasDocument && view == "split" ? Visibility.Visible : Visibility.Collapsed;
        MapSlot.Visibility = view == "map" ? Visibility.Visible : Visibility.Collapsed;
        PreviewBackButton.IsEnabled = _model.CanPreviewBack;
        if (view != "map")
        {
            _map?.SuspendInteractions();
        }
        var welcomeVisibility = ShowsWelcome ? Visibility.Visible : Visibility.Collapsed;
        if (Welcome.Visibility != welcomeVisibility)
        {
            Welcome.Visibility = welcomeVisibility;
            ApplyGeometry();
        }
    }

    /// <summary>Refreshes the visible projection when the model publishes catalog indexing progress.</summary>
    private void CatalogChanged()
    {
        if (_disposed)
        {
            return;
        }
        UpdateTree();
        SyncControls();
        // ShowMapAsync refreshes an existing projection when the user returns to it.
        if (_model.View == "map" && _mapWorkspace == _model.Workspace && _mapWorkspace != null)
        {
            _map?.Refresh(_model.Document?.Path);
            SyncMapReferencePaths();
        }
    }

    /// <summary>Keeps pane widths responsive and falls back to Read below the Split breakpoint.</summary>
    private void ShellSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (!_loaded)
        {
            return;
        }
        ApplyGeometry();
        UpdatePreviewPlacement();
        if (args.NewSize.Width < 1050 && _model.View == "split")
        {
            _ = RunAsync(token => SetViewAsync("read", token));
        }
        SyncControls();
    }

    /// <summary>Reports a short status without disturbing the folder breadcrumb.</summary>
    private void SetStatus(string message) => _alerts.ShowToast(message);

    /// <summary>Flushes the active session after confirming any outstanding workspace draft or map change.</summary>
    private async void Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closeApproved)
        {
            return;
        }
        args.Cancel = true;
        if (_closing)
        {
            return;
        }
        _closing = true;
        await RunAsync(async token =>
        {
            await _dialogs.DismissActiveAsync();
            if (await ConfirmLeaveWorkspaceAsync(token))
            {
                await CapturePositionAsync(token);
                await _model.RememberAsync(token);
                _closeApproved = true;
                Close();
            }
        });
        _closing = false;
    }

    /// <summary>Cancels model and renderer work after WinUI closes the window.</summary>
    private void ClosedWindow(object sender, WindowEventArgs args)
    {
        _disposed = true;
        UnwireAlerts();
        _theme.Changed -= ApplyThemeState;
        if (_tracksContrastChanges)
        {
            _accessibility.HighContrastChanged -= OnHighContrastChanged;
        }
        _ai.Changed -= SyncMapReferencePaths;
        _watcher.Changed -= HandleDiskChange;
        _pageSearch.ProgressChanged -= UpdatePageSearchStatus;
        _pageSearch.Completed -= UpdateTree;
        _documentFind.ResultsChanged -= DisplayFindMatches;
        _lifetime.Cancel();
        _reader?.Dispose();
        _preview?.Dispose();
        _map?.Dispose();
        _model.CurrentDocumentChanged -= UpdateBreadcrumb;
        _model.CatalogChanged -= CatalogChanged;
        _lifetime.Dispose();
    }
}
