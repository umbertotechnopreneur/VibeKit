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

/// <summary>Specifies a command mode and whether future conversations should inherit it.</summary>
public sealed record ChatExecutionPreference(CommandExecutionMode Mode, bool SaveAsDefault);

/// <summary>Describes explicit preferences in the user's latest chat message.</summary>
public sealed record ChatDisplayIntent(
    bool? ShowSessionSummary,
    bool? ShowCommandSuggestions,
    ChatExecutionPreference? Execution,
    bool ContinueChat)
{

    #region Properties

    public bool HasChanges => ShowSessionSummary.HasValue
        || ShowCommandSuggestions.HasValue
        || Execution is not null;

    #endregion

}
