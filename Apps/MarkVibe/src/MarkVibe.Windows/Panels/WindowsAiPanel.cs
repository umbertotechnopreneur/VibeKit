/* VBWR B
 * Project: MarkVibe | Creator: Umberto Giacobbi
 * Created with AI: OpenAI Codex; native Markdown AI composer, context and review view
 * Modified with AI: OpenAI Codex; conversational assistant, disclosure, credential prompt and empty state; 2026-12-04
 * Human guidance: match Focus proposal 07 and keep assistant workflow state in the managed model
 * Copyright (c) 2026 Umberto Giacobbi | License: MIT (see LICENSE)
 * VBWR E */
using MarkVibe.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using static MarkVibe.Core.UiStrings;

namespace MarkVibe.Windows;

/// <summary>Displays the current conversation and forwards commands to its owning model.</summary>
internal sealed class WindowsAiPanel : UserControl
{
    private readonly WindowsAiSession _session;
    private readonly List<Action> _translations = [];
    private readonly TextBlock _target = Text("AssistantTargetStyle");
    private readonly ToggleButton _disclosure = new() { Style = StyleFor("AssistantDisclosureStyle") };
    private readonly FontIcon _chevron = Glyph("\uE70D");
    private readonly Button _modelSettings = new()
    {
        Style = StyleFor("AssistantModelOptionsButtonStyle"), Content = Glyph("\uE713"), Visibility = Visibility.Collapsed
    };
    private readonly WindowsAiTranscript _transcript = new();
    private readonly WindowsAiComposer _composer = new();
    private readonly WindowsAiStatistics _statistics = new();
    private readonly Border _sheet = new() { Style = StyleFor("AssistantSheetStyle"), Visibility = Visibility.Collapsed };
    private readonly TextBlock _sheetHeading = Text("AssistantHeadingStyle");
    private readonly StackPanel _requestContents = new() { Spacing = 3 };
    private readonly ComboBox _model = new() { DisplayMemberPath = nameof(MarkdownAiModel.Label), SelectedValuePath = nameof(MarkdownAiModel.Id) };
    private readonly ComboBox _effort = new() { ItemsSource = MarkdownAi.Efforts };
    private readonly Button _check = new();
    private readonly Button _settings = new();
    private readonly Button _undo = new();
    private readonly Button _redo = new();
    private readonly Button _save = new();
    private readonly Button _restore = new();
    private readonly Button _newConversation = new();
    private readonly Button _close = new() { Style = StyleFor("FocusHeaderButtonStyle"), Content = Glyph("\uE711") };
    private readonly Button _addCurrentReference = new();
    private readonly Button _wholeDocument = new();
    private readonly Button _clearReferences = new();
    private readonly Button _unlock = new() { Style = StyleFor("AssistantSendStyle") };
    private readonly StackPanel _references = new() { Spacing = 3 };
    private readonly TextBlock _targetDetail = Text();
    private readonly TextBlock _referenceDetail = Text();
    private readonly TextBlock _requestDetail = Text("AssistantNoteStyle");
    private readonly ScrollViewer _sheetScroll;
    private readonly Expander _modelDetails;
    private readonly Expander _referenceDetails;
    private readonly Grid _workspace;
    private readonly Grid _credentialGate;
    private IReadOnlyList<WindowsAiReferenceRow> _presentedReferences = [];
    private bool _rendering;
    private bool _busy;

    /// <summary>Exposes the stable response preview slot used by the shell renderer.</summary>
    public ContentControl PreviewHost => _transcript.PreviewHost;

    /// <summary>Routes the connection settings action to the shell.</summary>
    public event Action? SettingsRequested;

    /// <summary>Requests the independent credential dialog from the shell.</summary>
    public event Action? CredentialsRequested;

    /// <summary>Requests committing the current proposal while preserving the displayed reading position.</summary>
    public event Func<Task>? ApplyRequested;

