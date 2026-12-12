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
using System.Runtime.CompilerServices;
using HelpMe.Models;
using HelpMe.Services;
using HelpMe.Views;

namespace HelpMe.Application;

/// <summary>Coordinates conversation commands, model responses, and session status.</summary>
public sealed partial class AiConversationWorkflow
{
    private readonly ConditionalWeakTable<ConversationSession, PendingPromptStatus> _pendingPromptStatus = new();

    #region Implementation

    /// <summary>Shows confirmed usage when the active session policy allows it.</summary>
    private void RenderTurnSnapshot(AiResponse response, AppSettings settings, decimal runningCost, SessionSummaryTiming timing)
    {
        if (SessionSummaryPolicy.ShouldRender(settings, timing))
        {
            _shell.RenderRuntimeStatus(CreateTurnSnapshot(response, settings, runningCost));
        }
    }

    #endregion

    #region Methods

    /// <summary>Builds provider-confirmed context and cost values for one completed turn.</summary>
    internal static ShellRuntimeStatus CreateTurnSnapshot(AiResponse response, AppSettings settings, decimal runningCost)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(settings);
        decimal? promptCost = response.CostBreakdown is null
            ? null
            : response.CostBreakdown.InputUsd + response.CostBreakdown.CachedInputUsd + response.CostBreakdown.CacheWriteUsd;

