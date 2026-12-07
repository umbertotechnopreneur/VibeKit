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

namespace HelpMe.Services.OpenAi;

/// <summary>Defines the structured response formats requested for supported AI-assisted features.</summary>
internal static class FeatureResponseFormats
{
    #region Methods

    /// <summary>Limits memory reflection to evidence-linked advisory suggestions with no execution fields.</summary>
    internal static object MemoryReflection(bool dream) => new
    {
        type = "json_schema",
        name = dream ? "helpme_memory_dream_v1" : "helpme_memory_heartbeat_v1",
        strict = true,
        schema = new
        {
            type = "object",
            properties = new
            {
                proposals = new
                {
                    type = "array",
                    maxItems = 8,
                    items = new
                    {
                        type = "object",
                        properties = new
                        {
                            kind = new { type = "string", @enum = new[] { "memory", "lesson", "correction", "preference" } },
                            operation = new { type = "string", @enum = dream ? new[] { "add" } : ["merge", "archive", "flag"] },
                            text = new { type = "string", maxLength = 1000 },
                            rationale = new { type = "string", maxLength = 1000 },
                            source_ids = new { type = "array", items = new { type = "string" }, maxItems = 8 },
                            target_ids = new { type = "array", items = new { type = "string" }, maxItems = 8 }
                        },
                        required = new[] { "kind", "operation", "text", "rationale", "source_ids", "target_ids" },
                        additionalProperties = false
                    }
                }
            },
            required = new[] { "proposals" },
            additionalProperties = false
        }
    };

    /// <summary>Restricts memory lookup to identifiers supplied in one bounded batch.</summary>
    internal static object MemoryForget() => new
    {
        type = "json_schema",
        name = "helpme_memory_forget_v1",
        strict = true,
        schema = new
        {
            type = "object",
            properties = new
            {
                matched_ids = new { type = "array", items = new { type = "string" }, maxItems = 8 }
            },
            required = new[] { "matched_ids" },
            additionalProperties = false
        }
    };

    /// <summary>Limits preference classification to session display, execution confirmation, and whether the message also needs a chat answer.</summary>
    internal static object ChatDisplayIntent() => new
    {
        type = "json_schema",
        name = "helpme_chat_display_intent_v3",
        strict = true,
        schema = new
        {
            type = "object",
            properties = new
            {
                session_summary = new { type = "string", @enum = new[] { "unchanged", "show", "hide" } },
                command_suggestions = new { type = "string", @enum = new[] { "unchanged", "show", "hide" } },
                execution_confirmation = new { type = "string", @enum = new[] { "unchanged", "require", "direct", "require_session", "direct_session" } },
                continue_chat = new { type = "boolean" }
            },
            required = new[] { "session_summary", "command_suggestions", "execution_confirmation", "continue_chat" },
            additionalProperties = false
        }
    };

    /// <summary>Defines explicit steps and separate verification commands for a guided plan.</summary>
    internal static object Plan() => new
    {
        type = "json_schema",
        name = "helpme_plan_v1",
        strict = true,
        schema = new
        {
            type = "object",
            properties = new
            {
                steps = new
                {
                    type = "array",
                    items = new
                    {
                        type = "object",
                        properties = new
                        {
                            label = new { type = "string" },
                            command = new { type = "string" },
                            verification = new { type = "string" },
                            expected = new { type = "string" }
                        },
                        required = new[] { "label", "command", "verification", "expected" },
                        additionalProperties = false
                    }
                }
            },
            required = new[] { "steps" },
            additionalProperties = false
        }
    };

    /// <summary>Defines the strict artifact contract independently from executable chat suggestions.</summary>
    internal static object Script() => new
    {
        type = "json_schema",
        name = "helpme_script_v1",
        strict = true,
        schema = new
        {
            type = "object",
            properties = new
            {
                explanation = new { type = "string" },
                source = new { type = "string" }
            },
            required = new[] { "explanation", "source" },
            additionalProperties = false
        }
    };

    #endregion
}
