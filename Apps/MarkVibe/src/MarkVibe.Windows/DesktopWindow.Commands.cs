/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; WinUI menus, find, layout and assistant bindings
 * Human guidance: keep actions and data outside the desktop's visual controls
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using System.Globalization;
using System.Text.Json;
using MarkVibe.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

public sealed partial class DesktopWindow
{
    /// <summary>Opens a native menu from the data layer's applicable file and document commands.</summary>
    private void ShowFileMenu(FrameworkElement anchor, FileMenuTarget target, Point? position = null, bool readerBody = false)
    {
        if (CreateFileMenu(target, readerBody: readerBody) is not { } menu)
        {
            return;
        }
        if (position is { } point)
        {
            menu.ShowAt(anchor, new FlyoutShowOptions { Position = point });
        }
        else
        {
            menu.ShowAt(anchor);
        }
    }

    /// <summary>Composes native file and reader actions for the current workspace at the moment the menu opens.</summary>
    private MenuFlyout? CreateFileMenu(FileMenuTarget target, bool includeReaderActions = false, bool readerBody = false)
    {
        if (_commands.DescribeFileMenu(target, !_options.SmokeTest, includeReaderActions) is not { } definition)
        {
            return null;
        }

        var workspace = definition.Workspace;
        var menu = new MenuFlyout();
        WindowsPaperSurface.AttachFlyout(menu);
        var groups = new Dictionary<string, MenuFlyoutSubItem>(StringComparer.Ordinal);
        var readingOptionsIndex = -1;
        foreach (var command in definition.Items)
        {
            if (readerBody && command.Action is ("copyPath" or "reveal" or "terminal"))
            {
                continue;
            }
            MenuFlyoutItem item = command.Action is "column" or "largeColumn" or "expandedColumn"
                ? new ToggleMenuFlyoutItem { IsChecked = command.Checked }
                : new MenuFlyoutItem();
            item.Text = T(command.Label);
            item.Icon = MenuIcon(command.Action);
            item.IsEnabled = command.Enabled;
            item.Click += async (_, _) => await RunAsync(token => ExecuteFileCommandAsync(workspace, target, command.Action, token));
            if (command.Group.Length == 0)
            {
                if (definition.HasSourceContext && command.Action is "find" or "copyPath")
                {
                    menu.Items.Add(new MenuFlyoutSeparator());
                }
                menu.Items.Add(item);
                if (command.Action == "find") { readingOptionsIndex = menu.Items.Count; }
            }
            else
            {
                if (!groups.TryGetValue(command.Group, out var group))
                {
                    group = new MenuFlyoutSubItem { Text = T(command.Group), Icon = MenuIcon(command.Group) };
                    groups.Add(command.Group, group);
                    menu.Items.Add(group);
                }
                group.Items.Add(item);
            }
        }
        if (definition.ShowReaderOptions && !readerBody)
        {
            var appearance = new MenuFlyoutItem { Text = T("Reader appearance"), Icon = MenuIcon("appearance") };
            appearance.Click += async (_, _) => await RunAsync(ReaderAppearanceAsync);
            var paper = new MenuFlyoutItem { Text = T("Paper"), Icon = MenuIcon("paper") };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(paper, "MenuReaderPaper");
            paper.Click += async (_, _) => await RunAsync(token => ChooseReaderPaperAsync(workspace, token));
            var index = readingOptionsIndex >= 0 ? readingOptionsIndex : menu.Items.Count;
            menu.Items.Insert(index, paper);
            menu.Items.Insert(index + 1, appearance);
        }
        if (definition.ShowAddToAiContext)
        {
            var reference = new MenuFlyoutItem { Text = T("Add to AI context"), Icon = MenuIcon("assistant") };
            reference.Click += async (_, _) => await RunAsync(token => AddAiReferencesAsync([target.Path], token));
            menu.Items.Add(reference);
        }
        WindowsUiFont.ApplyTo(menu);
        return menu;
    }

    /// <summary>Dispatches the reader toolbar's supported actions against its current document.</summary>
    private Task ExecuteReaderToolbarActionAsync(DesktopWorkspace workspace, MarkdownModel document, string action,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_model.Workspace != workspace || _model.Document != document || _model.View is not ("read" or "split"))
        {
            return Task.CompletedTask;
        }

