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


using HelpMe.Services;
using Spectre.Console;

namespace HelpMe.Views;

/// <summary>Identifies the source of a waterfall entry independently of its body.</summary>
internal enum TerminalTurnKind { User, Assistant, Plan, Script, Tool }

/// <summary>Gives waterfall entries a consistent, unboxed identity using the active theme.</summary>
internal static class TerminalTurnHeader
{

    #region Methods

    /// <summary>Separates chat turns by speaker, then presents any message heading in the body column.</summary>
    /// <param name="console">The console receiving the turn heading.</param>
    /// <param name="text">The localized role labels.</param>
    /// <param name="kind">The source of the turn.</param>
    /// <param name="title">An optional heading for the turn's content.</param>
    /// <param name="speaker">An optional display name in place of the localized role.</param>
    internal static void Write(IAnsiConsole console, ILocalizationService text, TerminalTurnKind kind,
        string? title = null, string? speaker = null)
    {
        var color = Color(kind);
        var heading = string.IsNullOrWhiteSpace(speaker) ? text.Text("Terminal.Role." + kind)
            : TerminalText.Safe(speaker).Replace('\n', ' ');
        var (width, indent) = ConversationText.Column(console);

        console.WriteLine();

        if (kind is TerminalTurnKind.User or TerminalTurnKind.Assistant or TerminalTurnKind.Tool)
        {
            console.Write(new Padder(new ThemeSeparator(heading, color, width, fadeToBackground: true),
                new Padding(indent, 0, 0, 0)));
            if (!string.IsNullOrWhiteSpace(title))
                ConversationText.Write(console, new Text(TerminalText.Safe(title).Replace('\n', ' '), Style.Parse($"bold {TerminalTheme.Primary}")));
            return;
        }

        if (!string.IsNullOrWhiteSpace(title)) heading += " · " + TerminalText.Safe(title).Replace('\n', ' ');
        console.MarkupLine($"{new string(' ', indent)}[bold {color}]{Markup.Escape(heading)}[/]");
    }

    /// <summary>Keeps the speaker and command roles recognizable in both the transcript and its backdrop.</summary>
    internal static string Color(TerminalTurnKind kind) => kind switch
    {
        TerminalTurnKind.Assistant => TerminalTheme.Accent,
        TerminalTurnKind.Tool => TerminalTheme.Info,
        _ => TerminalTheme.Primary
    };

    #endregion
}
