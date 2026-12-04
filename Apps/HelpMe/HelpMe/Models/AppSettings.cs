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

namespace HelpMe.Models;

/// <summary>Stores persisted application preferences and bounded runtime limits.</summary>
public sealed record AppSettings(
    bool SetupCompleted,
    string Language,
    bool AiEnabled,
    string Model,
    string ReasoningEffort,
    string OutputDetail,
    string CustomInstruction,
    bool IncludeWindowsLocation,
    bool ReviewCommandsWithAi,
    bool PromptCachingEnabled,
    int MaxConversationTurns,
    int MaxMessageCharacters,
    int MaxContextPercent,
    int MaxCommandOutputCharacters,
    int CommandTimeoutSeconds,
    string Endpoint,
    string ApiKeyVariable,
    string AdminKeyVariable,
    DateTimeOffset UpdatedAt)
{

    #region Properties

    /// <summary>Indicates that setup has never been saved successfully on this installation.</summary>
    public bool IsFirstRun => !SetupCompleted;

    public int ContextTokenBudget { get; init; } = 16_000;

    public string Theme { get; init; } = "cyan";

    public bool UseNerdFontIcons { get; init; }

    public string PreferredName { get; init; } = string.Empty;

    /// <summary>Names the assistant in the local interface.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string AssistantName { get; init; } = DefaultAssistantName;

    public bool DirectModeEnabled { get; init; } = true;

    public bool ShowSessionSummaryDuringWork { get; init; }

    public ScriptLanguage ScriptLanguage { get; init; } = ScriptLanguage.PowerShell;

    public CommandShell PreferredCommandShell { get; init; } = CommandShell.Auto;

    /// <summary>Holds the effective interpreter for one invocation without changing the saved preference.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public CommandShell CommandShell { get; init; } = CommandShell.PowerShell;

    /// <summary>Captures the local working directory for this invocation or conversation.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string WorkingDirectory { get; init; } = Environment.CurrentDirectory;

    /// <summary>Preserves an explicit CLI override when a settings form changes the saved shell preference.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public CommandShell? CommandShellOverride { get; init; }

    #endregion

    #region Fields

    public const string DefaultAssistantName = "Jack Smith";
    public const string DefaultEndpoint = "https://api.openai.com/v1/responses";
    public const string DefaultApiKeyVariable = "OPENAI_API_KEY";
    public const string DefaultAdminKeyVariable = "OPENAI_ADMIN_KEY";

    #endregion

    #region Properties

    public static AppSettings Default => new(
        SetupCompleted: false,
        Language: "en",
        AiEnabled: true,
        Model: "gpt-5.6-terra",
        ReasoningEffort: "medium",
        OutputDetail: "balanced",
        CustomInstruction: string.Empty,
        IncludeWindowsLocation: false,
        ReviewCommandsWithAi: true,
        PromptCachingEnabled: true,
        MaxConversationTurns: 12,
        MaxMessageCharacters: 16_000,
        MaxContextPercent: 70,
        MaxCommandOutputCharacters: 12_000,
        CommandTimeoutSeconds: 30,
        Endpoint: DefaultEndpoint,
        ApiKeyVariable: DefaultApiKeyVariable,
        AdminKeyVariable: DefaultAdminKeyVariable,
        UpdatedAt: DateTimeOffset.UtcNow);

    #endregion

}
