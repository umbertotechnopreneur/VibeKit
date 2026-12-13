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

    private readonly ConversationSessionService _sessions;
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
    private readonly IProviderUsageStore _database;
    private readonly ConversationTurnService _turns;
    private readonly ILogger<AiConversationWorkflow> _logger;
    private readonly SkillsAndMemoryStore? _skillsAndMemory;
    private readonly SkillsAndMemoryWorkflow? _skillsAndMemoryWorkflow;
    private readonly ReminderService? _reminders;
    private readonly MemoryManagerWorkflow? _memoryManagerWorkflow;

    #endregion

    #region Initialization

    /// <summary>Connects query and chat sessions to the model, local data, and terminal output.</summary>
    public AiConversationWorkflow(
        ConversationSessionService sessions,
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
        IProviderUsageStore database,
        ConversationTurnService turns,
        ILogger<AiConversationWorkflow> logger,
        SkillsAndMemoryStore? skillsAndMemory = null,
        SkillsAndMemoryWorkflow? skillsAndMemoryWorkflow = null,
        ReminderService? reminders = null,
        MemoryManagerWorkflow? memoryManagerWorkflow = null)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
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
        _turns = turns ?? throw new ArgumentNullException(nameof(turns));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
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

        await using var session = await AuditSessionScope.StartAsync(
            _audit, promptId, settings, new { invocation = promptId, executionMode }, AuditSessionOutcome.Failed, cancellationToken).ConfigureAwait(false);
        var memory = _sessions.Create(session.Id, settings, promptId, executionMode, directModeOverride);
        try
        {
            if (executionMode == CommandExecutionMode.Direct && settings.CommandShell != CommandShell.Cmd)
            {
                _shell.RenderNotice(_text.Text("Direct.Active"));
            }

            if (promptId == "query-system" && _suggestionView.IsInteractive) _chatView.RenderIntro();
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
        await using var session = await AuditSessionScope.StartAsync(
            _audit, "chat", settings, new { invocation = "chat" }, AuditSessionOutcome.Cancelled, cancellationToken).ConfigureAwait(false);
        var memory = _sessions.Create(session.Id, settings, "chat-system",
            settings.DirectModeEnabled ? CommandExecutionMode.Direct : CommandExecutionMode.Confirm);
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
        ConversationSession memory,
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

                var promptStatus = await ReadPromptStatusAsync(sessionId, memory, settings, cancellationToken).ConfigureAwait(false);
                var draft = memory.PromptDraft;
                memory.PromptDraft = null;
                var input = _chatView.ReadMessage(settings.MaxMessageCharacters, settings.PreferredName, promptStatus, draft).Trim();

                if (input.Equals("/suspend", StringComparison.OrdinalIgnoreCase))
                {
                    await _sessions.SuspendAsync(memory, settings, cancellationToken).ConfigureAwait(false);
                    _shell.RenderSuccess(_text.Text("Chat.Suspended"));
                    return AuditSessionOutcome.Paused;
                }

                if (input.Equals("/resume", StringComparison.OrdinalIgnoreCase))
                {
                    settings = await ResumeChatAsync(memory, settings, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (input.Equals("/results", StringComparison.OrdinalIgnoreCase) || input.StartsWith("/results ", StringComparison.OrdinalIgnoreCase))
                {
                    var results = await _sessions.ReadResultsAsync(memory, cancellationToken).ConfigureAwait(false);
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
                    _shell.RenderNotice(_text.Text(ConversationSessionService.CompleteGoal(memory) ? "Chat.GoalDone" : "Chat.GoalHelp"));
                    continue;
                }

                if (input.Equals("/goal", StringComparison.OrdinalIgnoreCase) || input.StartsWith("/goal ", StringComparison.OrdinalIgnoreCase))
                {
                    if (!ConversationSessionService.TrySetGoal(memory, input[5..]))
                    {
                        _shell.RenderWarning(_text.Text("Chat.InputTooLong", ConversationSessionService.MaxGoalLength));
                        continue;
                    }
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

                if (await HandleChatModeAsync(input, memory, cancellationToken).ConfigureAwait(false)) continue;

                if (TrySelectChatShell(input, settings, out var nextSettings))
                {
                    settings = nextSettings;
                    memory.SessionShell = settings.CommandShell;
                    continue;
                }

                if (input.Equals("/clear", StringComparison.OrdinalIgnoreCase))
                {
                    await _sessions.ClearAsync(memory, cancellationToken).ConfigureAwait(false);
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
                var retryCommand = retry ? ConversationSessionService.GetRetry(memory, settings) : null;
                if (retry && retryCommand is null)
                {
                    _shell.RenderNotice(_text.Text("Command.NoRetry"));
                    continue;
                }

                if (TryParseRunCommand(input, out var command) || retry)
                {
                    if (retryCommand is { } previous)
                    {
                        commandSettings = previous.Settings;
                        _shell.RenderNotice(_text.Text("Command.RetryContext", CommandShellResolver.Describe(commandSettings.CommandShell),
                            TerminalText.Safe(commandSettings.WorkingDirectory)));
                        try
                        {
                            command = _chatView.EditCommand(previous.Command, Math.Max(settings.MaxMessageCharacters, previous.Command.Length));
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

    /// <summary>Renders the result of restoring a checkpoint and returns the effective settings for the next prompt.</summary>
    private async Task<AppSettings> ResumeChatAsync(ConversationSession memory, AppSettings settings, CancellationToken cancellationToken)
    {
        var result = await _sessions.ResumeAsync(memory, settings, cancellationToken).ConfigureAwait(false);
        switch (result.Status)
        {
            case ConversationResumeStatus.SessionHasActivity:
                _shell.RenderWarning(_text.Text("Chat.ResumeFresh"));
                break;
            case ConversationResumeStatus.CheckpointMissing:
                _shell.RenderNotice(_text.Text("Chat.NoCheckpoint"));
                break;
            case ConversationResumeStatus.DirectoryUnavailable:
                _shell.RenderWarning(_text.Text("Chat.DirectoryUnavailable", TerminalText.Safe(result.UnavailableDirectory!)));
                break;
            case ConversationResumeStatus.Restored:
                _shell.RenderSuccess(_text.Text("Chat.Resumed", memory.RestoredResults.Count));
                if (memory.Goal is { } goal) _chatView.RenderGoal(goal);
                break;
            default:
                throw new InvalidOperationException("The conversation returned an unsupported resume status.");
        }
        return result.Settings;
    }

    /// <summary>Sends one turn and offers its actions while retaining completed-turn cost if a follow-up fails.</summary>
    private async Task SendAndOfferActionsAsync(
        string sessionId,
        string userText,
        ConversationSession memory,
        AppSettings settings,
        string promptId,
        CancellationToken cancellationToken,
        bool classifyDisplayIntent = false,
        bool captureObservation = false)
    {
        var response = await SendTurnAsync(
            userText, memory, settings, promptId, cancellationToken, classifyDisplayIntent, captureObservation).ConfigureAwait(false);

        await OfferSuggestedActionsAsync(
            sessionId, response, memory, settings, promptId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Shares command selection, execution and result analysis while direct mode replaces single-command selection with a countdown.</summary>
    private async Task OfferSuggestedActionsAsync(
        string sessionId,
        AiResponse response,
        ConversationSession memory,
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
        var selectedIndex = 0;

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
            var interpreter = CommandShellResolver.ForGeneration(settings.CommandShell, _text.Language);
            var copyOnly = interpreter == CommandShell.Cmd;
            var canStage = promptId is "chat-system" or "query-system";
            var canSelectDirectly = !copyOnly && suggestions.Count == 1 && memory.ExecutionMode == CommandExecutionMode.Direct
                && (directCommands == 0 || memory.Goal is not null);
            /// <summary>Assesses each preview locally. Only the selected command goes through full review.</summary>
            CommandRiskAssessment LocalPreview(SuggestedCommand suggestion)
            {
                var assessment = copyOnly
                    ? new CommandRiskAssessment(0, CommandRiskLevel.Unknown, "", false, null) { Shell = interpreter }
                    : CommandRiskAssessmentService.AssessLocally(suggestion.Command, _text.Language, interpreter);
                return assessment with { WorkingDirectory = settings.WorkingDirectory };
            }
            var selection = canSelectDirectly
                ? new CommandSuggestionDecision(CommandSuggestionAction.SelectCommand, suggestions[0])
                : _suggestionView.Select(suggestions, suggestions.Select(LocalPreview).ToArray(), copyOnly, canStage,
                    selectedIndex, cancellationToken);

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
                case CommandSuggestionAction.InsertDraft when canStage && !copyOnly && selection.SuggestedCommand is not null:
                    var staged = ResolveSuggestedCommand(suggestions, selection.SuggestedCommand);
                    StageCommand(memory, settings, staged.Command);
                    return;
                case CommandSuggestionAction.SelectCommand or CommandSuggestionAction.Edit when !copyOnly && selection.SuggestedCommand is not null:
                    var command = ResolveSuggestedCommand(suggestions, selection.SuggestedCommand);
                    selectedIndex = suggestions.ToList().IndexOf(command);
                    var candidate = command.Command;
                    if (selection.Action == CommandSuggestionAction.Edit)
                    {
                        candidate = _chatView.EditCommand(candidate, Math.Max(settings.MaxMessageCharacters, candidate.Length));
                        if (string.IsNullOrWhiteSpace(candidate)) continue;
                    }
                    await _audit.AppendSessionEventAsync(
                        sessionId,
                        "command_suggestion_selected",
                        new { command.Label },
                        cancellationToken).ConfigureAwait(false);
                    var request = new ChatCommandRequest(canStage ? value => StageCommand(memory, settings, value) : null,
                        ConfirmOnce: !canSelectDirectly,
                        Page: canSelectDirectly ? null : new CommandPage(command.Label, selectedIndex, suggestions.Count));
                    var next = await RunCommandTurnAsync(sessionId, candidate, memory, settings, promptId, cancellationToken, request).ConfigureAwait(false);
                    if (request.ReturnToPicker) continue;
                    if (next is null) return;
                    activeResponse = next;
                    selectedIndex = 0;
                    directCommands++;
                    continue;
                default:
                    throw new InvalidOperationException("The command suggestion view returned an unsupported action.");
            }
        }
    }

    /// <summary>Stages the exact command in the next editable prompt without going through the clipboard.</summary>
    private void StageCommand(ConversationSession memory, AppSettings settings, string command)
    {
        var draft = "/run " + command;
        if (CommandInput.HasUnsafeControls(command)) _shell.RenderWarning(_text.Text("Command.BadPaste"));
        else if (draft.Length > settings.MaxMessageCharacters)
            _shell.RenderWarning(_text.Text("Chat.InputTooLong", settings.MaxMessageCharacters));
        else memory.PromptDraft = draft;
    }

    /// <summary>Runs typed commands, edited retries and model suggestions through one review and evidence turn.</summary>
    private async Task<AiResponse?> RunCommandTurnAsync(string sessionId, string command, ConversationSession memory,
        AppSettings settings, string promptId, CancellationToken cancellationToken, ChatCommandRequest? request = null)
    {
        // Advisory review can add provider usage even if the user declines execution.
        _pendingPromptStatus.Remove(memory);
        request ??= new ChatCommandRequest(value => StageCommand(memory, settings, value));
        CommandFollowUp? followUp;
        while (true)
        {
            followUp = await _commandWorkflow.RunAsync(sessionId, command, settings, cancellationToken,
                memory.ExecutionMode, request).ConfigureAwait(false);
            if (followUp is null) return null;
            if (followUp.Failure is not { } failed) break;
            memory.LastFailure = failed;
            if (followUp.AwaitingTerminal || request.Recovery == CommandFailureAction.Analyze) break;
            if (request.Recovery == CommandFailureAction.Dismiss) return null;
            if (request.Recovery == CommandFailureAction.Draft)
            {
                request.StageDraft?.Invoke(failed.Command);
                return null;
            }
            var retry = ConversationSessionService.GetRetry(memory, settings);
            if (retry is null) return null;
            command = retry.Command;
            settings = retry.Settings;
            if (request.Recovery == CommandFailureAction.Edit)
            {
                try { command = _chatView.EditCommand(command, Math.Max(settings.MaxMessageCharacters, command.Length)); }
                catch (InteractiveFlowCanceledException) { return null; }
                if (string.IsNullOrWhiteSpace(command)) return null;
            }
            request = new ChatCommandRequest(request.StageDraft, ConfirmOnce: true);
        }
        var response = await SendTurnAsync(followUp.Text, memory, settings, promptId, cancellationToken,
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
            () => _openAi.TestConnectionAsync(settings, _text.Language, cancellationToken), compact: true).ConfigureAwait(false);
        _chatView.RenderAssistant(result.Response.Text, animate: true, cancellationToken, settings.AssistantName);
        _shell.RenderSuccess(_text.Text("Test.Success", result.Response.ElapsedMilliseconds));
        RenderTurnSnapshot(result.Response, settings, result.Response.EstimatedCostUsd ?? 0m, SessionSummaryTiming.WorkflowEnd);
    }

    #endregion

    #region Implementation

    /// <summary>Adds one bounded user turn, calls OpenAI, renders the parsed answer, and updates the session snapshot.</summary>
    private async Task<AiResponse> SendTurnAsync(
        string userText,
        ConversationSession memory,
        AppSettings settings,
        string promptId,
        CancellationToken cancellationToken,
        bool classifyDisplayIntent = false,
        bool captureObservation = false,
        CommandExecutionResult? commandResult = null)
    {
        var request = new ConversationTurnRequest(userText, settings, promptId,
            classifyDisplayIntent, captureObservation, commandResult);
        var feedback = new TerminalConversationTurnFeedback(_chatView, _shell, _text, settings.AssistantName, memory.Goal, cancellationToken);
        var result = await _turns.RunAsync(memory, request, cancellationToken, feedback).ConfigureAwait(false);
        await RenderActiveSnapshotAsync(memory.Id, memory, settings, cancellationToken).ConfigureAwait(false);
        return result.Response with { Text = result.Text };
    }

    #endregion
}
