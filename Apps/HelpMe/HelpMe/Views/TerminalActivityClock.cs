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
 * Modified with AI: OpenAI Codex.
 * Human guidance: Keep command review and execution in the conversation.
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT - see LICENSE
 *
 * VBWR E */

using Spectre.Console;

namespace HelpMe.Views;

/// <summary>Shares the theme's four gradient dots and elapsed clock across model and command activity.</summary>
internal sealed class TerminalActivityClock
{
    private readonly Color[] _colors = ThemeSeparator.GradientColors(4);

    /// <summary>Keeps one space between dots and honors the user's animation preference.</summary>
    internal Paragraph Append(Paragraph row, TimeSpan elapsed, bool unicode, bool animate = true)
    {
        var phase = animate ? (int)(elapsed.TotalMilliseconds / 180 % _colors.Length) : 0;
        for (var index = 0; index < _colors.Length; index++)
        {
            row.Append(unicode ? "●" : ".", new Style(_colors[(index + phase) % _colors.Length]));
            row.Append(" ");
        }

        var time = TimeSpan.FromSeconds(Math.Floor(elapsed.TotalSeconds)).ToString("c", System.Globalization.CultureInfo.InvariantCulture);
        return row.Append(time, Style.Parse(TerminalTheme.Info));
    }
}