        return new ShellRuntimeStatus(
            "OpenAI",
            response.Model,
            settings.ReasoningEffort,
            promptCost,
            response.CostBreakdown?.OutputUsd,
            runningCost,
            response.ContextUsage.InputTokens + response.ContextUsage.OutputTokens,
            response.Usage.InputTokens,
            response.Usage.OutputTokens,
            response.ContextUsage.ContextWindowTokens,
            false,
            response.Usage.CachedInputTokens,
            response.Usage.CacheWriteTokens)
        {
            ActiveShell = settings.CommandShell,
            ActiveContextTokens = response.ContextUsage.InputTokens,
            ContextBudgetTokens = response.ContextUsage.InputBudgetTokens,
            SystemInstructionTokens = response.ContextUsage.SystemInstructionTokens,
            GuideTokens = response.ContextUsage.GuideTokens,
            UserMessageTokens = response.ContextUsage.UserMessageTokens,
            ToolOutputTokens = response.ContextUsage.ToolOutputTokens,
            AssistantMessageTokens = response.ContextUsage.AssistantMessageTokens,
            HasContextBreakdown = response.ContextUsage.InputBudgetTokens > 0,
            TurnCostUsd = response.RequestCount > 1 ? response.TurnCostUsd : response.EstimatedCostUsd,
            HasTurnCost = true
        };
    }

    #endregion

    #region Implementation

    /// <summary>Applies visibility policy to a fresh session snapshot.</summary>
    private async Task RenderActiveSnapshotAsync(
        string sessionId,
        ConversationSession memory,
        AppSettings settings,
        CancellationToken cancellationToken,
        bool force = false)
    {
        var snapshot = await CreateSessionSnapshotAsync(sessionId, memory, settings, cancellationToken).ConfigureAwait(false);
        _pendingPromptStatus.AddOrUpdate(memory, new(snapshot, settings, memory.PromptId, _text.Language));

        if (memory.ShowSessionSummaryDuringWork || force || IsContextWarning(snapshot))
        {
            _shell.RenderRuntimeStatus(snapshot);
        }
        else
        {
            _shell.UpdatePromptStatus(snapshot);
        }
    }

    /// <summary>Uses the just-rendered snapshot once, provided the prompt still has the same settings and instructions.</summary>
    private Task<ShellRuntimeStatus> ReadPromptStatusAsync(
        string sessionId, ConversationSession memory, AppSettings settings, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_pendingPromptStatus.Remove(memory, out var pending)
            && pending.Settings == settings && pending.PromptId == memory.PromptId && pending.Language == _text.Language)
        {
            return Task.FromResult(pending.Status);
        }

        return CreateSessionSnapshotAsync(sessionId, memory, settings, cancellationToken);
    }

    /// <summary>Stores the terminal snapshot only until the next prompt in the same conversation.</summary>
    private sealed record PendingPromptStatus(ShellRuntimeStatus Status, AppSettings Settings, string PromptId, string Language);

    /// <summary>Combines local context with the session ledger, including failed calls and risk reviews.</summary>
    private async Task<ShellRuntimeStatus> CreateSessionSnapshotAsync(
        string sessionId, ConversationSession memory, AppSettings settings, CancellationToken cancellationToken, bool closing = false)
    {
        if (memory.SessionShell is { } shell) settings = settings with { CommandShell = shell };
        var accounting = await _database.GetSessionAccountingAsync(sessionId, cancellationToken).ConfigureAwait(false);
        var status = memory.LastResponse is null
            ? ShellRuntimeStatus.FromSettings(settings)
            : CreateTurnSnapshot(memory.LastResponse, settings, accounting.EstimatedCostUsd ?? 0m);

        status = status with
        {
            RunningCostUsd = accounting.EstimatedCostUsd ?? 0m,
            SessionCostKnown = accounting.EstimatedCostUsd.HasValue,
            MemoryTokens = memory.Envelope.Tokens,
            MemoryCount = memory.Envelope.Count,
            SessionInputTokens = accounting.Usage.InputTokens,
            SessionOutputTokens = accounting.Usage.OutputTokens,
            HasSessionUsage = true,
            Goal = memory.Goal,
            WorkingDirectory = settings.WorkingDirectory,
            ExecutionMode = memory.ExecutionMode,
            ConversationMode = memory.PromptId switch
            {
                "diagnose-system" => ConversationDisplayMode.Diagnose,
                "explain-system" => ConversationDisplayMode.Explain,
                _ => ConversationDisplayMode.Chat
            }
        };

        if (closing)
        {
            var counts = await _database.GetSessionCommandCountsAsync(sessionId, cancellationToken).ConfigureAwait(false);
            return status with { FinalCommands = counts };
        }

        if (!CommandShellResolver.CanGenerate(settings.CommandShell)) return status;
        var context = await _openAi.EstimateContextAsync(
            memory.PromptId, ConversationTurnService.CombineMessages(memory.Envelope, memory.Memory.Snapshot().Messages, memory.Goal), settings, _text.Language,
            cancellationToken, memory.Guide).ConfigureAwait(false);
        return status with
        {
            ActiveContextTokens = context.InputTokens,
            ContextWindowTokens = context.ContextWindowTokens,
            ContextBudgetTokens = context.InputBudgetTokens,
            SystemInstructionTokens = context.SystemInstructionTokens,
            GuideTokens = context.GuideTokens,
            UserMessageTokens = context.UserMessageTokens,
            ToolOutputTokens = context.ToolOutputTokens,
            AssistantMessageTokens = context.AssistantMessageTokens,
            HasContextBreakdown = true
        };
    }

    #endregion

    #region Methods

    /// <summary>Forces the summary into view at eighty percent of the operating context budget.</summary>
    internal static bool IsContextWarning(ShellRuntimeStatus status) => status.ContextBudgetTokens > 0
        && status.ActiveContextTokens is { } used && (decimal)used * 100 >= (decimal)status.ContextBudgetTokens * 80;

    #endregion

    #region Implementation

    /// <summary>Reads final totals with a short deadline without hiding the original flow failure.</summary>
    private async Task RenderFinalSnapshotAsync(string sessionId, ConversationSession memory, AppSettings settings)
    {
        ShellRuntimeStatus snapshot;
        using var finalRead = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            snapshot = await CreateSessionSnapshotAsync(sessionId, memory, settings, finalRead.Token, closing: true).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogWarning("Final session snapshot unavailable. ErrorType={ErrorType}", exception.GetType().Name);
            _shell.RenderWarning(_text.Text("Chat.SessionSummaryUnavailable"));
            return;
        }

        _shell.RenderRuntimeStatus(snapshot);
    }

    #endregion

}
