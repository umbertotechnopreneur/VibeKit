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
    /// <param name="separate">Whether the caller still needs a blank line before this turn.</param>
    internal static void Write(IAnsiConsole console, ILocalizationService text, TerminalTurnKind kind,
        string? title = null, string? speaker = null, bool separate = true)
    {
        End(console);
        var color = Color(kind);
        var heading = string.IsNullOrWhiteSpace(speaker) ? text.Text("Terminal.Role." + kind)
            : TerminalText.Safe(speaker).Replace('\n', ' ');
        var (width, indent) = ConversationText.Column(console);

        if (separate) console.WriteLine();

        if (kind is TerminalTurnKind.User or TerminalTurnKind.Assistant or TerminalTurnKind.Tool)
        {
            if (indent == 2 && width >= 4)
            {
                var border = new TerminalTurnBorder(heading, color);
                TerminalSession.For(console).TurnBorder = border;
                console.Markup(border.Prefix(console.Profile.Capabilities.Unicode ? "╭─" : "+-"));
                indent = 0;
            }
            console.Write(new Padder(new ThemeSeparator(heading, color, width, fadeToBackground: true),
                new Padding(indent, 0, 0, 0)));
            if (!string.IsNullOrWhiteSpace(title))
                ConversationText.Write(console, new Text(TerminalText.Safe(title).Replace('\n', ' '), Style.Parse($"bold {TerminalTheme.Primary}")));
            return;
        }

        if (!string.IsNullOrWhiteSpace(title)) heading += " · " + TerminalText.Safe(title).Replace('\n', ' ');
        console.MarkupLine($"{new string(' ', indent)}[bold {color}]{Markup.Escape(heading)}[/]");
    }

    /// <summary>Closes the current section once, using the available title width.</summary>
    internal static void End(IAnsiConsole console)
    {
        var session = TerminalSession.For(console);
        if (session.TurnBorder is not { } border) return;

        session.TurnBorder = null;
        if (border.Bottom(console) is { } bottom) console.MarkupLine(bottom);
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

/// <summary>Draws the open section edge with the current speaker's color.</summary>
internal sealed record TerminalTurnBorder(string Heading, string Color)
{
    /// <summary>Styles a literal edge without accepting markup.</summary>
    internal string Prefix(string edge) => $"[{Color}]{Markup.Escape(edge)}[/]";

    /// <summary>Fits the edge into the two cells normally used as left padding.</summary>
    internal string Gutter(int indent, bool unicode) =>
        indent >= 2 ? Prefix(unicode ? "│ " : "| ") : new string(' ', indent);

    /// <summary>Ends the rail with a rounded corner and a fade half as long as the title rule.</summary>
    internal string? Bottom(IAnsiConsole console)
    {
        var (width, indent) = ConversationText.Column(console);
        if (indent < 2) return null;

        var unicode = console.Profile.Capabilities.Unicode;
        var titleRuleWidth = Math.Max(0, width - TerminalText.Width(Heading + " "));
        return Prefix(unicode ? "╰" : "+") + ThemeSeparator.Markup(titleRuleWidth / 2, Color, unicode);
    }
}
