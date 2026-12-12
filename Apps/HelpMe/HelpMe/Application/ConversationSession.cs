// SPDX-License-Identifier: MIT

using HelpMe.Models;
using HelpMe.Services;

namespace HelpMe.Application;

/// <summary>Tracks the memory and selected prompt for one active conversation.</summary>
public sealed class ConversationSession(string id, ConversationMemory memory, string promptId)
{
    private int _turnActive;

    #region Properties

    public string Id { get; } = string.IsNullOrWhiteSpace(id)
        ? throw new ArgumentException("A conversation needs a session ID.", nameof(id)) : id;

    public ConversationMemory Memory { get; internal set; } = memory ?? throw new ArgumentNullException(nameof(memory));

    internal IReadOnlyList<CommandExecutionResult> RestoredResults { get; set; } = [];

    internal bool HasRestored { get; set; }

    public string? Goal { get; internal set; }

    internal FailedCommand? LastFailure { get; set; }

    internal string? PromptDraft { get; set; }

    public CommandShell? SessionShell { get; set; }

    public CommandExecutionMode ExecutionMode { get; set; }

    internal bool DirectModeOverride { get; set; }

    public AiResponse? LastResponse { get; internal set; }

    public string PromptId { get; internal set; } = string.IsNullOrWhiteSpace(promptId)
        ? throw new ArgumentException("A conversation needs an initial prompt ID.", nameof(promptId)) : promptId;

    internal AppGuideContext Guide { get; set; } = AppGuideContext.Empty;

    internal MemoryEnvelope Envelope { get; set; } = new(null, 0, 0);

    public bool ShowSessionSummaryDuringWork { get; set; }

    public bool ShowCommandSuggestions { get; set; } = true;

    #endregion

    /// <summary>Prevents overlapping turns from changing the same context and accounting state.</summary>
    internal void StartTurn()
    {
        if (Interlocked.CompareExchange(ref _turnActive, 1, 0) != 0)
            throw new InvalidOperationException("A turn is already active for this conversation.");
    }

    /// <summary>Releases the session after success, cancellation, or failure.</summary>
    internal void FinishTurn() => Volatile.Write(ref _turnActive, 0);

}

/// <summary>Carries bounded recalled notes and selected skills outside conversation history.</summary>
internal sealed record MemoryEnvelope(ChatMessage? Message, int Count, long Tokens)
{

    #region Properties

    public IReadOnlyList<SkillDefinition> Skills { get; init; } = [];
    public IReadOnlyList<string> SkillWarnings { get; init; } = [];

    #endregion

}