    /// <summary>Routes document revision undo to the shell model.</summary>
    public event Action? UndoRequested;

    /// <summary>Routes document revision redo to the shell model.</summary>
    public event Action? RedoRequested;

    /// <summary>Routes saving the current source copy to native file commands.</summary>
    public event Action? SaveCopyRequested;

    /// <summary>Requests the original source from the current document's revision model.</summary>
    public event Action? RestoreRequested;

    /// <summary>Requests that the shell close the assistant pane.</summary>
    public event Action? CloseRequested;

    /// <summary>Requests adding the current Markdown file to the retained collection.</summary>
    public event Action? AddCurrentReferenceRequested;

    /// <summary>Requests a read-only rendered preview of the active AI response.</summary>
    public event Action<MarkdownModel>? PreviewRequested;

    /// <summary>Releases the displayed Markdown snapshot when the response is dismissed.</summary>
    public event Action? PreviewDismissed;

    /// <summary>Requests navigation to one reference in the current workspace.</summary>
    public event Action<string>? OpenReferenceRequested;

    /// <summary>Builds the native conversation, disclosure and pinned composer.</summary>
    public WindowsAiPanel(WindowsAiSession session)
    {
        _session = session;
        ConfigureControls();
        var models = new StackPanel { Spacing = 6 };
        models.Children.Add(Field("Model", _model, "AssistantModel"));
        models.Children.Add(Field("Reasoning effort", _effort, "AssistantEffort"));
        _modelDetails = DetailsSection("Model and reasoning", models);
        var references = new StackPanel { Spacing = 6 };
        references.Children.Add(_references);
        references.Children.Add(Actions(_addCurrentReference, _clearReferences));
        _referenceDetails = DetailsSection("Reference documents", references);
        _sheetScroll = WindowsDialogs.Scroll(RequestDetails());
        _sheetScroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _sheet.Child = _sheetScroll;
        _workspace = Workspace();
        _credentialGate = CredentialGate();
        Content = Layout();

        Loaded += (_, _) =>
        {
            _session.Changed += Render;
            UiStrings.Changed += ApplyLanguage;
            ApplyLanguage();
            WindowsUiFont.ApplyTo(this);
        };
        Unloaded += (_, _) =>
        {
            _session.Changed -= Render;
            UiStrings.Changed -= ApplyLanguage;
        };
        SizeChanged += (_, args) => _sheetScroll.MaxHeight = Math.Clamp((args.NewSize.Height - 136) * 0.66, 0, 420);
        WireCommands();
    }

    /// <summary>Provides the keyboard target when the assistant opens in a compact window.</summary>
    public void FocusClose() => _close.Focus(FocusState.Programmatic);

    /// <summary>Configures the native commands, localized names and automation identities.</summary>
    private void ConfigureControls()
    {
        Localize(() =>
        {
            AutomationProperties.SetName(_close, T("Close assistant"));
            WindowsControlHints.SetDescription(_close, T("Close assistant"));
            var modelOptions = T("Model and reasoning");
            AutomationProperties.SetName(_modelSettings, modelOptions);
            WindowsControlHints.SetDescription(_modelSettings, modelOptions);
        });
        BindButton(_check, "Check connection", "AssistantCheckConnectionButton");
        BindButton(_settings, "Settings", "AssistantSettingsButton");
        BindButton(_undo, "Undo", "AssistantUndoButton");
        BindButton(_redo, "Redo", "AssistantRedoButton");
        BindButton(_save, "Save a copy", "AssistantSaveCopyButton");
        BindButton(_restore, "Restore original Markdown", "AssistantRestoreButton");
        BindButton(_newConversation, "New conversation", "AssistantNewConversationButton");
        BindButton(_addCurrentReference, "Add current document", "AssistantAddReferenceButton");
        BindButton(_wholeDocument, "Use whole document", "AssistantWholeDocumentButton");
        BindButton(_clearReferences, "Clear references", "AssistantClearReferencesButton");
        BindButton(_unlock, "Enter API key", "AssistantEnterApiKey");
        AutomationProperties.SetAutomationId(_close, "AssistantCloseButton");
        AutomationProperties.SetAutomationId(_disclosure, "AssistantRequestDetailsToggle");
        AutomationProperties.SetAutomationId(_modelSettings, "AssistantModelOptionsButton");
        AutomationProperties.SetHeadingLevel(_sheetHeading, AutomationHeadingLevel.Level3);
    }

