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

    /// <summary>Aligns the complete shell status to the right when it fits beside the primary content.</summary>
    internal string TopLine(string primary, int width, bool unicode, bool centered = false, bool includeStatus = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        var plain = Markup.Remove(primary);
        var primaryWidth = TerminalText.Width(plain);
        if (primaryWidth > width)
            return $"[{TerminalTheme.Muted}]{Markup.Escape(TerminalText.Clip(plain, width))}[/]";

        var offset = centered && primaryWidth > 0 ? (width - primaryWidth) / 2 : 0;
        var left = new string(' ', offset) + primary;
        var available = width - offset - primaryWidth;
        var right = includeStatus ? ShellStatus(available - (primaryWidth > 0 ? 2 : 0), unicode) : null;
        return right is null ? left : left + new string(' ', available - TerminalText.Width(Markup.Remove(right))) + right;
    }

    /// <summary>Fits the shell, working directory, and execution mode as one indivisible group.</summary>
    internal string? ShellStatus(int width, bool unicode)
    {
        if (status is null || session is null || !showStatus || width <= 0) return null;
        var windows = OperatingSystem.IsWindows();
        var logo = session.Options.NoEmoji || !unicode ? string.Empty : session.Options.NerdFont
            ? (windows ? "\uf17a " : "\uf17c ") : (windows ? "⊞ " : "🐧 ");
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
        var separator = unicode ? " · " : " / ";
        var row = $"[bold {TerminalTheme.Accent}]{Markup.Escape(logo + shellLogo + shell)}[/]";
        if (status.WorkingDirectory is { } directory)
        {
            var path = TerminalText.Safe(directory).Replace('\n', ' ');
            var mode = status.ActiveShell is CommandShell.Cmd or CommandShell.Auto ? string.Empty
                : text.Text(status.ExecutionMode == CommandExecutionMode.Direct ? "Chat.ModeAuto" : "Chat.ModeAsk");
            var modeStyle = status.ExecutionMode == CommandExecutionMode.Direct ? TerminalTheme.Warning : TerminalTheme.Primary;
            row += $"{separator}[{TerminalTheme.Muted}]{Markup.Escape(path)}[/]";
            if (mode.Length > 0)
                row += $"{separator}[bold {modeStyle}]{Markup.Escape(mode)}[/]";
        }
        return TerminalText.Width(Markup.Remove(row)) <= width ? row : null;
    }

    /// <summary>Shows the current conversational goal independently of shell status.</summary>
    internal string? GoalLine(int width)
    {
        if (!showStatus || status?.Goal is not { } goal) return null;

        var label = text.Text("Chat.GoalLabel") + ":";
        var value = TerminalText.Clip(goal, width - TerminalText.Width(label) - 1);
        var rowLabel = $"[bold {TerminalTheme.Accent}]{Markup.Escape(TerminalText.Clip(label, width))}[/]";
        return value.Length == 0 ? rowLabel : $"{rowLabel} [{TerminalTheme.Primary}]{Markup.Escape(value)}[/]";
    }

    #endregion
}
