// SPDX-License-Identifier: MIT

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using HelpMe.Models;
using HelpMe.Services;

namespace HelpMe.Application;

/// <summary>Supplies a user message or previously prepared command evidence for a single turn.</summary>
public sealed record ConversationTurnRequest(string Text, AppSettings Settings, string PromptId,
    bool ClassifyDisplayIntent = false, bool CaptureObservation = false, CommandExecutionResult? CommandResult = null);

/// <summary>Describes a command output excerpt cited by the assistant.</summary>
public sealed record ConversationCommandEvidence(string Stream, string Text);

/// <summary>Returns the provider result and the application notices associated with this turn.</summary>
public sealed record ConversationTurnResult(AiResponse Response, IReadOnlyList<string> Confirmations,
    ConversationCommandEvidence? CommandEvidence, string? GoalEvidence)
{
    /// <summary>Combines the answer and local confirmations for text-only consumers.</summary>
    public string Text => string.Join("\n\n", Confirmations.Append(Response.Text).Where(part => part.Length > 0));
}

/// <summary>Lets a host present progress and results without taking ownership of conversation state.</summary>
public interface IConversationTurnFeedback
{
    /// <summary>Presents progress while awaiting the supplied model operation.</summary>
    Task WaitForModelAsync(Func<Task> operation);

    /// <summary>Reports the skills selected for this turn.</summary>
    void ShowSkills(IReadOnlyList<SkillDefinition> skills);

    /// <summary>Reports a recoverable context warning.</summary>
    void ShowWarning(string message);

    /// <summary>Reports how many messages left the model context.</summary>
    void ShowMemoryPruned(int count);

    /// <summary>Presents the completed turn.</summary>
    void ShowResult(ConversationTurnResult result);
}

