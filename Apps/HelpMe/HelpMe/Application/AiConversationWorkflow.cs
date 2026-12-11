// SPDX-License-Identifier: MIT
/* VBWR B
 *
 * Project: HelpMe
 * Repository: https://github.com/umbertotechnopreneur/PromptMeUp
 * Creator: Umberto Giacobbi | https://umbertogiacobbi.biz
 *
 * VibeWare: Human intent, AI execution, and plenty of tokens
 * Manifesto: https://umbertogiacobbi.biz/vibeware/manifesto
 *
 * Modified with AI: OpenAI Codex; added this header on 2026-10-10.
 * Human guidance: Umberto Giacobbi; requested VibeWare branding.
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT - see LICENSE
 *
 * VBWR E */

using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using Microsoft.Extensions.Logging;
using HelpMe.Models;
using HelpMe.Services;
using HelpMe.Views;

namespace HelpMe.Application;

/// <summary>Runs questions, chat sessions, and provider connection diagnostics.</summary>
public interface IAiConversationWorkflow
{

    #region Methods

    /// <summary>Answers a question and continues the same session on an interactive terminal.</summary>
    Task RunQueryAsync(
        string query,
        AppSettings settings,
        bool renderQuery,
        CancellationToken cancellationToken,
        string promptId = "query-system",
        CommandExecutionMode executionMode = CommandExecutionMode.Confirm,
        bool directModeOverride = false);

    /// <summary>Runs an interactive conversation using the current settings.</summary>
    Task RunChatAsync(AppSettings settings, CancellationToken cancellationToken, bool practiceFirstCommand = false);

    /// <summary>Checks the configured provider with the localized diagnostic prompt.</summary>
    Task RunConnectionTestAsync(AppSettings settings, CancellationToken cancellationToken);

    #endregion

}

/// <summary>Coordinates AI conversations, command reviews, memory context, and terminal presentation.</summary>
public sealed partial class AiConversationWorkflow : IAiConversationWorkflow
{

    #region Fields