    /// <summary>Connects native controls to the existing model, preview and document commands.</summary>
    private void WireCommands()
    {
        _disclosure.Checked += (_, _) => SetDetailsOpen(true);
        _disclosure.Unchecked += (_, _) => SetDetailsOpen(false);
        _modelSettings.Click += (_, _) =>
        {
            var opening = _sheet.Visibility != Visibility.Visible;
            SetDetailsOpen(opening);
            if (opening)
            {
                _modelDetails.IsExpanded = true;
                _sheetScroll.ChangeView(null, 0, null, disableAnimation: true);
            }
        };
        _transcript.PromptRequested += FillSuggestedPrompt;
        _transcript.ApplyRequested += async () =>
        {
            if (ApplyRequested is { } apply)
            {
                await apply();
            }
            FocusComposer();
        };
        _transcript.DismissRequested += () =>
        {
            PreviewDismissed?.Invoke();
            _session.ClearResponse();
            FocusComposer();
        };
        _transcript.PreviewRequested += () =>
        {
            if (_session.Snapshot().Preview is { } model)
            {
                PreviewRequested?.Invoke(model);
            }
        };
        _transcript.PreviewInvalidated += () => PreviewDismissed?.Invoke();
        _check.Click += async (_, _) => await _session.RefreshAvailabilityAsync();
        _settings.Click += (_, _) => SettingsRequested?.Invoke();
        _unlock.Click += (_, _) => CredentialsRequested?.Invoke();
        _composer.PromptChanged += _session.SetPrompt;
        _composer.SubmitRequested += SubmitPrompt;
        _undo.Click += (_, _) => UndoRequested?.Invoke();
        _redo.Click += (_, _) => RedoRequested?.Invoke();
        _save.Click += (_, _) => SaveCopyRequested?.Invoke();
        _restore.Click += (_, _) => RestoreRequested?.Invoke();
        _close.Click += (_, _) => CloseRequested?.Invoke();
        _addCurrentReference.Click += (_, _) => AddCurrentReferenceRequested?.Invoke();
        _wholeDocument.Click += (_, _) => _session.ClearSelection();
        _clearReferences.Click += (_, _) => _session.RemoveReference(null);
        _newConversation.Click += (_, _) =>
        {
            PreviewDismissed?.Invoke();
            _session.NewConversation();
            _disclosure.IsChecked = false;
            FocusComposer();
        };
        _model.SelectionChanged += (_, _) =>
        {
            if (!_rendering && _model.SelectedItem is MarkdownAiModel model)
            {
                _session.SetModel(model.Id);
            }
        };
        _effort.SelectionChanged += (_, _) =>
        {
            if (!_rendering && _effort.SelectedItem is string effort)
            {
                _session.SetEffort(effort);
            }
        };
    }

    /// <summary>Routes the composer action to the session that owns sending and cancellation.</summary>
    private async void SubmitPrompt()
    {
        if (_busy)
        {
            _session.Cancel();
            return;
        }
        await _session.SendAsync();
    }

