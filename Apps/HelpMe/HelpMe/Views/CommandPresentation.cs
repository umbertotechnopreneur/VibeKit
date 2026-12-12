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

using HelpMe.Models;
using HelpMe.Services;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Keeps the exact reviewed command, interpreter and local risk together for the lifetime of the turn.</summary>
internal sealed class CommandPresentation(ILocalizationService text, string command, CommandRiskAssessment assessment,
    string icon, string color)
{
    private readonly string _command = TerminalText.VisibleControls(command.ReplaceLineEndings("\n"));

    /// <summary>Keeps risk beside a short command and wraps the full local command at narrower widths.</summary>
    internal IRenderable Summary(int width)
    {
        var risk = $"{icon}{text.Text("Command.InlineRisk")} {text.Text($"Command.Risk.{assessment.Level}")} · {assessment.Score}/100";
        var space = width - TerminalText.Width(_command) - TerminalText.Width(risk);
        var commandStyle = Style.Parse($"bold {TerminalTheme.Info}");
        var riskStyle = Style.Parse($"bold {color}");
        if (space < 2 || _command.Contains('\n'))
            return new Rows(new Text(_command, commandStyle), new Text(risk, riskStyle));

        return new Paragraph().Append(_command, commandStyle).Append(new string(' ', space)).Append(risk, riskStyle);
    }

    /// <summary>Creates a compact preview with details only when explicitly expanded.</summary>
    internal IRenderable Preview(int width, bool expanded, bool localOnly = false) =>
        expanded ? new Rows(Summary(width), new Text(" "), Review(width, localOnly)) : Summary(width);

    /// <summary>Rebuilds the localized review at the actual content width on each layout change.</summary>
    internal IRenderable Review(int width, bool localOnly = false)
    {
        var rows = new List<IRenderable>
        {
            TerminalTheme.PairGrid(
            [
                TerminalTheme.CompactMetric(text.Text("Shell.PreviewLabel"), CommandShellResolver.Describe(assessment.Shell),
                    TerminalTheme.AccentSecondary),
                TerminalTheme.CompactMetric(text.Text("Chat.DirectoryLabel"), TerminalText.Safe(assessment.WorkingDirectory))
            ], preferredPairs: 1, width: width),
            new Text(" "),
            new Text(text.Text(assessment.UsedAi ? "Command.AiReview" : "Command.LocalReview"), Style.Parse($"bold {TerminalTheme.Accent}")),
            PoorMarkdownRenderer.CommandReviewContent(assessment.ExplanationMarkdown ?? assessment.DescriptionMarkdown)
        };
        if (!string.IsNullOrWhiteSpace(assessment.Advisory))
            rows.Add(new Text(TerminalText.Safe(assessment.Advisory), Style.Parse(TerminalTheme.Warning)));
        rows.Add(new Text(" "));
        rows.Add(new Text(text.Text(localOnly ? "Command.SentLocal" : "Command.SendOutput"), Style.Parse(TerminalTheme.Muted)));
        return new Rows(rows);
    }
}
