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
        var separator = unicode ? " · " : " / ";
        var identity = logo + platform + separator + shellLogo + shell;
        var rows = new List<string>();
        var row = $"[bold {TerminalTheme.Accent}]{Markup.Escape(TerminalText.Clip(identity, width))}[/]";
        var used = TerminalText.Width(identity);
        if (status.WorkingDirectory is { } directory)
        {
            var path = TerminalText.Safe(directory).Replace('\n', ' ');
            var mode = status.ActiveShell is CommandShell.Cmd or CommandShell.Auto ? string.Empty
                : text.Text(status.ExecutionMode == CommandExecutionMode.Direct ? "Chat.ModeAuto" : "Chat.ModeAsk");
            var modeStyle = status.ExecutionMode == CommandExecutionMode.Direct ? TerminalTheme.Warning : TerminalTheme.Primary;
            var modeWidth = mode.Length == 0 ? 0 : TerminalText.Width(mode + separator);
            var remaining = width - used - modeWidth - TerminalText.Width(separator);
            if (remaining < 12)
            {
                rows.Add(row);
                row = string.Empty;
                remaining = width - modeWidth;
            }
            if (remaining > 0)
            {
                var display = TerminalText.Clip(TerminalText.ClipMiddle(path, remaining), remaining);
                row += (row.Length > 0 ? separator : string.Empty) + $"[{TerminalTheme.Muted}]{Markup.Escape(display)}[/]";
            }
            if (mode.Length > 0)
                row += (row.Length > 0 ? separator : string.Empty) + $"[bold {modeStyle}]{Markup.Escape(TerminalText.Clip(mode, width))}[/]";
        }
        rows.Add(row);
        if (status.Goal is { } goal)
        {
            var label = text.Text("Chat.GoalLabel") + ":";
            var value = TerminalText.Clip(goal, width - TerminalText.Width(label) - 1);
            var rowLabel = $"[bold {TerminalTheme.Accent}]{Markup.Escape(TerminalText.Clip(label, width))}[/]";
            rows.Add(value.Length == 0 ? rowLabel : $"{rowLabel} [{TerminalTheme.Primary}]{Markup.Escape(value)}[/]");
        }
        return rows;
    }

    #endregion
}