    /// <summary>Slots the credential gate below the title so the native close command stays available.</summary>
    private Grid Layout()
    {
        var root = new Grid { Padding = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        var title = StaticText("AI Assistant", "AssistantTitleStyle");
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        _disclosure.Content = SplitRow(_target, _chevron);
        var header = new StackPanel { Spacing = 3 };
        header.Children.Add(new WindowsPanelHeader
        {
            Heading = title,
            Actions = _modelSettings,
            DismissButton = _close,
            ColumnGap = 6
        });
        header.Children.Add(_disclosure);
        root.Children.Add(new Border { Style = StyleFor("AssistantHeaderFrameStyle"), Child = header });
        Grid.SetRow(_workspace, 1);
        root.Children.Add(_workspace);
        Grid.SetRow(_credentialGate, 1);
        root.Children.Add(_credentialGate);
        return root;
    }

    /// <summary>Constrains the chat to a flexible row above the pinned disclosure and composer.</summary>
    private Grid Workspace()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(_transcript);
        Grid.SetRow(_sheet, 1);
        grid.Children.Add(_sheet);
        var footer = ChatFooter(_statistics.Compact, _composer);
        Grid.SetRow(footer, 2);
        grid.Children.Add(footer);
        return grid;
    }

    /// <summary>Layers an in-app acrylic mask over an empty, noninteractive chat presentation.</summary>
    private Grid CredentialGate()
    {
        var emptyComposer = new WindowsAiComposer(decorative: true);
        Localize(emptyComposer.UpdateLabels);
        var emptyFooter = ChatFooter(_statistics.EmptyCompact, emptyComposer);
        emptyFooter.VerticalAlignment = VerticalAlignment.Bottom;
        emptyFooter.IsHitTestVisible = false;
        AutomationProperties.SetAccessibilityView(emptyFooter, AccessibilityView.Raw);

        var heading = StaticText("Enter an API key to use AI", "AssistantHeadingStyle");
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level3);
        var prompt = new StackPanel { Spacing = 8 };
        prompt.Children.Add(heading);
        prompt.Children.Add(StaticText("Add an OpenAI or OpenRouter API key to use the assistant."));
        prompt.Children.Add(_unlock);
        var card = new Border { Style = StyleFor("AssistantCredentialCardStyle"), Child = prompt };

