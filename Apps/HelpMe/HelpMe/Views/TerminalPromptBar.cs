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
using HelpMe.Services;
using Spectre.Console;

namespace HelpMe.Views;

/// <summary>Composes the reusable session strip with optional prompt separators.</summary>
internal sealed class TerminalPromptBar(
    ILocalizationService text,
    ShellRuntimeStatus? status,
    bool showBorders = true,
    bool showStatus = true,
    TerminalSession? session = null)
{

    #region Methods

    /// <summary>Returns complete status rows without splitting a metric label from its value.</summary>
    internal IReadOnlyList<string> Header(int width)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        var rows = new List<string>();

        if (showBorders) rows.Add(ThemeSeparator.Markup(width));

        if (showStatus && status is { ActiveContextTokens: { } used, ContextBudgetTokens: > 0 }
            && used >= status.ContextBudgetTokens * 0.8)
        {
            rows.AddRange(new TerminalSessionStrip(text, status, session).Rows(width, showBreakdown: false));
        }

        rows.AddRange(TrialNotice.Rows(text, session?.License?.Invoke(), width));

        return rows;
    }

    /// <summary>Shows the active interpreter and conversational goal at the bottom of the input.</summary>
    internal IReadOnlyList<string> Footer(int width, bool unicode)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);

        if (status is null || session is null || !showStatus) return [];

        var windows = OperatingSystem.IsWindows();
        var platform = windows ? "Windows" : "Linux";
        var logo = session.Options.NoEmoji || !unicode ? string.Empty : session.Options.NerdFont
            ? (windows ? "\uf17a " : "\uf17c ") : (windows ? "🪟 " : "🐧 ");
        var shell = text.Text("Shell." + status.ActiveShell);
        var shellLogo = unicode && !session.Options.NoEmoji && session.Options.NerdFont
            ? status.ActiveShell switch
            {
                CommandShell.Bash => "\ue760 ",
                CommandShell.PowerShell => "\ue86c ",
                CommandShell.Cmd => "\uf489 ",
                _ => string.Empty
            }
            : string.Empty;
        var identity = TerminalText.Clip(logo + platform + (unicode ? " · " : " / ") + shellLogo + shell, width);
        var rows = new List<string> { $"[bold {TerminalTheme.Accent}]{Markup.Escape(identity)}[/]" };
        if (status.Goal is { } goal)
        {
            var label = text.Text("Chat.Goal", TerminalText.Safe(goal).Replace('\n', ' '));
            rows.Add($"[{TerminalTheme.Muted}]{Markup.Escape(TerminalText.Clip(label, width))}[/]");
        }
        return rows;
    }

    #endregion
}
