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


using HelpMe.Models;

namespace HelpMe.Views;

/// <summary>Supplies saved settings, feature availability, and memory actions to setup.</summary>
public sealed record SetupViewState(
    AppSettings Settings,
    bool ApiKeyConfigured,
    bool AdminKeyConfigured)
{

    #region Properties

    public SettingsSection InitialSection { get; init; } = SettingsSection.General;

    public bool ContextBudgetOverridden { get; init; }

    public CostOverview? Costs { get; init; }

    public SettingsFeatureOverview? FeatureOverview { get; init; }

    public Action? OpenMemories { get; init; }

    public IReadOnlyList<PersistentMemory> SavedMemories { get; init; } = [];

    public Func<IReadOnlyList<PersistentMemory>>? RefreshSavedMemories { get; init; }

    public bool SaveSucceeded { get; init; }

    #endregion
}

/// <summary>Identifies a section in the setup interface.</summary>
public enum SettingsSection
{
    General,
    Ai,
    Credentials,
    Context,
    Commands,
    Personalization,
    Theme,
    Skills,
    Learning,
    Memories,
    Privacy,
    About
}

/// <summary>Returns the user's settings and credential changes from setup.</summary>
public sealed record SetupSubmission(
    AppSettings Settings,
    string? ApiKey,
    string? AdminKey,
    bool TestConnection)
{

    #region Properties

    public SettingsFeatureChanges? Features { get; init; }

    public bool KeepOpen { get; init; }

    public SettingsSection SelectedSection { get; init; } = SettingsSection.General;

    #endregion
}

/// <summary>Controls animation, emoji, and footer rendering for a terminal session.</summary>
public sealed record ConsoleRenderOptions(bool NoAnimation, bool NoEmoji, bool SuppressFooter = false, bool NerdFont = false);

/// <summary>Identifies the interactive workflow without coupling session metrics to localized labels.</summary>
public enum ConversationDisplayMode { Chat, Plan, Script, Diagnose, Explain }

/// <summary>Supplies provider, context, token, and cost values to the session display.</summary>
public sealed record ShellRuntimeStatus(
    string Provider,
    string Model,
    string ThinkingLevel,
    decimal? PromptCostUsd,
    decimal? ResponseCostUsd,
    decimal RunningCostUsd,
    long ContextTotalTokens,
    long InputTokens,
    long OutputTokens,
    long ContextWindowTokens,
    bool ContextIsEstimated,
    long CachedInputTokens,
    long CacheWriteTokens)
{

    #region Properties

    public long? ActiveContextTokens { get; init; }

    public CommandShell ActiveShell { get; init; }
    public string? WorkingDirectory { get; init; }
    public CommandExecutionMode ExecutionMode { get; init; }

    public string? Goal { get; init; }

    public ConversationDisplayMode? ConversationMode { get; init; }

    public long ContextBudgetTokens { get; init; }

    public long SystemInstructionTokens { get; init; }

    public long GuideTokens { get; init; }

    public long UserMessageTokens { get; init; }

    public long ToolOutputTokens { get; init; }

    public long AssistantMessageTokens { get; init; }

    public bool HasContextBreakdown { get; init; }

    public decimal? TurnCostUsd { get; init; }

    public bool HasTurnCost { get; init; }

    public bool SessionCostKnown { get; init; } = true;

    public long MemoryTokens { get; init; }

    public int MemoryCount { get; init; }

    public long SessionInputTokens { get; init; }

    public long SessionOutputTokens { get; init; }

    public bool HasSessionUsage { get; init; }

    public SessionCommandCounts? FinalCommands { get; init; }

    #endregion

    #region Methods

    /// <summary>Creates an idle status-bar snapshot from persisted settings.</summary>
    public static ShellRuntimeStatus FromSettings(AppSettings? settings) => new(
        settings?.AiEnabled == false ? "local" : "OpenAI",
        settings?.Model ?? "—",
        settings?.ReasoningEffort ?? "—",
        0m,
        0m,
        0m,
        0,
        0,
        0,
        settings is null ? 0 : AiModelCatalog.Resolve(settings.Model).ContextWindowTokens,
        true,
        0,
        0)
    { ActiveShell = settings?.CommandShell ?? CommandShell.Auto };

    #endregion
}

/// <summary>Identifies the next action selected after viewing command suggestions.</summary>
public enum CommandSuggestionAction
{
    DoNotExecute,
    SelectCommand,
    Copy,
    CopyAndExit,
    InsertDraft
}

/// <summary>Returns the chosen suggestion action and its optional command.</summary>
public sealed record CommandSuggestionDecision(
    CommandSuggestionAction Action,
    SuggestedCommand? SuggestedCommand);