        var gate = new Grid { Visibility = Visibility.Collapsed };
        gate.Children.Add(emptyFooter);
        gate.Children.Add(new Border { Style = StyleFor("AssistantCredentialVeilStyle"), IsHitTestVisible = false });
        gate.Children.Add(card);
        return gate;
    }

    /// <summary>Places independent composer and statistics views on the pinned footer surface.</summary>
    private static Border ChatFooter(FrameworkElement statistics, WindowsAiComposer composer)
    {
        var footer = new StackPanel { Spacing = 9 };
        footer.Children.Add(statistics);
        footer.Children.Add(composer);
        return new Border { Style = StyleFor("AssistantFooterStyle"), Child = footer };
    }

    /// <summary>Lists the next request's contents and the secondary controls that change them.</summary>
    private StackPanel RequestDetails()
    {
        var body = new StackPanel { Spacing = 3 };
        body.Children.Add(_sheetHeading);
        _requestContents.Children.Add(DetailRow("\uE8FD", StaticText("Instructions")));
        _requestContents.Children.Add(DetailRow("\uE8BD", _statistics.History));
        _requestContents.Children.Add(DetailRow("\uE8A5", _targetDetail));
        _requestContents.Children.Add(DetailRow("\uE8F1", _referenceDetail));
        var request = new StackPanel { Spacing = 2 };
        request.Children.Add(StaticText("Current request"));
        _requestDetail.MaxLines = 3;
        _requestDetail.TextTrimming = TextTrimming.CharacterEllipsis;
        request.Children.Add(_requestDetail);
        _requestContents.Children.Add(DetailRow("\uE70F", request));

        _requestContents.Children.Add(_statistics.Details);

        body.Children.Add(_requestContents);
        body.Children.Add(_modelDetails);
        body.Children.Add(_referenceDetails);
        body.Children.Add(_statistics.LastUsage);
        body.Children.Add(Actions(_wholeDocument, _check, _settings, _newConversation, _undo, _redo, _save, _restore));
        return body;
    }

    /// <summary>Creates a labelled native field that can shrink with the sheet.</summary>
    private StackPanel Field(string key, Control editor, string id)
    {
        var caption = StaticText(key, "AssistantNoteStyle");
        AutomationProperties.SetLabeledBy(editor, caption);
        AutomationProperties.SetAutomationId(editor, id);
        editor.HorizontalAlignment = HorizontalAlignment.Stretch;
        var field = new StackPanel { Spacing = 2 };
        field.Children.Add(caption);
        field.Children.Add(editor);
        return field;
    }

    /// <summary>Uses native expand and collapse behavior for secondary controls within the sheet.</summary>
    private Expander DetailsSection(string label, FrameworkElement content) => new()
    {
        Header = StaticText(label),
        Content = content,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };

    /// <summary>Uses the compact header cue to reveal the bounded bottom sheet.</summary>
    private void SetDetailsOpen(bool open)
    {
        _sheet.Visibility = Visible(open);
        _chevron.Glyph = open ? "\uE70E" : "\uE70D";
    }

    /// <summary>Loads a selected example into the editable prompt and leaves sending to the user.</summary>
    private void FillSuggestedPrompt(string prompt)
    {
        if (!_composer.CanEdit)
        {
            return;
        }

        _session.SetPrompt(prompt);
        _composer.FocusPrompt(moveCaretToEnd: true);
    }

    /// <summary>Restores editing focus after an action that clears the active reply.</summary>
    private void FocusComposer()
    {
        if (_workspace.Visibility == Visibility.Visible)
        {
            _composer.FocusPrompt();
        }
    }

    /// <summary>Refreshes application language while preserving user-authored text.</summary>
    private void ApplyLanguage()
    {
        foreach (var translate in _translations)
        {
            translate();
        }
        _transcript.UpdateLabels();
        _composer.UpdateLabels();
        _statistics.UpdateLabels();
        _presentedReferences = [];
        _references.Children.Clear();
        Render();
    }

    /// <summary>Applies a model snapshot without feeding programmatic changes back into the session.</summary>
    private void Render()
    {
        var state = _session.Snapshot();
        _rendering = true;
        try
        {
            _busy = state.Busy;
            _workspace.Visibility = Visible(!state.NeedsCredentials);
            _credentialGate.Visibility = Visible(state.NeedsCredentials);
            DrawTarget(state);
            _transcript.Update(state);
            if (state.NeedsCredentials)
            {
                return;
            }

            _statistics.Update(state);
            DrawRequestDetails(state);
            DrawReferences(state.References);
            UpdateCommands(state);
            if (!ReferenceEquals(_model.ItemsSource, state.Models))
            {
                _model.ItemsSource = state.Models;
            }
            if (!Equals(_model.SelectedValue, state.Model))
            {
                _model.SelectedValue = state.Model;
            }
            if (!Equals(_effort.SelectedItem, state.Effort))
            {
                _effort.SelectedItem = state.Effort;
            }
        }
        finally
        {
            _rendering = false;
        }
    }

    /// <summary>Shows a passive empty state, or the current path and its outgoing request details.</summary>
    private void DrawTarget(WindowsAiSnapshot state)
    {
        var showRequest = state.HasTarget && !state.NeedsCredentials;
        var showModelOptions = !state.HasTarget && !state.NeedsCredentials;
        if (_requestContents.Visibility != Visible(showRequest) || _modelSettings.Visibility != Visible(showModelOptions))
        {
            _disclosure.IsChecked = false;
            SetDetailsOpen(false);
            _modelDetails.IsExpanded = false;
            _referenceDetails.IsExpanded = false;
            _statistics.LastUsage.IsExpanded = false;
        }

        _disclosure.Visibility = Visible(showRequest || state.NeedsCredentials);
        _disclosure.IsEnabled = showRequest;
        _chevron.Visibility = Visible(showRequest);
        _requestContents.Visibility = _referenceDetails.Visibility = Visible(showRequest);
        _modelSettings.Visibility = Visible(showModelOptions);
        _sheetHeading.Text = T(showRequest ? "What will be sent" : "Settings");
        if (state.NeedsCredentials)
        {
            _target.Text = T("Current document");
            _targetDetail.Text = "";
            AutomationProperties.SetName(_disclosure, _target.Text);
            ToolTipService.SetToolTip(_disclosure, null);
            return;
        }
        if (!state.HasTarget)
        {
            return;
        }

        var target = state.Target;
        string? selection = null;
        if (state.HasSelection)
        {
            const string unsupported = "Unsupported rendered selection";
            const string selected = "Selected Markdown";
            var key = target.EndsWith(" · " + unsupported, StringComparison.Ordinal) ? unsupported : selected;
            var suffix = " · " + key;
            if (target.EndsWith(suffix, StringComparison.Ordinal))
            {
                target = target[..^suffix.Length];
            }
            selection = T(key);
        }

        _target.Text = Path.GetFileName(target);
        _targetDetail.Text = target;
        if (selection != null)
        {
            _targetDetail.Text += "\n" + selection;
        }
        var details = T("What will be sent");
        AutomationProperties.SetName(_disclosure, details + " · " + _target.Text);
        ToolTipService.SetToolTip(_disclosure, details + "\n" + _targetDetail.Text);
    }

    /// <summary>Refreshes actions without replacing the pinned composer after a reply.</summary>
    private void UpdateCommands(WindowsAiSnapshot state)
    {
        _composer.Update(state.Prompt, canEdit: state.HasTarget && !state.Busy,
            canSend: state.CanSend && !state.Checking, busy: state.Busy);
        _model.IsEnabled = state.Models.Count > 0 && !state.Busy && !state.Checking;
        _effort.IsEnabled = (state.HasTarget || state.Models.Count > 0) && !state.Busy;
        _check.IsEnabled = !state.Busy && !state.Checking;
        _settings.IsEnabled = !state.Busy;
        _newConversation.IsEnabled = !state.Busy && (state.History.Count > 0 || state.Prompt.Length > 0);
        _undo.Visibility = Visible(state.CanUndo);
        _redo.Visibility = Visible(state.CanRedo);
        _save.Visibility = _restore.Visibility = Visible(state.CanSave);
        _addCurrentReference.IsEnabled = state.HasTarget && !state.Busy && !state.References.Any(item => item.IsTarget);
        _wholeDocument.Visibility = Visible(state.HasSelection);
        _wholeDocument.IsEnabled = !state.Busy;
        _clearReferences.IsEnabled = !state.Busy && state.References.Count > 0;
        foreach (var row in _references.Children.OfType<Control>())
        {
            row.IsEnabled = !state.Busy;
        }
    }

    /// <summary>Names the available references and current prompt in the request disclosure.</summary>
    private void DrawRequestDetails(WindowsAiSnapshot state)
    {
        var referenceCount = state.References.Count(row => !row.IsTarget && !row.Missing);
        _referenceDetail.Text = referenceCount == 1 ? T("1 reference") : T("{0} references", Number(referenceCount));
        var prompt = state.PendingPrompt ?? state.Prompt;
        _requestDetail.Text = string.IsNullOrWhiteSpace(prompt) ? T("No message yet") : prompt;
    }

    /// <summary>Reuses reference rows while the request changes without changing membership.</summary>
    private void DrawReferences(IReadOnlyList<WindowsAiReferenceRow> rows)
    {
        if (_presentedReferences.SequenceEqual(rows))
        {
            return;
        }
        _presentedReferences = rows;
        _references.Children.Clear();
        foreach (var row in rows)
        {
            var open = new HyperlinkButton { Content = row.Title, IsEnabled = !row.Missing, HorizontalAlignment = HorizontalAlignment.Stretch };
            ToolTipService.SetToolTip(open, row.Path);
            open.Click += (_, _) => OpenReferenceRequested?.Invoke(row.Path);
            var remove = new Button();
            SetButtonLabel(remove, "Remove");
            AutomationProperties.SetName(remove, T("Remove") + " " + row.Path);
            remove.Click += (_, _) => _session.RemoveReference(row.Path);
            var status = Text("AssistantNoteStyle");
            status.Text = row.IsTarget ? T("Current document") : row.Missing ? T("Unavailable") :
                row.Tokens is int count ? T("{0} estimated tokens", Number(count)) : "";
            WindowsUiFont.ApplyTo(open);
            WindowsUiFont.ApplyTo(status);
            WindowsUiFont.ApplyTo(remove);
            _references.Children.Add(new WindowsRemovableDocumentRow(open, remove, status));
        }
    }

    /// <summary>Pairs an icon with one item in the request disclosure.</summary>
    private static Border DetailRow(string glyph, FrameworkElement content)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(Glyph(glyph));
        Grid.SetColumn(content, 1);
        row.Children.Add(content);
        return new Border { Style = StyleFor("AssistantSheetRowStyle"), Child = row };
    }

    /// <summary>Pairs stretchable text or input with a compact trailing value or action.</summary>
    private static Grid SplitRow(FrameworkElement leading, FrameworkElement trailing)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(leading);
        Grid.SetColumn(trailing, 1);
        row.Children.Add(trailing);
        return row;
    }

    /// <summary>Wraps related commands so every action stays reachable on a narrow pane.</summary>
    private static NativeWrapPanel Actions(params UIElement[] controls)
    {
        var panel = new NativeWrapPanel { Spacing = 6 };
        foreach (var control in controls)
        {
            panel.Children.Add(control);
        }
        return panel;
    }

    /// <summary>Registers a caption that follows the selected application language.</summary>
    private TextBlock StaticText(string key, string style = "AssistantBodyStyle")
    {
        var block = Text(style);
        Localize(() => block.Text = T(key));
        return block;
    }

    /// <summary>Associates a translated command and automation identity with a native button.</summary>
    private void BindButton(Button button, string key, string id, string? description = null)
    {
        AutomationProperties.SetAutomationId(button, id);
        Localize(() => SetButtonLabel(button, key, description));
    }

    /// <summary>Sets the visible command and its accessible name and tooltip.</summary>
    private static void SetButtonLabel(Button button, string key, string? description = null)
    {
        var text = T(key);
        var name = description == null ? text : T(description);
        if (Equals(button.Content, text) && AutomationProperties.GetName(button) == name)
        {
            return;
        }
        button.Content = text;
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
    }

    /// <summary>Applies a translation immediately and tracks language changes.</summary>
    private void Localize(Action apply)
    {
        apply();
        _translations.Add(apply);
    }

    /// <summary>Creates a native label using the corresponding shared typography.</summary>
    private static TextBlock Text(string style = "AssistantBodyStyle") => new() { Style = StyleFor(style) };

    /// <summary>Creates a decorative icon whose surrounding content supplies the accessible name.</summary>
    private static FontIcon Glyph(string value)
    {
        var icon = new FontIcon { Glyph = value, Style = StyleFor("AssistantGlyphStyle") };
        AutomationProperties.SetAccessibilityView(icon, AccessibilityView.Raw);
        return icon;
    }

    /// <summary>Resolves the named assistant style registered with the application.</summary>
    private static Style StyleFor(string key) => (Style)Application.Current.Resources[key];

    /// <summary>Formats the budget count or percentage with the current numeric separators.</summary>
    private static string Number(double value) => value.ToString("#,0.#");

    /// <summary>Projects model visibility to a native element.</summary>
    private static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
}
