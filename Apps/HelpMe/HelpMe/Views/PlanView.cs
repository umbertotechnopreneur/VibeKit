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
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Displays a proposed plan and collects execution and outcome decisions.</summary>
public interface IPlanView
{

    #region Methods

    /// <summary>Displays ordered progress and the explicit resume command without executing any step.</summary>
    void Render(ExecutionPlan plan);

    /// <summary>Confirms starting or resuming guidance while each command still requires its own approval.</summary>
    bool ConfirmStart();

    /// <summary>Requires the user to compare observed output with the declared outcome after a successful check.</summary>
    bool ConfirmOutcome(PlanStep step);

    #endregion
}

/// <summary>Presents a saved plan and captures explicit progress confirmations for each step.</summary>
public sealed class PlanView(IAnsiConsole console, ILocalizationService text, IConsoleShellView shell) : IPlanView
{

    #region Methods

    /// <summary>Displays ordered progress and the explicit resume command without executing any step.</summary>
    public void Render(ExecutionPlan plan)
    {
        TerminalSession.For(console).SetMode(ConversationDisplayMode.Plan);
        TerminalTurnHeader.Write(console, text, TerminalTurnKind.Plan);
        var rows = new List<IRenderable>
        {
            TerminalTheme.PairGrid(
            [
                TerminalTheme.CompactMetric(text.Text("Chat.GoalLabel"), TerminalText.Safe(plan.Goal), TerminalTheme.Accent),
                TerminalTheme.CompactMetric(text.Text("Chat.DirectoryLabel"), TerminalText.Safe(plan.Directory))
            ], preferredPairs: 1, width: console.Profile.Width),
            new Text(" ")
        };
        var completed = plan.Steps.Count(step => step.Status == PlanStepStatus.Completed);
        const int meterWidth = 12;
        var filled = meterWidth * completed / Math.Max(1, plan.Steps.Count);
        var unicode = console.Profile.Capabilities.Unicode && !shell.Options.NoEmoji;
        var progress = new Paragraph();
        progress.Append(new string(unicode ? '━' : '#', filled), Style.Parse(TerminalTheme.Success));
        progress.Append(new string(unicode ? '─' : '-', meterWidth - filled), Style.Parse(TerminalTheme.Muted));
        progress.Append("  " + text.Text("Plan.Progress", completed, plan.Steps.Count), Style.Parse(TerminalTheme.Primary));
        rows.Add(progress);

        for (var index = 0; index < plan.Steps.Count; index++)
        {
            var step = plan.Steps[index];
            var tone = step.Status switch
            {
                PlanStepStatus.Completed => TerminalTheme.Success,
                PlanStepStatus.NeedsReview or PlanStepStatus.Running => TerminalTheme.Warning,
                _ => TerminalTheme.Muted
            };
            rows.Add(new Text(" "));
            rows.Add(new Text($"{index + 1}. {TerminalText.Safe(step.Label)}", Style.Parse($"bold {TerminalTheme.Primary}")));
            rows.Add(TerminalTheme.PairGrid(
            [
                TerminalTheme.CompactMetric(text.Text("Plan.Status"), text.Text("Plan." + step.Status), tone),
                TerminalTheme.CompactMetric(text.Text("Plan.Expected"), TerminalText.Safe(step.Expected))
            ], preferredPairs: 1, width: console.Profile.Width));
        }

        rows.Add(new Text(" "));
        rows.Add(new Text(text.Text("Plan.Resume"), Style.Parse(TerminalTheme.Muted)));
        rows.Add(new Text("hm --plan --resume " + plan.Id, Style.Parse($"bold {TerminalTheme.Info}")));
        var content = new Rows(rows);
        console.Write(content);
        TerminalSession.For(console).History.Add(TerminalTurnKind.Plan, plan.Goal, content,
            plan.Goal.Length + plan.Directory.Length + plan.Steps.Sum(step => step.Label.Length + step.Expected.Length));
        console.WriteLine();
    }

    /// <summary>Confirms starting or resuming guidance while each command still requires its own approval.</summary>
    public bool ConfirmStart()
    {
        using var state = new TerminalStateScope(console, text, TerminalActivityState.NeedsInput);

        TerminalPromptDock.Align(console, reservedRows: 2);

        return TerminalConversationPrompt.Confirm(console, text, text.Text("Plan.Start"));
    }

    /// <summary>Requires the user to compare observed output with the declared outcome after a successful check.</summary>
    public bool ConfirmOutcome(PlanStep step)
    {
        using var state = new TerminalStateScope(console, text, TerminalActivityState.NeedsInput);

        TerminalPromptDock.Align(console, reservedRows: 2);

        return TerminalConversationPrompt.Confirm(console, text, text.Text("Plan.Outcome", step.Expected));
    }

    #endregion
}