        return action switch
        {
            "paper" => ChooseReaderPaperAsync(workspace, token),
            "appearance" => ReaderAppearanceAsync(token),
            "cycleColumnWidth" or "copyPath" or "reveal" or "terminal"
                when !_options.SmokeTest || action is "cycleColumnWidth" or "copyPath" =>
                ExecuteFileCommandAsync(workspace, new(workspace.Info.Id, document.Path, document.Title, Fingerprint: document.Fingerprint),
                    action, token),
            _ => Task.CompletedTask
        };
    }

    /// <summary>Dispatches a captured file command using this window's native and renderer effects.</summary>
    private Task ExecuteFileCommandAsync(DesktopWorkspace workspace, FileMenuTarget target, string action, CancellationToken token) =>
        _commands.ExecuteFileAsync(new(workspace, target, action, LocalFiles: !_options.SmokeTest), new(
            CopyText: Copy,
            Export: ExportAsync,
            DeleteDocument: DeleteDocumentAsync,
            ChangeView: SetViewAsync,
            ShowFind: ShowFind,
            RefreshAppearance: RefreshRendererAppearanceAsync,
            RestoreSourcePosition: (position, cancellation) => Reader().CallAsync("position.restore", new { view = "source", position }, cancellation)),
            token);

    /// <summary>Requests an explicit, revision-checked move of one local file to the Recycle Bin.</summary>
    private async Task DeleteDocumentAsync(DesktopWorkspace workspace, string path, CancellationToken token)
    {
        if (await _documentFiles.RecycleAsync(workspace, path, ConfirmDeletionAsync, token))
        {
            await RefreshAsync(token);
            SetStatus("File moved to the Recycle Bin.");
        }

        // Identify the exact file and any draft that would be discarded by the requested operation.
        Task<bool> ConfirmDeletionAsync(bool hasDraft)
        {
            var message = T("This file will be moved to the Recycle Bin.") + "\n\n" + path;
            if (hasDraft) { message += "\n\n" + T("Its unsaved Markdown draft will be discarded."); }
            return ConfirmAsync("Delete file?", message, "Move to Recycle Bin", token);
        }
    }

    /// <summary>Copies an explicit text payload through the Windows clipboard.</summary>
    private static void Copy(string text)
    {
        if (text.Length == 0) { return; }
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    /// <summary>Refreshes model-backed shell submenus immediately before presentation.</summary>
    private void PopulateShellMenu(object sender, object args)
    {
        PopulateRecentMenu();
        PopulateExportMenu();
        WindowsUiFont.ApplyTo(ShellMenu);
    }

    /// <summary>Opens the native export choices for the current document snapshot.</summary>
    private void PopulateExportMenu()
    {
        ExportButton.Items.Clear();
        if (_model.Workspace is not { Document: { } document } workspace)
        {
            return;
        }
        foreach (var format in new[] { "pdf", "html" })
        {
            var item = new MenuFlyoutItem { Text = format.ToUpperInvariant(), Icon = MenuIcon(format == "pdf" ? "exportPdf" : "exportHtml") };
            item.Click += async (_, _) => await RunAsync(token => ExportAsync(workspace, document, format, token));
            ExportButton.Items.Add(item);
        }
        var copy = new MenuFlyoutItem { Text = T("Save Markdown copy"), Icon = MenuIcon("copyFile"), IsEnabled = workspace.Catalog.TryGetSession(document.Path)?.IsModified == true };
        copy.Click += async (_, _) => await RunAsync(SaveDraftAsync);
        ExportButton.Items.Add(copy);
    }

    /// <summary>Prepares the selected managed snapshot in the document renderer and reports completion.</summary>
    private async Task ExportAsync(DesktopWorkspace workspace, MarkdownModel document, string format, CancellationToken token)
    {
        if (_model.Workspace != workspace)
        {
            return;
        }
        var result = await Reader().CallAsync<JsonElement>(format == "browser" ? "document.browser" : "document.export",
            new { workspace = workspace.Info, document, preferences = _model.EffectivePreferences, dark = IsDark, format }, token);
        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("saved", out var saved) && saved.ValueKind == JsonValueKind.True)
        {
            _alerts.ShowToast(T("Exported") + " " + Text(result, "filename"), DesktopAlertSeverity.Success);
        }
    }

    /// <summary>Shows native Settings and publishes changed preferences through the model.</summary>
    private async void ShowSettings(object sender, RoutedEventArgs args) => await RunAsync(SettingsAsync);

    /// <summary>Opens global preferences with a model-backed live apply callback.</summary>
    private Task SettingsAsync(CancellationToken token) => SettingsAsync(token, openAiCategory: false);

    /// <summary>Opens the requested settings category and refreshes the assistant after the dialog closes.</summary>
    private async Task SettingsAsync(CancellationToken token, bool openAiCategory)
    {
        await ShowDialogAsync(DesktopDialogKind.Settings, "Settings", dialogToken =>
            WindowsPreferencesDialog.ShowAsync(Shell.XamlRoot, _model.Preferences, async value =>
            {
                var simpleChanged = value.SimpleSource != _model.Preferences.SimpleSource;
                await _model.SetPreferencesAsync(value, dialogToken);
                SetLanguage(value.Language, CultureInfo.CurrentUICulture.Name);
                ApplyPresentation();
                UpdateTree();
                _ai.RefreshTarget();
                if (simpleChanged && _model.View is "source" or "split") { await RenderCurrentAsync(true, dialogToken); }
                else { await RefreshRendererAppearanceAsync(dialogToken); }
            }, _connections, _options, _associations, dialogToken, openAiCategory), token);
        if (_model.Layout.AiOpen && !_options.SmokeTest)
        {
            await _ai.RefreshAvailabilityAsync(restart: true);
        }
    }

    /// <summary>Handles workspace-scoped reader appearance without rewriting global preferences.</summary>
    private Task ReaderAppearanceAsync(CancellationToken token) =>
        ShowDialogAsync(DesktopDialogKind.ReaderAppearance, "Reader appearance", dialogToken =>
            WindowsPreferencesDialog.ShowReaderAsync(Shell.XamlRoot, _model.EffectivePreferences, _model.HasFolderAppearance,
                async appearance =>
                {
                    await _model.SetFolderAppearanceAsync(appearance, dialogToken);
                    await RefreshRendererAppearanceAsync(dialogToken);
                }, dialogToken), token);

    /// <summary>Applies the selected paper to the originating workspace once the native picker is accepted.</summary>
    private Task ChooseReaderPaperAsync(DesktopWorkspace workspace, CancellationToken token) =>
        ShowDialogAsync(DesktopDialogKind.Paper, "Paper", async dialogToken =>
        {
            if (_model.Workspace != workspace) { return; }
            var selected = await WindowsPaperDialog.ChooseAsync(Shell.XamlRoot, _model.EffectivePreferences.Paper, dialogToken);
            if (selected == null || _model.Workspace != workspace) { return; }
            var appearance = ReaderAppearance.From(_model.EffectivePreferences) with { Paper = selected };
            await _model.SetFolderAppearanceAsync(appearance, dialogToken);
            await RefreshRendererAppearanceAsync(dialogToken);
        }, token);

    /// <summary>Updates the renderer's appearance while keeping its reading position.</summary>
    private async Task RefreshRendererAppearanceAsync(CancellationToken token)
    {
        var appearance = _theme.Update(IsDark, _accessibility.HighContrast);
        var preferences = appearance.Preferences;
        var rendererAppearance = new { preferences, layout = appearance.Layout, dark = appearance.Dark };
        if (_reader is { IsReady: true } reader) { await reader.CallAsync("appearance.apply", rendererAppearance, token); }
        if (_preview is { IsReady: true } preview)
        {
            await preview.CallAsync("appearance.apply", rendererAppearance, token);
        }
    }

    /// <summary>Opens the native About dialog from the command rail.</summary>
    private async void ShowAbout(object sender, RoutedEventArgs args) => await RunAsync(AboutAsync);

    /// <summary>Opens About without sharing diagnostics until its explicit button is selected.</summary>
    private Task AboutAsync(CancellationToken token) =>
        ShowDialogAsync(DesktopDialogKind.About, "About MarkVibe", dialogToken => WindowsAboutDialog.ShowAsync(Shell.XamlRoot,
            _options.SmokeTest ? null : () => Task.Run(DesktopLog.EmailSupport, dialogToken), dialogToken), token);

    /// <summary>Opens or closes the workspace file list from the rail.</summary>
    private void TogglePages(object sender, RoutedEventArgs args) => ToggleNavigator((Control)sender, PagesButton);

    /// <summary>Opens or closes the document index from the rail or the reading header.</summary>
    private void ToggleOutline(object sender, RoutedEventArgs args) => ToggleNavigator((Control)sender, OutlineButton);

    /// <summary>Shows the requested navigator tab and remembers the keyboard return target.</summary>
    private void ToggleNavigator(Control invoker, SelectorBarItem tab)
    {
        if (_syncingNavigatorToggles || !_loaded)
        {
            return;
        }
        if (_navigatorOpen && _outline == ReferenceEquals(tab, OutlineButton))
        {
            CloseNavigator(restoreFocus: true);
            return;
        }
        if (_model.Find.IsOpen)
        {
            _ = RunAsync(_ => CloseFindAsync());
        }
        _navigatorInvoker = invoker;
        _navigatorOpen = true;
        ApplyGeometry();
        // The nested selector initializes its own selection the first time it becomes visible.
        SidebarTabs.UpdateLayout();
        SidebarTabs.SelectedItem = tab;
        SetNavigationMode(tab == OutlineButton);
        tab.Focus(FocusState.Programmatic);
    }

    /// <summary>Connects the shell grips to pane-specific geometry and persistence.</summary>
    private void ConfigurePaneResizing()
    {
        const double keyboardStep = 16;
        WindowsPaneResizeBehavior.Attach(AiGrip, keyboardStep, PreviewAssistantWidth, CompleteAssistantResize,
            offset => SaveKeyboardPaneLayout(_model.Layout with { AiWidth = AssistantWidthAfter(offset) }));
        WindowsPaneResizeBehavior.Attach(SplitGrip, keyboardStep, PreviewSplitRatio, CompleteSplitResize,
            offset => SaveKeyboardPaneLayout(_model.Layout with { SourceRatio = SplitRatioAfter(_model.Layout.SourceRatio, offset) },
                updateSplitRenderer: true),
            () => Viewport.ActualWidth > 0 && _reader is { IsReady: true });
    }

    /// <summary>Applies the width limits for the right-docked assistant.</summary>
    private double AssistantWidthAfter(double offset) =>
        Math.Clamp(AiColumn.Width.Value - offset, 300, AssistantWidthLimit);

    /// <summary>Converts a grip movement to a bounded fraction of the document viewport.</summary>
    private double SplitRatioAfter(double ratio, double offset) =>
        Math.Clamp(ratio + offset / Viewport.ActualWidth, .2, .8);

    /// <summary>Previews the native assistant pane width during dragging.</summary>
    private void PreviewAssistantWidth(double offset)
    {
        var width = AssistantWidthAfter(offset);
        _dragWidth = width;
        AiColumn.Width = new GridLength(width);
    }

    /// <summary>Commits the assistant width at the end of a completed gesture.</summary>
    private void CompleteAssistantResize(bool canceled) => _ = RunAsync(async token =>
    {
        if (_dragWidth is { } width && !canceled)
        {
            await _model.SetLayoutAsync(_model.Layout with { AiWidth = width }, token);
        }
        _dragWidth = null;
        ApplyGeometry();
    });

    /// <summary>Saves one keyboard adjustment and synchronizes the source split if needed.</summary>
    private void SaveKeyboardPaneLayout(ShellLayout layout, bool updateSplitRenderer = false)
    {
        if (layout == _model.Layout)
        {
            return;
        }

        _ = RunAsync(async token =>
        {
            var save = _model.SetLayoutAsync(layout, token);
            ApplyGeometry();
            if (updateSplitRenderer && _reader is { IsReady: true } reader)
            {
                await Task.WhenAll(save, reader.CallAsync("layout.split", new { ratio = _model.Layout.SourceRatio }, token));
            }
            else
            {
                await save;
            }
        });
    }

    /// <summary>Previews the split between the two embedded document surfaces while the renderer is ready.</summary>
    private void PreviewSplitRatio(double offset)
    {
        var ratio = SplitRatioAfter(_dragSourceRatio ?? _model.Layout.SourceRatio, offset);
        _dragSourceRatio = ratio;
        SetSplitGeometry(ratio);
        if (_reader is { } reader)
        {
            _ = RunAsync(token => reader.CallAsync("layout.split", new { ratio }, token));
        }
    }

    /// <summary>Stores a completed split gesture and reflects the saved ratio in both surfaces.</summary>
    private void CompleteSplitResize(bool canceled) => _ = RunAsync(async token =>
    {
        if (_dragSourceRatio is { } ratio && !canceled)
        {
            await _model.SetLayoutAsync(_model.Layout with { SourceRatio = ratio }, token);
        }
        _dragSourceRatio = null;
        SetSplitGeometry(_model.Layout.SourceRatio);
        if (_reader is { IsReady: true } reader)
        {
            await reader.CallAsync("layout.split", new { ratio = _model.Layout.SourceRatio }, token);
        }
    });

    /// <summary>Aligns the native grip with the source-to-reader boundary in the rendering viewport.</summary>
    private void SetSplitGeometry(double ratio)
    {
        SplitSourceColumn.Width = new GridLength(ratio, GridUnitType.Star);
        SplitReaderColumn.Width = new GridLength(1 - ratio, GridUnitType.Star);
        SplitSourceLabelColumn.Width = SplitSourceColumn.Width;
        SplitReaderLabelColumn.Width = SplitReaderColumn.Width;
        _reader?.SetPaperMargin(_model.View, ratio);
    }

    /// <summary>Opens or closes the assistant in the native window.</summary>
    private async void ToggleAi(object sender, RoutedEventArgs args) => await RunAsync(token => SetAssistantOpenAsync(!_model.Layout.AiOpen, token));

    /// <summary>Constructs and activates assistant UI only when requested or restored.</summary>
    private async Task SetAssistantOpenAsync(bool open, CancellationToken token)
    {
        if (open)
        {
            EnsureAssistantPanel();
            CloseNavigator();
            await CloseFindAsync();
        }
        await _model.SetLayoutAsync(_model.Layout with { AiOpen = open }, token);
        if (!open && _assistantPanel?.PreviewHost.Content != null)
        {
            DismissPreview();
        }
        ApplyGeometry();
        if (IsCompactWorkspace)
        {
            if (open)
            {
                _assistantPanel?.FocusClose();
            }
            else if (!_navigatorOpen && _model.View == "map")
            {
                _map?.FocusAfterPreview();
            }
            else if (!_navigatorOpen)
            {
                if (ShowsWelcome)
                {
                    WelcomeOpenFile.Focus(FocusState.Programmatic);
                }
                else if (_reader is { IsReady: true } reader)
                {
                    reader.Control.Focus(FocusState.Programmatic);
                }
                else
                {
                    RailPagesButton.Focus(FocusState.Programmatic);
                }
            }
        }
        if (open)
        {
            await _ai.ActivateAsync();
        }
    }

    /// <summary>Connects native assistant controls to model commands without putting data into the window.</summary>
    private void EnsureAssistantPanel()
    {
        if (_assistantPanel != null)
        {
            return;
        }

        _ai.RefreshTarget();
        var panel = new WindowsAiPanel(_ai);
        panel.SettingsRequested += () => _ = RunAsync(token => SettingsAsync(token, openAiCategory: true));
        panel.CredentialsRequested += () => _ = RunAsync(ConnectAssistantAsync);
        panel.ApplyRequested += () => RunAsync(ApplyAiProposalAsync);
        panel.UndoRequested += () => _ = RunAsync(token => StepRevisionAsync(DocumentRevisionAction.Undo, token));
        panel.RedoRequested += () => _ = RunAsync(token => StepRevisionAsync(DocumentRevisionAction.Redo, token));
        panel.SaveCopyRequested += () => _ = RunAsync(SaveDraftAsync);
        panel.RestoreRequested += () => _ = RunAsync(RestoreOriginalAsync);
        panel.CloseRequested += () => _ = RunAsync(token => SetAssistantOpenAsync(false, token));
        panel.AddCurrentReferenceRequested += () => _ = RunAsync(async token =>
        {
            token.ThrowIfCancellationRequested();
            if (_model.Document is { } current)
            {
                await _ai.AddReferencesAsync([current.Path]);
            }
        });
        panel.PreviewRequested += document => _ = RunAsync(async token =>
        {
            var state = _ai.Snapshot();
            if (state.NeedsCredentials || state.Busy || !ReferenceEquals(state.Preview, document))
            {
                return;
            }
            DismissPreview();
            await DisplayAssistantPreviewAsync(document, token);
        });
        panel.PreviewDismissed += () =>
        {
            if (panel.PreviewHost.Content != null)
            {
                DismissPreview();
            }
        };
        panel.OpenReferenceRequested += path => _ = RunAsync(async token =>
        {
            await RevealDocumentFromAssistantAsync(token);
            await NavigateAsync(path, "", null, true, token);
        });
        AiSlot.Children.Add(panel);
        _assistantPanel = panel;
    }

    /// <summary>Opens separate credential setup and refreshes the assistant after the verified dialog closes.</summary>
    private async Task ConnectAssistantAsync(CancellationToken token)
    {
        if (_options.SmokeTest)
        {
            return;
        }

        string? provider = null;
        await ShowDialogAsync(DesktopDialogKind.Credentials, "Enter API key", async dialogToken =>
        {
            provider = await WindowsAiCredentialDialog.ShowAsync(Shell.XamlRoot, _model.Preferences.AiProvider,
                _connections, dialogToken);
        }, token);
        if (provider == null)
        {
            return;
        }

        try
        {
            await _ai.SelectVerifiedProviderAsync(provider, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            _alerts.ShowToast("Preferences could not be saved. Try again.", DesktopAlertSeverity.Error);
        }
    }

    /// <summary>Reveals the document surface when a compact assistant action opens a reference.</summary>
    private Task RevealDocumentFromAssistantAsync(CancellationToken token) =>
        IsCompactWorkspace && _model.Layout.AiOpen ? SetAssistantOpenAsync(false, token) : Task.CompletedTask;

    /// <summary>Adds selected map or navigation documents to the AI context without sending a request.</summary>
    private async Task AddAiReferencesAsync(IReadOnlyList<string> paths, CancellationToken token)
    {
        var workspace = _model.Workspace;
        await SetAssistantOpenAsync(true, token);
        if (workspace != null && _model.Workspace == workspace)
        {
            await _ai.AddReferencesAsync(paths);
        }
    }

    /// <summary>Adds or removes one document from the active workspace's assistant context.</summary>
    private Task ToggleMapReferenceAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_model.Workspace?.References.Paths.Contains(path, StringComparer.Ordinal) == true)
        {
            _ai.RemoveReference(path);
            return Task.CompletedTask;
        }
        return AddAiReferencesAsync([path], token);
    }

    /// <summary>Preserves the reader position and refreshes the native views after a proposal is applied.</summary>
    private async Task ApplyAiProposalAsync(CancellationToken token)
    {
        if (await _ai.ApplyProposalAsync(CapturePositionAsync))
        {
            token.ThrowIfCancellationRequested();
            DismissPreview();
            await RenderCurrentAsync(true, token);
        }
    }

    /// <summary>Updates the visible document after a local AI revision undo or redo.</summary>
    private async Task StepRevisionAsync(DocumentRevisionAction action, CancellationToken token)
    {
        await CapturePositionAsync(token);
        _model.StepRevision(action);
        await RenderCurrentAsync(true, token);
    }

    /// <summary>Restores the captured original in memory after confirming the local draft reset.</summary>
    private async Task RestoreOriginalAsync(CancellationToken token)
    {
        var document = _model.Document;
        if (document != null && await ConfirmAsync("Restore the original Markdown?",
            "Replace the local revision with the original source and clear its undo history?", "Restore") && _model.Document == document)
        {
            await StepRevisionAsync(DocumentRevisionAction.Restore, token);
        }
    }

    /// <summary>Saves an explicitly approved copy and records the exported revision in the catalog.</summary>
    private async Task SaveDraftAsync(CancellationToken token)
    {
        if (await _documentFiles.SaveCopyAsync(PickerOwner, token))
        {
            _ai.RefreshTarget();
            _alerts.ShowToast("Markdown copy saved.", DesktopAlertSeverity.Success);
        }
    }
}