    private const int RecentCommandLimit = 12;
    private static readonly JsonSerializerOptions MemoryJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };
    private readonly IConversationMemoryService _memoryService;
    private readonly IOpenAiService _openAi;
    private readonly IPromptCatalogService _prompts;
    private readonly IPricingService _pricing;
    private readonly IActivityAuditService _audit;
    private readonly IAuthorizedCommandWorkflow _commandWorkflow;
    private readonly IChatView _chatView;
    private readonly ICommandSuggestionView _suggestionView;
    private readonly ICostsView _costsView;
    private readonly IConsoleShellView _shell;
    private readonly ILocalizationService _text;
    private readonly PersistentMemoryService _persistentMemory;
    private readonly IMemoryView _memoryView;
    private readonly IDatabaseService _database;
    private readonly IAppGuideService _appGuide;
    private readonly ILogger<AiConversationWorkflow> _logger;
    private readonly SkillCatalogService? _skills;
    private readonly SkillsAndMemoryStore? _skillsAndMemory;
    private readonly SkillsAndMemoryWorkflow? _skillsAndMemoryWorkflow;
    private readonly ReminderService? _reminders;
    private readonly MemoryManagerWorkflow? _memoryManagerWorkflow;

    #endregion

    #region Initialization

    /// <summary>Connects query and chat sessions to the model, local data, and terminal output.</summary>
    public AiConversationWorkflow(
        IConversationMemoryService memoryService,
        IOpenAiService openAi,
        IPromptCatalogService prompts,
        IPricingService pricing,
        IActivityAuditService audit,
        IAuthorizedCommandWorkflow commandWorkflow,
        IChatView chatView,
        ICommandSuggestionView suggestionView,
        ICostsView costsView,
        IConsoleShellView shell,
        ILocalizationService text,
        PersistentMemoryService persistentMemory,
        IMemoryView memoryView,
        IDatabaseService database,
        IAppGuideService appGuide,
        ILogger<AiConversationWorkflow> logger,
        SkillCatalogService? skills = null,
        SkillsAndMemoryStore? skillsAndMemory = null,
        SkillsAndMemoryWorkflow? skillsAndMemoryWorkflow = null,
        ReminderService? reminders = null,
        MemoryManagerWorkflow? memoryManagerWorkflow = null)
    {
        _memoryService = memoryService ?? throw new ArgumentNullException(nameof(memoryService));
        _openAi = openAi ?? throw new ArgumentNullException(nameof(openAi));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _pricing = pricing ?? throw new ArgumentNullException(nameof(pricing));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _commandWorkflow = commandWorkflow ?? throw new ArgumentNullException(nameof(commandWorkflow));
        _chatView = chatView ?? throw new ArgumentNullException(nameof(chatView));
        _suggestionView = suggestionView ?? throw new ArgumentNullException(nameof(suggestionView));
        _costsView = costsView ?? throw new ArgumentNullException(nameof(costsView));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _persistentMemory = persistentMemory ?? throw new ArgumentNullException(nameof(persistentMemory));
        _memoryView = memoryView ?? throw new ArgumentNullException(nameof(memoryView));
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _appGuide = appGuide ?? throw new ArgumentNullException(nameof(appGuide));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _skills = skills;
        _skillsAndMemory = skillsAndMemory;
        _skillsAndMemoryWorkflow = skillsAndMemoryWorkflow;
        _reminders = reminders;
        _memoryManagerWorkflow = memoryManagerWorkflow;
    }

    #endregion

    #region Methods

    /// <summary>Opens a query session and continues in chat when the input and output are interactive.</summary>
    /// <param name="query">The user's question.</param>
    /// <param name="settings">The active application settings.</param>
    /// <param name="renderQuery">Whether to display the user's question.</param>
    /// <param name="cancellationToken">The token used to cancel conversation work.</param>
    /// <param name="promptId">The system prompt for the conversation.</param>
    /// <param name="executionMode">The command authorization mode.</param>
    /// <param name="directModeOverride">Whether direct mode was explicitly selected for this invocation.</param>
    /// <exception cref="ArgumentException">The query is blank or a direct override uses confirmation mode.</exception>
    /// <exception cref="ArgumentNullException">The settings are null.</exception>
    /// <exception cref="ApplicationExitRequestedException">The user successfully copied a command and requested exit.</exception>
    public async Task RunQueryAsync(
        string query,
        AppSettings settings,
        bool renderQuery,
        CancellationToken cancellationToken,
        string promptId = "query-system",
        CommandExecutionMode executionMode = CommandExecutionMode.Confirm,
        bool directModeOverride = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        ArgumentNullException.ThrowIfNull(settings);

        if (directModeOverride && executionMode != CommandExecutionMode.Direct)
        {
            throw new ArgumentException("A direct-mode override requires direct execution.", nameof(directModeOverride));
        }

        var memory = new ConversationState(_memoryService.Create(settings), promptId)
        {
            ExecutionMode = executionMode,
            DirectModeOverride = directModeOverride,
            ShowSessionSummaryDuringWork = settings.ShowSessionSummaryDuringWork
        };
        await using var session = await AuditSessionScope.StartAsync(
            _audit, promptId, settings, new { invocation = promptId, executionMode }, AuditSessionOutcome.Failed, cancellationToken).ConfigureAwait(false);
        try
        {
            if (executionMode == CommandExecutionMode.Direct && settings.CommandShell != CommandShell.Cmd)
            {
                _shell.RenderNotice(_text.Text("Direct.Active"));
            }

            if (renderQuery)
            {
                _chatView.RenderMemoryHint();
                _chatView.RenderUser(query);
            }

            await SendAndOfferActionsAsync(
                session.Id,
                query,
                memory,
                settings,
                promptId,
                cancellationToken,
                classifyDisplayIntent: true,
                captureObservation: promptId == "query-system").ConfigureAwait(false);

            if (promptId == "query-system" && _suggestionView.IsInteractive)
            {
                _chatView.RenderIntro();
                session.Outcome = await RunChatLoopAsync(session.Id, memory, settings, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                session.Outcome = AuditSessionOutcome.Completed;
            }
        }
        catch (ApplicationExitRequestedException)
        {
            session.Outcome = AuditSessionOutcome.Completed;
            throw;
        }
        finally
        {
            await RenderFinalSnapshotAsync(session.Id, memory, settings).ConfigureAwait(false);
        }
    }

    /// <summary>Runs a short interactive session with slash commands and a mandatory command-authorization gate.</summary>
    /// <param name="settings">The active application settings.</param>
    /// <param name="cancellationToken">The token used to cancel conversation work.</param>
    /// <exception cref="ArgumentNullException">The settings are null.</exception>
    /// <exception cref="ApplicationExitRequestedException">The user successfully copied a command and requested exit.</exception>
    public async Task RunChatAsync(AppSettings settings, CancellationToken cancellationToken, bool practiceFirstCommand = false)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var memory = new ConversationState(_memoryService.Create(settings), "chat-system")
        {
            ExecutionMode = settings.DirectModeEnabled ? CommandExecutionMode.Direct : CommandExecutionMode.Confirm,
            ShowSessionSummaryDuringWork = settings.ShowSessionSummaryDuringWork
        };
        await using var session = await AuditSessionScope.StartAsync(
            _audit, "chat", settings, new { invocation = "chat" }, AuditSessionOutcome.Cancelled, cancellationToken).ConfigureAwait(false);
        try
        {
            _chatView.RenderIntro();

            if (practiceFirstCommand)
            {
                var practiceShell = settings.CommandShell is CommandShell.PowerShell or CommandShell.Bash
                    ? settings.CommandShell : OperatingSystem.IsWindows() ? CommandShell.PowerShell : CommandShell.Bash;
                var example = practiceShell == CommandShell.PowerShell ? "Get-ChildItem -Name | Select-Object -First 10" : "ls -1 | head -n 10";
                _shell.RenderNotice(_text.Text("Oobe.PracticeHint"));
                await _commandWorkflow.RunAsync(session.Id, example, settings with { CommandShell = practiceShell },
                    cancellationToken, CommandExecutionMode.Confirm).ConfigureAwait(false);
            }

            if (!CommandShellResolver.CanGenerate(settings.CommandShell))
                _shell.RenderWarning(_text.Text("Shell.Choose"));
            else if (memory.ExecutionMode == CommandExecutionMode.Direct && settings.CommandShell != CommandShell.Cmd)
            {
                _shell.RenderNotice(_text.Text("Direct.Active"));
            }

            if (_skillsAndMemory is not null)
            {
                var skillsAndMemory = await _skillsAndMemory.SettingsAsync(cancellationToken).ConfigureAwait(false);
                var lastRun = await _skillsAndMemory.GetAsync("last-heartbeat", cancellationToken).ConfigureAwait(false);

                if (skillsAndMemory.Enabled && skillsAndMemory.MaintenanceReminder
                    && (lastRun is null || !DateTimeOffset.TryParse(lastRun, out var last) || DateTimeOffset.UtcNow - last > TimeSpan.FromDays(7)))
                {
                    _shell.RenderNotice(_text.Text("Lab.Due"));
                }
            }

            session.Outcome = await RunChatLoopAsync(session.Id, memory, settings, cancellationToken).ConfigureAwait(false);
        }
        catch (ApplicationExitRequestedException)
        {
            session.Outcome = AuditSessionOutcome.Completed;
            throw;
        }
        finally
        {
            await RenderFinalSnapshotAsync(session.Id, memory, settings).ConfigureAwait(false);
        }
    }

    #endregion

    #region Implementation

    /// <summary>Runs user chat turns until exit while keeping every command path behind the authorization workflow.</summary>
    private async Task<AuditSessionOutcome> RunChatLoopAsync(
        string sessionId,
        ConversationState memory,
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        // A continued query now uses the chat instructions, including its first prompt's context estimate.
        memory.PromptId = "chat-system";
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (_reminders is not null)
                {
                    await _reminders.DeliverDueAsync(reminder =>
                        _shell.RenderNotice(_text.Text("Reminder.Due", reminder.DueAt.ToLocalTime()
                            .ToString("yyyy-MM-dd HH:mm zzz", System.Globalization.CultureInfo.InvariantCulture), reminder.Message)),
                        cancellationToken).ConfigureAwait(false);
                }

                var promptStatus = await CreateSessionSnapshotAsync(sessionId, memory, settings, cancellationToken).ConfigureAwait(false);
                var draft = memory.PromptDraft;
                memory.PromptDraft = null;
                var input = _chatView.ReadMessage(settings.MaxMessageCharacters, settings.PreferredName, promptStatus, draft).Trim();

                if (input.Equals("/suspend", StringComparison.OrdinalIgnoreCase))
                {
                    var results = await ReadCommandHistoryAsync(sessionId, memory, cancellationToken).ConfigureAwait(false);
                    var checkpoint = new ChatCheckpoint(memory.Memory.Snapshot().Messages, memory.Goal, settings.CommandShell,
                        settings.WorkingDirectory, results);
                    await _audit.AppendSessionEventAsync(sessionId, "chat_suspended", checkpoint, cancellationToken).ConfigureAwait(false);
                    _shell.RenderSuccess(_text.Text("Chat.Suspended"));
                    return AuditSessionOutcome.Paused;
                }

                if (input.Equals("/resume", StringComparison.OrdinalIgnoreCase))
                {
                    settings = await ResumeChatAsync(sessionId, memory, settings, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (input.Equals("/results", StringComparison.OrdinalIgnoreCase) || input.StartsWith("/results ", StringComparison.OrdinalIgnoreCase))
                {
                    var results = await ReadCommandHistoryAsync(sessionId, memory, cancellationToken).ConfigureAwait(false);
                    var selection = input[8..].Trim();
                    if (selection.Length == 0)
                        _chatView.RenderCommandHistory(results);
                    else if (int.TryParse(selection, System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var number) && number > 0 && number <= results.Count)
                        _chatView.RenderCommandHistory(results, number);
                    else
                        _shell.RenderWarning(_text.Text("Chat.ResultsSelection"));
                    continue;
                }

                if (input.Equals("/done", StringComparison.OrdinalIgnoreCase))
                {
                    _shell.RenderNotice(_text.Text(memory.Goal is null ? "Chat.GoalHelp" : "Chat.GoalDone"));
                    memory.Goal = null;
                    continue;
                }

                if (input.Equals("/goal", StringComparison.OrdinalIgnoreCase) || input.StartsWith("/goal ", StringComparison.OrdinalIgnoreCase))
                {
                    var goal = TerminalText.Safe(input[5..]).Replace('\n', ' ').Trim();
                    if (goal.Length > 320)
                    {
                        _shell.RenderWarning(_text.Text("Chat.InputTooLong", 320));
                        continue;
                    }
                    if (goal.Length != 0) memory.Goal = goal;
                    if (memory.Goal is null) _shell.RenderNotice(_text.Text("Chat.GoalHelp"));
                    else _chatView.RenderGoal(memory.Goal);
                    continue;
                }

                if (input.Equals("/exit", StringComparison.OrdinalIgnoreCase))
                {
                    return AuditSessionOutcome.Completed;
                }

                if (input.Equals("/help", StringComparison.OrdinalIgnoreCase))
                {
                    _chatView.RenderCommandGuide();
                    continue;
                }

                if (ChatWorkingDirectory.TryReadRequest(input, out var path))
                {
                    if (!string.IsNullOrEmpty(path))
                    {
                        var selected = ChatWorkingDirectory.Resolve(path, settings.WorkingDirectory, settings.CommandShell);
                        if (selected is null)
                        {
                            _shell.RenderWarning(_text.Text("Chat.DirectoryUnavailable", TerminalText.Safe(path)));
                            continue;
                        }
                        settings = settings with { WorkingDirectory = selected };
                    }
                    _shell.RenderNotice(_text.Text("Chat.CurrentDirectory", TerminalText.Safe(settings.WorkingDirectory)));
                    continue;
                }

                if (await HandleChatModeAsync(sessionId, input, memory, cancellationToken).ConfigureAwait(false)) continue;

                if (TrySelectChatShell(input, settings, out var nextSettings))
                {
                    settings = nextSettings;
                    memory.SessionShell = settings.CommandShell;
                    continue;
                }

                if (input.Equals("/clear", StringComparison.OrdinalIgnoreCase))
                {
                    memory.Memory.Clear();
                    memory.LastFailure = null;
                    memory.Goal = null;
                    memory.Guide = AppGuideContext.Empty;
                    memory.Envelope = new MemoryEnvelope(null, 0, 0);
                    await _audit.AppendSessionEventAsync(sessionId, "memory_cleared", new { }, cancellationToken).ConfigureAwait(false);
                    _shell.RenderMuted(_text.Text("Chat.Cleared"));
                    continue;
                }

                if (input.Equals("/costs", StringComparison.OrdinalIgnoreCase))
                {
                    _costsView.Render(await _pricing.GetOverviewAsync(cancellationToken).ConfigureAwait(false));
                    continue;
                }

                if (input.Equals("/status", StringComparison.OrdinalIgnoreCase)
                    || input.Equals("/context", StringComparison.OrdinalIgnoreCase))
                {
                    await RenderActiveSnapshotAsync(sessionId, memory, settings, cancellationToken, force: true).ConfigureAwait(false);
                    continue;
                }

                if (await HandleSkillsAndMemoryCommandAsync(input, settings, cancellationToken).ConfigureAwait(false)
                    || await HandleMemoryCommandAsync(input, cancellationToken).ConfigureAwait(false))
                {
                    continue;
                }

                if (!CommandShellResolver.CanGenerate(settings.CommandShell))
                {
                    _shell.RenderWarning(_text.Text("Shell.Choose"));
                    continue;
                }

                var commandSettings = settings;
                var retry = input.Equals("/retry", StringComparison.OrdinalIgnoreCase);
                if (retry && memory.LastFailure is null)
                {
                    _shell.RenderNotice(_text.Text("Command.NoRetry"));
                    continue;
                }

                if (TryParseRunCommand(input, out var command) || retry)
                {
                    if (retry && memory.LastFailure is { } failed)
                    {
                        commandSettings = settings with { CommandShell = failed.Shell, WorkingDirectory = failed.WorkingDirectory };
                        _shell.RenderNotice(_text.Text("Command.RetryContext", CommandShellResolver.Describe(failed.Shell),
                            TerminalText.Safe(failed.WorkingDirectory)));
                        try
                        {
                            command = _chatView.EditCommand(failed.Command, Math.Max(settings.MaxMessageCharacters, failed.Command.Length));
                        }
                        catch (InteractiveFlowCanceledException) { continue; }
                        if (string.IsNullOrWhiteSpace(command)) continue;
                    }

                    if (commandSettings.CommandShell == CommandShell.Cmd)
                    {
                        _shell.RenderNotice(_text.Text("Shell.CopyOnly"));
                        continue;
                    }

                    if (command.Length == 0)
                    {
                        try
                        {
                            command = _chatView.EditCommand(string.Empty, settings.MaxMessageCharacters);
                        }
                        catch (InteractiveFlowCanceledException) { continue; }
                        if (string.IsNullOrWhiteSpace(command)) continue;
                    }

                    var response = await RunCommandTurnAsync(sessionId, command, memory, commandSettings, "chat-system", cancellationToken).ConfigureAwait(false);
                    if (response is not null)
                        await OfferSuggestedActionsAsync(sessionId, response, memory, commandSettings, "chat-system",
                            cancellationToken, afterCommandExecution: true).ConfigureAwait(false);

                    continue;
                }

                if (string.IsNullOrWhiteSpace(input))
                {
                    continue;
                }

                await SendAndOfferActionsAsync(
                    sessionId,
                    input,
                    memory,
                    settings,
                    "chat-system",
                    cancellationToken,
                    classifyDisplayIntent: true,
                    captureObservation: true).ConfigureAwait(false);
            }
            catch (ConversationLimitException)
            {
                _shell.RenderError(_text.Text("Chat.ContextLimit"));
            }
        }
    }

    /// <summary>Reads a bounded window of observed results from the current and resumed parts of a conversation.</summary>
    private async Task<IReadOnlyList<CommandExecutionResult>> ReadCommandHistoryAsync(
        string sessionId, ConversationState memory, CancellationToken cancellationToken)
    {
        var current = await _database.GetChatResultsAsync(sessionId, RecentCommandLimit, cancellationToken).ConfigureAwait(false);
        return memory.RestoredResults.Concat(current).TakeLast(RecentCommandLimit).ToArray();
    }

    /// <summary>Restores an explicit checkpoint into a fresh chat using the current authorization policy.</summary>
    private async Task<AppSettings> ResumeChatAsync(string sessionId, ConversationState memory, AppSettings settings,
        CancellationToken cancellationToken)
    {
        if (memory.HasRestored || memory.Memory.Snapshot().Messages.Count > 0 || memory.Goal is not null
            || (await _database.GetChatResultsAsync(sessionId, 1, cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            _shell.RenderWarning(_text.Text("Chat.ResumeFresh"));
            return settings;
        }

        var checkpoint = await _database.GetLatestChatCheckpointAsync(cancellationToken).ConfigureAwait(false);
        if (checkpoint is null)
        {
            _shell.RenderNotice(_text.Text("Chat.NoCheckpoint"));
            return settings;
        }

        var restored = _memoryService.Create(settings);
        foreach (var message in checkpoint.Messages)
            restored.Add(message.Role, message.Content, message.IsToolOutput);

        var directory = ChatWorkingDirectory.Resolve(checkpoint.WorkingDirectory, settings.WorkingDirectory, checkpoint.Shell);
        if (directory is null)
            _shell.RenderWarning(_text.Text("Chat.DirectoryUnavailable", TerminalText.Safe(checkpoint.WorkingDirectory)));

        memory.Memory = restored;
        memory.Goal = checkpoint.Goal;
        memory.HasRestored = true;
        memory.RestoredResults = checkpoint.Results;
        memory.SessionShell = checkpoint.Shell;
        _shell.RenderSuccess(_text.Text("Chat.Resumed", checkpoint.Results.Count));
        if (memory.Goal is { } goal) _chatView.RenderGoal(goal);
        return settings with { CommandShell = checkpoint.Shell, WorkingDirectory = directory ?? settings.WorkingDirectory };
    }

    /// <summary>Sends one turn and offers its actions while retaining completed-turn cost if a follow-up fails.</summary>
    private async Task SendAndOfferActionsAsync(
        string sessionId,
        string userText,
        ConversationState memory,
        AppSettings settings,
        string promptId,
        CancellationToken cancellationToken,
        bool classifyDisplayIntent = false,
        bool captureObservation = false)
    {
        var response = await SendTurnAsync(
            sessionId, userText, memory, settings, promptId, cancellationToken, classifyDisplayIntent, captureObservation).ConfigureAwait(false);

        await OfferSuggestedActionsAsync(
            sessionId, response, memory, settings, promptId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Shares command selection, execution and result analysis while direct mode replaces single-command selection with a countdown.</summary>
    private async Task OfferSuggestedActionsAsync(
        string sessionId,
        AiResponse response,
        ConversationState memory,
        AppSettings settings,
        string promptId,
        CancellationToken cancellationToken, bool afterCommandExecution = false)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentException.ThrowIfNullOrWhiteSpace(promptId);

        if (!_suggestionView.IsInteractive)
        {
            return;
        }

        var activeResponse = response;
        var directCommands = afterCommandExecution ? 1 : 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<SuggestedCommand> suggestions = memory.ShowCommandSuggestions ? activeResponse.SuggestedCommands : [];

            if (suggestions.Count == 0)
            {
                return;
            }

            await _audit.AppendSessionEventAsync(
                sessionId,
                "command_suggestions_presented",
                new { count = suggestions.Count },
                cancellationToken).ConfigureAwait(false);
            // Count completed commands across follow-up responses so direct mode cannot loop indefinitely.
            var directStepLimitReached = memory.ExecutionMode == CommandExecutionMode.Direct
                && suggestions.Count > 0
                && directCommands >= 8;

            if (directStepLimitReached)
            {
                _shell.RenderWarning(_text.Text("Direct.StepLimit"));

                return;
            }
            var copyOnly = settings.CommandShell == CommandShell.Cmd;
            var canSelectDirectly = !copyOnly && suggestions.Count == 1 && memory.ExecutionMode == CommandExecutionMode.Direct
                && (directCommands == 0 || memory.Goal is not null);
            var selection = canSelectDirectly
                ? new CommandSuggestionDecision(CommandSuggestionAction.SelectCommand, suggestions[0])
                : _suggestionView.Select(suggestions, copyOnly, canInsertDraft: promptId is "chat-system" or "query-system");

            switch (selection.Action)
            {
                case CommandSuggestionAction.DoNotExecute:
                    await _audit.AppendSessionEventAsync(
                        sessionId,
                        "command_suggestion_declined",
                        new { count = suggestions.Count },
                        cancellationToken).ConfigureAwait(false);
                    return;
                case CommandSuggestionAction.Copy when selection.SuggestedCommand is not null:
                    var copied = ResolveSuggestedCommand(suggestions, selection.SuggestedCommand);
                    await _audit.AppendSessionEventAsync(sessionId, "command_suggestion_copied",
                        new { copied.Label, shell = settings.CommandShell }, cancellationToken).ConfigureAwait(false);
                    return;
                case CommandSuggestionAction.InsertDraft when selection.SuggestedCommand is not null:
                    var staged = ResolveSuggestedCommand(suggestions, selection.SuggestedCommand);
                    var draft = "/run " + staged.Command;
                    if (draft.Length > settings.MaxMessageCharacters)
                        _shell.RenderWarning(_text.Text("Chat.InputTooLong", settings.MaxMessageCharacters));
                    else
                        memory.PromptDraft = draft;
                    return;
                case CommandSuggestionAction.SelectCommand when selection.SuggestedCommand is not null:
                    var command = ResolveSuggestedCommand(suggestions, selection.SuggestedCommand);
                    await _audit.AppendSessionEventAsync(
                        sessionId,
                        "command_suggestion_selected",
                        new { command.Label },
                        cancellationToken).ConfigureAwait(false);
                    var next = await RunCommandTurnAsync(sessionId, command.Command, memory, settings, promptId, cancellationToken).ConfigureAwait(false);
                    if (next is null) return;
                    activeResponse = next;
                    directCommands++;
                    continue;
                default:
                    throw new InvalidOperationException("The command suggestion view returned an unsupported action.");
            }
        }
    }

    /// <summary>Runs typed commands, edited retries and model suggestions through one review and evidence turn.</summary>
    private async Task<AiResponse?> RunCommandTurnAsync(string sessionId, string command, ConversationState memory,
        AppSettings settings, string promptId, CancellationToken cancellationToken)
    {
        var followUp = await _commandWorkflow.RunAsync(sessionId, command, settings, cancellationToken,
            memory.ExecutionMode).ConfigureAwait(false);
        if (followUp is null) return null;

        if (followUp.Failure is { } failed)
        {
            memory.LastFailure = failed;
            if (_suggestionView.IsInteractive) _shell.RenderNotice(_text.Text("Command.RetryHint"));
        }
        var response = await SendTurnAsync(sessionId, followUp.Text, memory, settings, promptId, cancellationToken,
            commandResult: followUp.Result).ConfigureAwait(false);
        return followUp.AwaitingTerminal ? null : response;
    }

    /// <summary>Confirms that a view decision refers to a command emitted by the current parsed model response.</summary>
    private static SuggestedCommand ResolveSuggestedCommand(
        IReadOnlyList<SuggestedCommand> suggestions,
        SuggestedCommand selected) => suggestions.SingleOrDefault(candidate =>
            string.Equals(candidate.Label, selected.Label, StringComparison.Ordinal)
            && string.Equals(candidate.Command, selected.Command, StringComparison.Ordinal))
        ?? throw new InvalidOperationException("The selected command was not part of the current model response.");

    #endregion

    #region Methods

    /// <summary>Runs the YAML diagnostic prompt and renders its localized response status.</summary>
    public async Task RunConnectionTestAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _shell.RenderSectionTitle(_text.Text("Test.Title"));
        var prompt = await _prompts.GetAsync("connection-test", cancellationToken).ConfigureAwait(false);
        _chatView.RenderUser(prompt.ResolveText(_text.Language));
        var result = await _shell.RunWithStatusAsync(
            _text.Text("Status.Thinking"),
            () => _openAi.TestConnectionAsync(settings, _text.Language, cancellationToken)).ConfigureAwait(false);
        _chatView.RenderAssistant(result.Response.Text, animate: true, cancellationToken, settings.AssistantName);
        _shell.RenderSuccess(_text.Text("Test.Success", result.Response.ElapsedMilliseconds));
        RenderTurnSnapshot(result.Response, settings, result.Response.EstimatedCostUsd ?? 0m, SessionSummaryTiming.WorkflowEnd);
    }

    #endregion

    #region Implementation

    /// <summary>Adds one bounded user turn, calls OpenAI, renders the parsed answer, and updates the session snapshot.</summary>
    private async Task<AiResponse> SendTurnAsync(
        string sessionId,
        string userText,
        ConversationState memory,
        AppSettings settings,
        string promptId,
        CancellationToken cancellationToken,
        bool classifyDisplayIntent = false,
        bool captureObservation = false,
        CommandExecutionResult? commandResult = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(promptId);
        var captureRevision = captureObservation && _skillsAndMemory is not null
            ? await _skillsAndMemory.RevisionAsync(cancellationToken).ConfigureAwait(false) : null;

        if (userText.Length > settings.MaxMessageCharacters)
        {
            throw new ConversationLimitException(_text.Text("Chat.InputTooLong", settings.MaxMessageCharacters));
        }

        var envelope = await PrepareMemoryAsync(
            sessionId, memory, settings, promptId, userText, cancellationToken, pendingMessage: userText).ConfigureAwait(false);

        if (envelope.Skills.Count > 0)
        {
            _shell.RenderActiveSkills(envelope.Skills);
        }

        foreach (var warning in envelope.SkillWarnings)
        {
            _shell.RenderWarning(warning);
        }

        var update = memory.Memory.Add("user", userText, commandResult is not null);
        await AuditPruningAsync(sessionId, update.PrunedMessages, cancellationToken).ConfigureAwait(false);
        var response = await _shell.RunWithStatusAsync(
            _text.Text("Status.Thinking"),
            () => SendWithDisplayIntentAsync(sessionId, memory, settings, promptId, envelope, userText,
                classifyDisplayIntent, cancellationToken)).ConfigureAwait(false);
        memory.LastResponse = response;
        var assistantUpdate = memory.Memory.Add("assistant", response.Text);
        if (commandResult is { State: CommandRunState.Failed })
        {
            var stream = string.IsNullOrWhiteSpace(commandResult.StandardError) ? "STDOUT" : "STDERR";
            var captured = stream == "STDERR" ? commandResult.StandardError : commandResult.StandardOutput;
            var lines = captured.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var observed = lines.FirstOrDefault(line => response.Text.Contains(line, StringComparison.Ordinal)) ?? lines.LastOrDefault();
            if (observed is not null)
                _shell.RenderNotice(_text.Text("Command.Evidence", stream, TerminalText.Safe(TerminalText.ClipMiddle(observed, 240))));
        }
        _chatView.RenderAssistant(response.Text, animate: true, cancellationToken, settings.AssistantName);
        if (memory.Goal is { } goal && response.GoalEvidence is { Length: > 0 } excerpt
            && commandResult is { ExitCode: 0, TimedOut: false, Cancelled: false, OutputTruncated: false }
            && userText.Contains(excerpt, StringComparison.Ordinal)
            && (commandResult.StandardOutput.Contains(excerpt, StringComparison.Ordinal)
                || commandResult.StandardError.Contains(excerpt, StringComparison.Ordinal)))
        {
            _chatView.RenderGoal(goal, excerpt);
        }

        if (captureObservation && _skillsAndMemory is not null)
        {
            await _skillsAndMemory.CaptureAsync(sessionId, userText, cancellationToken, captureRevision).ConfigureAwait(false);
        }

        await AuditPruningAsync(sessionId, assistantUpdate.PrunedMessages, cancellationToken).ConfigureAwait(false);
        await RenderActiveSnapshotAsync(sessionId, memory, settings, cancellationToken).ConfigureAwait(false);

        return response;
    }

    /// <summary>Classifies direct user requests before answering so supported global preferences persist only after a successful turn.</summary>
    /// <param name="sessionId">Session receiving the provider and preference audit records.</param>
    /// <param name="memory">Current conversation context and session presentation state.</param>
    /// <param name="settings">Preferences used for the request.</param>
    /// <param name="promptId">Versioned conversational prompt to use.</param>
    /// <param name="envelope">Selected memories and skills for this turn.</param>
    /// <param name="userText">Direct user request, without recalled or generated content.</param>
    /// <param name="classifyDisplayIntent">Whether this request may change display preferences.</param>
    /// <param name="cancellationToken">Cancels provider and persistence operations.</param>
    /// <exception cref="OpenAiRequestException">The provider or preference contract failed.</exception>
    /// <exception cref="OperationCanceledException">The turn was cancelled.</exception>
    private async Task<AiResponse> SendWithDisplayIntentAsync(
        string sessionId,
        ConversationState memory,
        AppSettings settings,
        string promptId,
        MemoryEnvelope envelope,
        string userText,
        bool classifyDisplayIntent,
        CancellationToken cancellationToken)
    {
        if (!classifyDisplayIntent)
        {
            return await SendWithGuideAsync(sessionId, memory, settings, promptId, envelope, userText,
                cancellationToken).ConfigureAwait(false);
        }

        // Past chat and tool output don't get to change display preferences.
        var classification = await _openAi.SendAsync("chat-display-intent", sessionId,
            [new ChatMessage("user", userText)], settings with { ReasoningEffort = "low", OutputDetail = "compact" },
            _text.Language, cancellationToken).ConfigureAwait(false);
        memory.LastResponse = classification with { TurnCostUsd = classification.EstimatedCostUsd };
        var intent = ChatDisplayIntentParser.Parse(classification.Text, classification.HttpStatusCode);
        var response = classification with { TurnCostUsd = classification.EstimatedCostUsd };

        if (intent.ContinueChat)
        {
            var answer = await SendWithGuideAsync(sessionId, memory, settings, promptId, envelope, userText,
                cancellationToken).ConfigureAwait(false);
            response = answer with
            {
                RequestCount = classification.RequestCount + answer.RequestCount,
                TurnCostUsd = classification.EstimatedCostUsd.HasValue && answer.TurnCostUsd.HasValue
                    ? classification.EstimatedCostUsd.Value + answer.TurnCostUsd.Value
                    : null
            };
        }

        // Save a display change only after the answer succeeds.
        var confirmation = await ApplyDisplayIntentAsync(sessionId, memory, intent, cancellationToken).ConfigureAwait(false);

        if (!intent.ContinueChat)
        {
            return response with { Text = confirmation };
        }

        if (confirmation.Length == 0)
        {
            return response;
        }

        return response with { Text = $"{confirmation}\n\n{response.Text}" };
    }

    /// <summary>Persists validated global preferences while retaining command-suggestion visibility for this chat only.</summary>
    private async Task<string> ApplyDisplayIntentAsync(
        string sessionId,
        ConversationState memory,
        ChatDisplayIntent intent,
        CancellationToken cancellationToken)
    {
        if (!intent.HasChanges)
        {
            return string.Empty;
        }

        bool? defaultDirect = intent.Execution is { SaveAsDefault: true } saved ? saved.Mode == CommandExecutionMode.Direct : null;
        if (intent.ShowSessionSummary.HasValue || defaultDirect.HasValue)
            await _database.UpdateChatPreferencesAsync(intent.ShowSessionSummary, defaultDirect, cancellationToken).ConfigureAwait(false);

        var confirmations = new List<string>();

        if (intent.ShowSessionSummary is { } showSummary)
        {
            memory.ShowSessionSummaryDuringWork = showSummary;
            confirmations.Add(_text.Text(showSummary ? "Chat.SessionSummaryShown" : "Chat.SessionSummaryHidden"));
        }

        if (intent.Execution is { } preference)
        {
            confirmations.Add(ApplyExecutionPreference(memory, preference));
        }

        if (intent.ShowCommandSuggestions is { } showCommands)
        {
            memory.ShowCommandSuggestions = showCommands;
            confirmations.Add(_text.Text(showCommands ? "Chat.CommandSuggestionsShown" : "Chat.CommandSuggestionsHidden"));
        }

        await _audit.AppendSessionEventAsync(sessionId, "chat_display_changed", new
        {
            showSessionSummaryDuringWork = memory.ShowSessionSummaryDuringWork,
            showCommandSuggestions = memory.ShowCommandSuggestions,
            executionMode = memory.ExecutionMode.ToString(),
            directModeOverride = memory.DirectModeOverride
        }, cancellationToken).ConfigureAwait(false);
        var icon = TerminalTheme.IconPrefix(_shell.Options, "✅", "+");

        return string.Join("\n\n", confirmations.Select(confirmation => icon + confirmation));
    }

    /// <summary>Reflects the selected execution scope in the active session and its confirmation text.</summary>
    private string ApplyExecutionPreference(ConversationState memory, ChatExecutionPreference preference)
    {
        var direct = preference.Mode == CommandExecutionMode.Direct;
        if (preference.SaveAsDefault && memory.DirectModeOverride && !direct)
            return _text.Text("Chat.ExecutionConfirmationSavedForLater");
        if (!preference.SaveAsDefault) memory.DirectModeOverride = false;
        memory.ExecutionMode = preference.Mode;
        return preference.SaveAsDefault
            ? _text.Text(direct ? "Chat.DirectExecutionEnabled" : "Chat.ExecutionConfirmationRequired")
            : _text.Text("Chat.SessionMode", _text.Text(direct ? "Chat.ModeAuto" : "Chat.ModeAsk"));
    }

    /// <summary>Resolves at most one bounded guide request per turn and retains each completed call's cost immediately.</summary>
    private async Task<AiResponse> SendWithGuideAsync(
        string sessionId,
        ConversationState memory,
        AppSettings settings,
        string promptId,
        MemoryEnvelope envelope,
        string userText,
        CancellationToken cancellationToken)
    {
        var first = await _openAi.SendAsync(promptId, sessionId,
            CombineMessages(envelope, memory.Memory.Snapshot().Messages, memory.Goal), settings, _text.Language,
            cancellationToken, memory.Guide).ConfigureAwait(false);
        memory.LastResponse = first with { TurnCostUsd = first.EstimatedCostUsd };

        if (first.GuideTopics.Count == 0)
        {
            return first with { TurnCostUsd = first.EstimatedCostUsd };
        }

        if (promptId is not ("chat-system" or "query-system")
            || first.GuideTopics.All(topic => memory.Guide.Topics.Contains(topic, StringComparer.Ordinal)))
        {
            throw new OpenAiRequestException("The AI requested an unavailable or already supplied app guide.",
                "invalid_app_guide_request", first.HttpStatusCode);
        }

        var combinedTopics = memory.Guide.Topics.Concat(first.GuideTopics).Distinct(StringComparer.Ordinal).ToArray();
        var topics = combinedTopics.Length <= AppGuideService.MaxTopics ? combinedTopics : first.GuideTopics;
        var previousGuide = memory.Guide;
        var guide = await _appGuide.LoadAsync(topics, _text.Language, cancellationToken).ConfigureAwait(false);
        memory.Guide = guide;
        try
        {
            // Rebudget before sending the chapters, keeping the current question while dropping complete older turns.
            envelope = await PrepareMemoryAsync(sessionId, memory, settings, promptId, userText,
                cancellationToken, pendingMessage: userText).ConfigureAwait(false);
        }
        catch
        {
            memory.Guide = previousGuide;
            throw;
        }

        await _audit.AppendSessionEventAsync(sessionId, "app_guide_loaded",
            new { topics = guide.Topics, estimatedSystemTokens = guide.Tokens }, cancellationToken).ConfigureAwait(false);
        var final = await _openAi.SendAsync(promptId, sessionId,
            CombineMessages(envelope, memory.Memory.Snapshot().Messages, memory.Goal), settings, _text.Language,
            cancellationToken, guide).ConfigureAwait(false);
        var completed = final with
        {
            RequestCount = 2,
            TurnCostUsd = first.EstimatedCostUsd.HasValue && final.EstimatedCostUsd.HasValue
                ? first.EstimatedCostUsd.Value + final.EstimatedCostUsd.Value
                : null
        };
        memory.LastResponse = completed;

        if (final.GuideTopics.Count != 0)
        {
            throw new OpenAiRequestException("The AI requested another guide instead of completing its answer.",
                "app_guide_round_limit", final.HttpStatusCode);
        }

        return completed;
    }

    /// <summary>Records context-pruning activity only when the active memory actually changed.</summary>
    private async Task AuditPruningAsync(string sessionId, int prunedMessages, CancellationToken cancellationToken)
    {
        if (prunedMessages <= 0)
        {
            return;
        }

        _chatView.RenderMemoryPruned(prunedMessages);
        await _audit.AppendSessionEventAsync(
            sessionId,
            "memory_pruned",
            new { prunedMessages },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads selected notes once into a bounded low-trust YAML envelope without adding them to conversation history.</summary>
    private async Task<MemoryEnvelope> LoadMemoryEnvelopeAsync(string query, CancellationToken cancellationToken)
    {
        if (_skillsAndMemory is not null
            && !(await _skillsAndMemory.SettingsAsync(cancellationToken).ConfigureAwait(false)).Enabled)
        {
            return new MemoryEnvelope(null, 0, 0);
        }

        var selection = await _persistentMemory.SelectAsync(query, cancellationToken).ConfigureAwait(false);
        var notes = selection.Memories.ToList();
        var template = notes.Count == 0 ? string.Empty
            : (await _prompts.GetAsync("memory-context", cancellationToken).ConfigureAwait(false)).ResolveText(_text.Language);
        var memoryText = string.Empty;

        // Selection ranks the notes; discard the lowest-priority tail until the serialized envelope fits.
        while (notes.Count > 0)
        {
            var payload = JsonSerializer.Serialize(notes.Select(note => note.Text), MemoryJsonOptions);
            var message = new ChatMessage("user", template.Replace("{memories}", payload, StringComparison.Ordinal));
            var tokens = ContextTokenEstimator.Messages([message]);

            if (tokens <= 800)
            {
                memoryText = message.Content;
                break;
            }

            notes.RemoveAt(notes.Count - 1);
        }

        var skillWarnings = new List<string>();
        var selectedSkills = _skills is null ? [] : await _skills.SelectAsync(query, cancellationToken, skillWarnings).ConfigureAwait(false);
        var combined = memoryText;

        if (selectedSkills.Count > 0)
        {
            combined += "\n\n" + await _skills!.ContextAsync(selectedSkills, cancellationToken).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(combined))
        {
            return new MemoryEnvelope(null, 0, 0) { SkillWarnings = skillWarnings };
        }

        var envelopeMessage = new ChatMessage("user", combined.Trim());
        var envelopeTokens = ContextTokenEstimator.Messages([envelopeMessage]);

        // The combined budget includes both recalled notes and skill instructions.
        if (envelopeTokens > 3200)
        {
            throw new ConversationLimitException(_text.Text("Chat.ContextLimit"));
        }

        return new MemoryEnvelope(envelopeMessage, notes.Count, envelopeTokens) { Skills = selectedSkills, SkillWarnings = skillWarnings };
    }

    /// <summary>Reserves actual populated instructions and recalled notes before pruning the recent-turn window.</summary>
    private async Task<MemoryEnvelope> PrepareMemoryAsync(
        string sessionId,
        ConversationState memory,
        AppSettings settings,
        string promptId,
        string query,
        CancellationToken cancellationToken,
        string? pendingMessage = null)
    {
        var envelope = await LoadMemoryEnvelopeAsync(query, cancellationToken).ConfigureAwait(false);
        var baseline = await _openAi.EstimateContextAsync(
            promptId, CombineMessages(envelope, [], memory.Goal), settings, _text.Language, cancellationToken, memory.Guide).ConfigureAwait(false);
        var pendingTokens = pendingMessage is null
            ? 0
            : ContextTokenEstimator.Messages([new ChatMessage("user", pendingMessage)]);

        var requiredInputTokens = baseline.InputTokens + pendingTokens;

        if (requiredInputTokens > baseline.InputBudgetTokens)
        {
            throw new ConversationLimitException(_text.Text("Input.ContextBudget",
                requiredInputTokens, baseline.InputBudgetTokens, baseline.ReservedOutputTokens));
        }

        // Only the budget left after fixed instructions is available for recent conversation turns.
        var conversationTokenBudget = baseline.InputBudgetTokens - baseline.InputTokens;
        var update = memory.Memory.SetTokenBudget(conversationTokenBudget);
        await AuditPruningAsync(sessionId, update.PrunedMessages, cancellationToken).ConfigureAwait(false);
        memory.PromptId = promptId;
        memory.Envelope = envelope;

        return envelope;
    }

    /// <summary>Prepends recalled data exactly once while keeping the latest user message last for provider accounting.</summary>
    private static IReadOnlyList<ChatMessage> CombineMessages(MemoryEnvelope envelope, IReadOnlyList<ChatMessage> messages, string? goal)
    {
        IReadOnlyList<ChatMessage> history = envelope.Message is null ? messages : [envelope.Message, .. messages];
        return goal is null ? history : [new ChatMessage("user", "/goal " + goal) { IsActiveGoal = true }, .. history];
    }

    #endregion

    #region Types

    /// <summary>Tracks the memory and selected prompt for one active conversation.</summary>
    private sealed class ConversationState(ConversationMemory memory, string promptId)
    {

        #region Properties

        public ConversationMemory Memory { get; set; } = memory;

        public IReadOnlyList<CommandExecutionResult> RestoredResults { get; set; } = [];

        public bool HasRestored { get; set; }

        public string? Goal { get; set; }

        public FailedCommand? LastFailure { get; set; }

        public string? PromptDraft { get; set; }

        public CommandShell? SessionShell { get; set; }

        public CommandExecutionMode ExecutionMode { get; set; }

        public bool DirectModeOverride { get; set; }

        public AiResponse? LastResponse { get; set; }

        public string PromptId { get; set; } = promptId;

        public AppGuideContext Guide { get; set; } = AppGuideContext.Empty;

        public MemoryEnvelope Envelope { get; set; } = new(null, 0, 0);

        public bool ShowSessionSummaryDuringWork { get; set; }

        public bool ShowCommandSuggestions { get; set; } = true;

        #endregion

    }

    /// <summary>Carries bounded recalled notes and selected skills outside conversation history.</summary>
    private sealed record MemoryEnvelope(ChatMessage? Message, int Count, long Tokens)
    {

        #region Properties

        public IReadOnlyList<SkillDefinition> Skills { get; init; } = [];
        public IReadOnlyList<string> SkillWarnings { get; init; } = [];

        #endregion

    }

    #endregion

}