/// <summary>Prepares model context, sends a turn, and updates session state independently of its host.</summary>
public sealed class ConversationTurnService(
    IOpenAiService openAi,
    IPromptCatalogService prompts,
    IActivityAuditService audit,
    ILocalizationService text,
    PersistentMemoryService persistentMemory,
    ISettingsStore settingsStore,
    IAppGuideService appGuide,
    SkillCatalogService? skills = null,
    SkillsAndMemoryStore? skillsAndMemory = null)
{
    private static readonly JsonSerializerOptions MemoryJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };

    /// <summary>Processes one turn and returns its result with optional feedback for the active host.</summary>
    public async Task<ConversationTurnResult> RunAsync(ConversationSession session, ConversationTurnRequest request,
        CancellationToken cancellationToken, IConversationTurnFeedback? feedback = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PromptId);
        ArgumentNullException.ThrowIfNull(request.Settings);
        ArgumentNullException.ThrowIfNull(request.Text);

        session.StartTurn();
        try
        {
            return await RunTurnAsync(session, request, cancellationToken, feedback).ConfigureAwait(false);
        }
        finally
        {
            session.FinishTurn();
        }
    }

    /// <summary>Runs a turn while the caller holds exclusive access to its session.</summary>
    private async Task<ConversationTurnResult> RunTurnAsync(ConversationSession session, ConversationTurnRequest request,
        CancellationToken cancellationToken, IConversationTurnFeedback? feedback)
    {
        var sessionId = session.Id;
        var (userText, settings, promptId, classifyDisplayIntent, captureObservation, commandResult) = request;
        var captureRevision = captureObservation && skillsAndMemory is not null
            ? await skillsAndMemory.RevisionAsync(cancellationToken).ConfigureAwait(false) : null;

        if (userText.Length > settings.MaxMessageCharacters)
            throw new ConversationLimitException(text.Text("Chat.InputTooLong", settings.MaxMessageCharacters));

        var envelope = await PrepareMemoryAsync(sessionId, session, settings, promptId, userText,
            feedback, cancellationToken, pendingMessage: userText).ConfigureAwait(false);
        if (envelope.Skills.Count > 0) feedback?.ShowSkills(envelope.Skills);
        foreach (var warning in envelope.SkillWarnings) feedback?.ShowWarning(warning);

        var update = session.Memory.Add("user", userText, commandResult is not null);
        await AuditPruningAsync(sessionId, update.PrunedMessages, feedback, cancellationToken).ConfigureAwait(false);

        Task<ConversationAnswer>? pending = null;
        var started = 0;

        /// <summary>Starts the model call once and leaves the application in charge of its result.</summary>
        Task SendAsync()
        {
            if (Interlocked.Exchange(ref started, 1) != 0)
                throw new InvalidOperationException("A conversation turn may start only once.");

            pending = SendWithDisplayIntentAsync(sessionId, session, settings, promptId, envelope,
                userText, classifyDisplayIntent && commandResult is null, feedback, cancellationToken);
            return pending;
        }

        if (feedback is null) await SendAsync().ConfigureAwait(false);
        else await feedback.WaitForModelAsync(SendAsync).ConfigureAwait(false);

        var answer = await (pending ?? throw new InvalidOperationException("The host did not start the conversation turn."))
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var evidence = GetCommandEvidence(commandResult, answer.Response.Text);
        var goalEvidence = GetGoalEvidence(commandResult, session.Goal, userText, answer.Response.GoalEvidence);
        var result = new ConversationTurnResult(answer.Response, answer.Confirmations, evidence, goalEvidence);
        session.LastResponse = answer.Response with { Text = result.Text };
        var assistantUpdate = session.Memory.Add("assistant", result.Text);
        feedback?.ShowResult(result);

        if (captureObservation && skillsAndMemory is not null)
            await skillsAndMemory.CaptureAsync(sessionId, userText, cancellationToken, captureRevision).ConfigureAwait(false);

        await AuditPruningAsync(sessionId, assistantUpdate.PrunedMessages, feedback, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>Finds the cited failure output, falling back to its final captured line.</summary>
    private static ConversationCommandEvidence? GetCommandEvidence(CommandExecutionResult? result, string answer)
    {
        if (result is not { State: CommandRunState.Failed }) return null;

        var hasError = !string.IsNullOrWhiteSpace(result.StandardError);
        var captured = hasError ? result.StandardError : result.StandardOutput;
        var lines = captured.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var observed = lines.FirstOrDefault(line => answer.Contains(line, StringComparison.Ordinal)) ?? lines.LastOrDefault();
        return observed is null ? null : new(hasError ? "STDERR" : "STDOUT", observed);
    }

    /// <summary>Accepts goal evidence only when it matches a successful untruncated command result.</summary>
    private static string? GetGoalEvidence(CommandExecutionResult? result, string? goal, string input, string? excerpt) =>
        goal is not null && !string.IsNullOrEmpty(excerpt)
        && result is { ExitCode: 0, TimedOut: false, Cancelled: false, OutputTruncated: false }
        && input.Contains(excerpt, StringComparison.Ordinal)
        && (result.StandardOutput.Contains(excerpt, StringComparison.Ordinal)
            || result.StandardError.Contains(excerpt, StringComparison.Ordinal))
            ? excerpt : null;

    /// <summary>Classifies direct user requests before answering so supported global preferences persist only after a successful turn.</summary>
    /// <param name="sessionId">Session receiving the provider and preference audit records.</param>
    /// <param name="memory">Current conversation context and session presentation state.</param>
    /// <param name="settings">Preferences used for the request.</param>
    /// <param name="promptId">Versioned conversational prompt to use.</param>
    /// <param name="envelope">Selected memories and skills for this turn.</param>
    /// <param name="userText">Direct user request, without recalled or generated content.</param>
    /// <param name="classifyDisplayIntent">Whether this request may change display preferences.</param>
    /// <param name="feedback">Optional recipient of turn notices.</param>
    /// <param name="cancellationToken">Cancels provider and persistence operations.</param>
    /// <exception cref="OpenAiRequestException">The provider or preference contract failed.</exception>
    /// <exception cref="OperationCanceledException">The turn was cancelled.</exception>
    private async Task<ConversationAnswer> SendWithDisplayIntentAsync(
        string sessionId,
        ConversationSession memory,
        AppSettings settings,
        string promptId,
        MemoryEnvelope envelope,
        string userText,
        bool classifyDisplayIntent,
        IConversationTurnFeedback? feedback,
        CancellationToken cancellationToken)
    {
        if (!classifyDisplayIntent)
        {
            var reply = await SendWithGuideAsync(sessionId, memory, settings, promptId, envelope, userText,
                feedback, cancellationToken).ConfigureAwait(false);
            return new(reply, []);
        }

        // Past chat and tool output don't get to change display preferences.
        var classification = await openAi.SendAsync("chat-display-intent", sessionId,
            [new ChatMessage("user", userText)], settings with { ReasoningEffort = "low", OutputDetail = "compact" },
            text.Language, cancellationToken).ConfigureAwait(false);
        memory.LastResponse = classification with { TurnCostUsd = classification.EstimatedCostUsd };
        var intent = ChatDisplayIntentParser.Parse(classification.Text, classification.HttpStatusCode);
        var response = classification with { TurnCostUsd = classification.EstimatedCostUsd };

        if (intent.ContinueChat)
        {
            var answer = await SendWithGuideAsync(sessionId, memory, settings, promptId, envelope, userText,
                feedback, cancellationToken).ConfigureAwait(false);
            response = answer with
            {
                RequestCount = classification.RequestCount + answer.RequestCount,
                TurnCostUsd = classification.EstimatedCostUsd.HasValue && answer.TurnCostUsd.HasValue
                    ? classification.EstimatedCostUsd.Value + answer.TurnCostUsd.Value
                    : null
            };
        }

        // Save a display change only after the answer succeeds.
        var confirmations = await ApplyDisplayIntentAsync(memory, intent, cancellationToken).ConfigureAwait(false);
        return new(intent.ContinueChat ? response : response with { Text = string.Empty }, confirmations);
    }

    /// <summary>Persists validated global preferences while retaining command-suggestion visibility for this chat only.</summary>
    internal async Task<IReadOnlyList<string>> ApplyDisplayIntentAsync(
        ConversationSession memory,
        ChatDisplayIntent intent,
        CancellationToken cancellationToken)
    {
        if (!intent.HasChanges)
        {
            return [];
        }

        bool? defaultDirect = intent.Execution is { SaveAsDefault: true } saved ? saved.Mode == CommandExecutionMode.Direct : null;
        if (intent.ShowSessionSummary.HasValue || defaultDirect.HasValue)
            await settingsStore.UpdateChatPreferencesAsync(intent.ShowSessionSummary, defaultDirect, cancellationToken).ConfigureAwait(false);

        var confirmations = new List<string>();

        if (intent.ShowSessionSummary is { } showSummary)
        {
            memory.ShowSessionSummaryDuringWork = showSummary;
            confirmations.Add(text.Text(showSummary ? "Chat.SessionSummaryShown" : "Chat.SessionSummaryHidden"));
        }

        if (intent.Execution is { } preference)
        {
            confirmations.Add(ApplyExecutionPreference(memory, preference));
        }

        if (intent.ShowCommandSuggestions is { } showCommands)
        {
            memory.ShowCommandSuggestions = showCommands;
            confirmations.Add(text.Text(showCommands ? "Chat.CommandSuggestionsShown" : "Chat.CommandSuggestionsHidden"));
        }

        await audit.AppendSessionEventAsync(memory.Id, "chat_display_changed", new
        {
            showSessionSummaryDuringWork = memory.ShowSessionSummaryDuringWork,
            showCommandSuggestions = memory.ShowCommandSuggestions,
            executionMode = memory.ExecutionMode.ToString(),
            directModeOverride = memory.DirectModeOverride
        }, cancellationToken).ConfigureAwait(false);
        return confirmations;
    }

    /// <summary>Reflects the selected execution scope in the active session and its confirmation text.</summary>
    private string ApplyExecutionPreference(ConversationSession memory, ChatExecutionPreference preference)
    {
        var direct = preference.Mode == CommandExecutionMode.Direct;
        if (preference.SaveAsDefault && memory.DirectModeOverride && !direct)
            return text.Text("Chat.ExecutionConfirmationSavedForLater");
        if (!preference.SaveAsDefault) memory.DirectModeOverride = false;
        memory.ExecutionMode = preference.Mode;
        return preference.SaveAsDefault
            ? text.Text(direct ? "Chat.DirectExecutionEnabled" : "Chat.ExecutionConfirmationRequired")
            : text.Text("Chat.SessionMode", text.Text(direct ? "Chat.ModeAuto" : "Chat.ModeAsk"));
    }

    /// <summary>Resolves at most one bounded guide request per turn and retains each completed call's cost immediately.</summary>
    private async Task<AiResponse> SendWithGuideAsync(
        string sessionId,
        ConversationSession memory,
        AppSettings settings,
        string promptId,
        MemoryEnvelope envelope,
        string userText,
        IConversationTurnFeedback? feedback,
        CancellationToken cancellationToken)
    {
        var first = await openAi.SendAsync(promptId, sessionId,
            CombineMessages(envelope, memory.Memory.Snapshot().Messages, memory.Goal), settings, text.Language,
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
        var guide = await appGuide.LoadAsync(topics, text.Language, cancellationToken).ConfigureAwait(false);
        memory.Guide = guide;
        try
        {
            // Rebudget before sending the chapters, keeping the current question while dropping complete older turns.
            envelope = await PrepareMemoryAsync(sessionId, memory, settings, promptId, userText,
                feedback, cancellationToken, pendingMessage: userText).ConfigureAwait(false);
        }
        catch
        {
            memory.Guide = previousGuide;
            throw;
        }

        await audit.AppendSessionEventAsync(sessionId, "app_guide_loaded",
            new { topics = guide.Topics, estimatedSystemTokens = guide.Tokens }, cancellationToken).ConfigureAwait(false);
        var final = await openAi.SendAsync(promptId, sessionId,
            CombineMessages(envelope, memory.Memory.Snapshot().Messages, memory.Goal), settings, text.Language,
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
    private async Task AuditPruningAsync(string sessionId, int prunedMessages, IConversationTurnFeedback? feedback,
        CancellationToken cancellationToken)
    {
        if (prunedMessages <= 0)
        {
            return;
        }

        feedback?.ShowMemoryPruned(prunedMessages);
        await audit.AppendSessionEventAsync(
            sessionId,
            "memory_pruned",
            new { prunedMessages },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads selected notes once into a bounded low-trust YAML envelope without adding them to conversation history.</summary>
    private async Task<MemoryEnvelope> LoadMemoryEnvelopeAsync(string query, CancellationToken cancellationToken)
    {
        if (skillsAndMemory is not null
            && !(await skillsAndMemory.SettingsAsync(cancellationToken).ConfigureAwait(false)).Enabled)
        {
            return new MemoryEnvelope(null, 0, 0);
        }

        var selection = await persistentMemory.SelectAsync(query, cancellationToken).ConfigureAwait(false);
        var notes = selection.Memories.ToList();
        var template = notes.Count == 0 ? string.Empty
            : (await prompts.GetAsync("memory-context", cancellationToken).ConfigureAwait(false)).ResolveText(text.Language);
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
        var selectedSkills = skills is null ? [] : await skills.SelectAsync(query, cancellationToken, skillWarnings).ConfigureAwait(false);
        var combined = memoryText;

        if (selectedSkills.Count > 0)
        {
            combined += "\n\n" + await skills!.ContextAsync(selectedSkills, cancellationToken).ConfigureAwait(false);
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
            throw new ConversationLimitException(text.Text("Chat.ContextLimit"));
        }

        return new MemoryEnvelope(envelopeMessage, notes.Count, envelopeTokens) { Skills = selectedSkills, SkillWarnings = skillWarnings };
    }

    /// <summary>Reserves actual populated instructions and recalled notes before pruning the recent-turn window.</summary>
    private async Task<MemoryEnvelope> PrepareMemoryAsync(
        string sessionId,
        ConversationSession memory,
        AppSettings settings,
        string promptId,
        string query,
        IConversationTurnFeedback? feedback,
        CancellationToken cancellationToken,
        string? pendingMessage = null)
    {
        var envelope = await LoadMemoryEnvelopeAsync(query, cancellationToken).ConfigureAwait(false);
        var baseline = await openAi.EstimateContextAsync(
            promptId, CombineMessages(envelope, [], memory.Goal), settings, text.Language, cancellationToken, memory.Guide).ConfigureAwait(false);
        var pendingTokens = pendingMessage is null
            ? 0
            : ContextTokenEstimator.Messages([new ChatMessage("user", pendingMessage)]);

        var requiredInputTokens = baseline.InputTokens + pendingTokens;

        if (requiredInputTokens > baseline.InputBudgetTokens)
        {
            throw new ConversationLimitException(text.Text("Input.ContextBudget",
                requiredInputTokens, baseline.InputBudgetTokens, baseline.ReservedOutputTokens));
        }

        // Only the budget left after fixed instructions is available for recent conversation turns.
        var conversationTokenBudget = baseline.InputBudgetTokens - baseline.InputTokens;
        var update = memory.Memory.SetTokenBudget(conversationTokenBudget);
        await AuditPruningAsync(sessionId, update.PrunedMessages, feedback, cancellationToken).ConfigureAwait(false);
        memory.PromptId = promptId;
        memory.Envelope = envelope;

        return envelope;
    }

    /// <summary>Prepends recalled data exactly once while keeping the latest user message last for provider accounting.</summary>
    internal static IReadOnlyList<ChatMessage> CombineMessages(MemoryEnvelope envelope, IReadOnlyList<ChatMessage> messages, string? goal)
    {
        IReadOnlyList<ChatMessage> history = envelope.Message is null ? messages : [envelope.Message, .. messages];
        return goal is null ? history : [new ChatMessage("user", "/goal " + goal) { IsActiveGoal = true }, .. history];
    }

    /// <summary>Separates provider content from confirmation text produced by the application.</summary>
    private sealed record ConversationAnswer(AiResponse Response, IReadOnlyList<string> Confirmations);
}
