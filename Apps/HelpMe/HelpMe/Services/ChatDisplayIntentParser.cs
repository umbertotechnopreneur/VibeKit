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
using HelpMe.Models;

namespace HelpMe.Services;

/// <summary>Parses the bounded display instructions returned for a chat response.</summary>
public static class ChatDisplayIntentParser
{
    #region Fields

    private const int MaximumResponseLength = 1_024;

    #endregion

    #region Methods

    /// <summary>Accepts only the bounded chat-preference contract and rejects malformed or contradictory routing decisions.</summary>
    public static ChatDisplayIntent Parse(string text, int statusCode)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length > MaximumResponseLength)
            {
                throw new JsonException("The chat preference intent is empty or exceeds its limit.");
            }

            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 2 });
            var root = document.RootElement;
            var expected = new HashSet<string>([
                "session_summary",
                "command_suggestions",
                "execution_confirmation",
                "continue_chat"
            ], StringComparer.Ordinal);
            if (root.ValueKind != JsonValueKind.Object
                || root.EnumerateObject().Any(property => !expected.Remove(property.Name))
                || expected.Count != 0)
            {
                throw new JsonException("The chat display intent properties do not match the response contract.");
            }

            var intent = new ChatDisplayIntent(
                ReadVisibility(root.GetProperty("session_summary")),
                ReadVisibility(root.GetProperty("command_suggestions")),
                ReadExecutionConfirmation(root.GetProperty("execution_confirmation")),
                root.GetProperty("continue_chat").GetBoolean());
            if (!intent.HasChanges && !intent.ContinueChat)
            {
                throw new JsonException("A message without display changes must continue to chat.");
            }

            return intent;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw new OpenAiRequestException(
                "The AI preference response did not match the required structure.",
                "invalid_chat_display_intent",
                statusCode,
                exception);
        }
    }

    #endregion

    #region Implementation

    /// <summary>Maps only the three allowed visibility operations to a nullable session preference.</summary>
    private static bool? ReadVisibility(JsonElement value) => value.GetString() switch
    {
        "unchanged" => null,
        "show" => true,
        "hide" => false,
        _ => throw new JsonException("The chat visibility operation is invalid.")
    };

    /// <summary>Maps the selected execution mode and its requested lifetime.</summary>
    private static ChatExecutionPreference? ReadExecutionConfirmation(JsonElement value) => value.GetString() switch
    {
        "unchanged" => null,
        "require" => new(CommandExecutionMode.Confirm, true),
        "direct" => new(CommandExecutionMode.Direct, true),
        "require_session" => new(CommandExecutionMode.Confirm, false),
        "direct_session" => new(CommandExecutionMode.Direct, false),
        _ => throw new JsonException("The chat execution-confirmation operation is invalid.")
    };

    #endregion
}
