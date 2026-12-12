// SPDX-License-Identifier: MIT

using HelpMe.Models;
using HelpMe.Services;

namespace HelpMe.Application;

/// <summary>Describes whether a checkpoint can be restored into the current session.</summary>
public enum ConversationResumeStatus
{
    Restored,
    SessionHasActivity,
    CheckpointMissing,
    DirectoryUnavailable
}

/// <summary>Carries the effective settings or the directory that prevents a checkpoint from resuming.</summary>
public sealed record ConversationResumeResult(
    ConversationResumeStatus Status, AppSettings Settings, string? UnavailableDirectory = null);

/// <summary>Supplies the editable command and the settings required to review it again.</summary>
public sealed record ConversationRetry(string Command, AppSettings Settings);

/// <summary>Manages conversation state and checkpoint operations without a terminal or localized presentation.</summary>
public sealed class ConversationSessionService(
    IConversationMemoryService memoryService, IActivityAuditService audit, IConversationHistoryStore history)
{
    public const int MaxGoalLength = 320;
    private const int RecentCommandLimit = 12;

    /// <summary>Creates conversation state for an open audit session.</summary>
    public ConversationSession Create(string sessionId, AppSettings settings, string promptId, CommandExecutionMode executionMode,
        bool directModeOverride = false) =>
        new(sessionId, memoryService.Create(settings), promptId)
        {
            ExecutionMode = executionMode,
            DirectModeOverride = directModeOverride,
            SessionShell = settings.CommandShell,
            ShowSessionSummaryDuringWork = settings.ShowSessionSummaryDuringWork
        };

    /// <summary>Returns the bounded history of command results in display order.</summary>
    public async Task<IReadOnlyList<CommandExecutionResult>> ReadResultsAsync(
        ConversationSession session, CancellationToken cancellationToken)
    {
        var current = await history.GetChatResultsAsync(session.Id, RecentCommandLimit, cancellationToken).ConfigureAwait(false);
        return session.RestoredResults.Concat(current).TakeLast(RecentCommandLimit).ToArray();
    }

    /// <summary>Saves one consistent checkpoint while excluding concurrent turns.</summary>
    public async Task SuspendAsync(ConversationSession session, AppSettings settings, CancellationToken cancellationToken)
    {
        session.StartTurn();
        try
        {
            var results = await ReadResultsAsync(session, cancellationToken).ConfigureAwait(false);
            var checkpoint = new ChatCheckpoint(session.Memory.Snapshot().Messages, session.Goal, settings.CommandShell,
                settings.WorkingDirectory, results);
            await audit.SaveChatCheckpointAsync(session.Id, checkpoint, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            session.FinishTurn();
        }
    }

    /// <summary>Restores a checkpoint into a fresh session after verifying its working directory.</summary>
    public async Task<ConversationResumeResult> ResumeAsync(
        ConversationSession session, AppSettings settings, CancellationToken cancellationToken)
    {
        session.StartTurn();
        try
        {
            if (session.HasRestored || session.Memory.Snapshot().Messages.Count > 0 || session.Goal is not null
                || (await history.GetChatResultsAsync(session.Id, 1, cancellationToken).ConfigureAwait(false)).Count > 0)
            {
                return new(ConversationResumeStatus.SessionHasActivity, settings);
            }

            var checkpoint = await history.GetLatestChatCheckpointAsync(cancellationToken).ConfigureAwait(false);
            if (checkpoint is null) return new(ConversationResumeStatus.CheckpointMissing, settings);
            var directory = ChatWorkingDirectory.Resolve(checkpoint.WorkingDirectory, settings.WorkingDirectory, checkpoint.Shell);
            if (directory is null) return new(ConversationResumeStatus.DirectoryUnavailable, settings, checkpoint.WorkingDirectory);

            var restored = memoryService.Create(settings);
            foreach (var message in checkpoint.Messages)
            {
                restored.Add(message.Role, message.Content, message.IsToolOutput);
            }

            session.Memory = restored;
            session.Goal = checkpoint.Goal;
            session.RestoredResults = checkpoint.Results;
            session.HasRestored = true;
            session.SessionShell = checkpoint.Shell;
            return new(ConversationResumeStatus.Restored, settings with { CommandShell = checkpoint.Shell, WorkingDirectory = directory });
        }
        finally
        {
            session.FinishTurn();
        }
    }

    /// <summary>Stores a normalized one-line goal if it fits the session limit.</summary>
    public static bool TrySetGoal(ConversationSession session, string text)
    {
        var line = text.ReplaceLineEndings(" ").Replace("\t", "    ", StringComparison.Ordinal);
        var goal = new string(line.Where(character => !char.IsControl(character)).ToArray()).Trim();
        if (goal.Length > MaxGoalLength) return false;
        if (goal.Length == 0) return true;
        session.StartTurn();
        try
        {
            session.Goal = goal;
            return true;
        }
        finally
        {
            session.FinishTurn();
        }
    }

    /// <summary>Finishes the current goal and reports whether one was active.</summary>
    public static bool CompleteGoal(ConversationSession session)
    {
        session.StartTurn();
        try
        {
            var hadGoal = session.Goal is not null;
            session.Goal = null;
            return hadGoal;
        }
        finally
        {
            session.FinishTurn();
        }
    }

    /// <summary>Returns the failed command and its original execution context for editing and renewed approval.</summary>
    public static ConversationRetry? GetRetry(ConversationSession session, AppSettings settings) =>
        session.LastFailure is { } failure
            ? new(failure.Command, settings with { CommandShell = failure.Shell, WorkingDirectory = failure.WorkingDirectory })
            : null;

    /// <summary>Clears active conversation context and records the explicit user action.</summary>
    public async Task ClearAsync(ConversationSession session, CancellationToken cancellationToken)
    {
        session.StartTurn();
        try
        {
            await audit.AppendSessionEventAsync(session.Id, "memory_cleared", new { }, cancellationToken).ConfigureAwait(false);
            session.Memory.Clear();
            session.LastFailure = null;
            session.Goal = null;
            session.Guide = AppGuideContext.Empty;
            session.Envelope = new(null, 0, 0);
        }
        finally
        {
            session.FinishTurn();
        }
    }
}
