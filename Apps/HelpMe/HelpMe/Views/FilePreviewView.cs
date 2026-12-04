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

/// <summary>Displays generated files and asks the user to review them.</summary>
public interface IFilePreviewView
{

    #region Methods

    /// <summary>Renders concrete file mappings, byte counts, and collision warnings from an immutable snapshot.</summary>
    void Render(FilePreview preview);

    /// <summary>Offers individual command review after the complete effect snapshot, defaulting to no action.</summary>
    bool ConfirmReview();

    #endregion
}

/// <summary>Presents local file previews and captures the user's explicit review decision.</summary>
public sealed class FilePreviewView(IAnsiConsole console, ILocalizationService text) : IFilePreviewView
{

    #region Methods

    /// <summary>Renders concrete file mappings, byte counts, and collision warnings from an immutable snapshot.</summary>
    public void Render(FilePreview preview)
    {
        TerminalTheme.WriteRule(console, text.Text("Preview.Help"), TerminalTheme.Accent);
        console.Write(new Text(text.Text("Preview.Snapshot"), Style.Parse(TerminalTheme.Info)));
        console.WriteLine();
        console.WriteLine();
        string[] labels = [text.Text("Preview.Source"), text.Text("Preview.Target"), text.Text("Preview.Bytes"), text.Text("Plan.Status")];
        var rows = preview.Effects.Select(effect => new[]
        {
            TerminalTheme.CompactMetric(labels[0], TerminalText.VisibleControls(effect.Source)),
            TerminalTheme.CompactMetric(labels[1], effect.Destination is null
                ? text.Text("Preview.Delete") : TerminalText.VisibleControls(effect.Destination)),
            TerminalTheme.CompactMetric(labels[2], effect.Bytes.ToString("N0", text.Culture)),
            TerminalTheme.CompactMetric(labels[3], text.Text(effect.Collision ? "Preview.Collision" : "Preview.Ready"),
                effect.Collision ? TerminalTheme.Warning : TerminalTheme.Success)
        }).ToArray();
        var tableWidth = labels.Select((label, column) => 2 + rows.Select(row => TerminalText.Width(row[column].Value))
            .Prepend(TerminalText.Width(label)).Max()).Sum();
        var stacked = tableWidth > console.Profile.Width;
        var table = TerminalTable.Create(labels);
        table.Columns[2].RightAligned();
        foreach (var metrics in rows)
        {
            if (stacked)
            {
                console.Write(TerminalTheme.PairGrid(metrics, preferredPairs: 1, width: console.Profile.Width));
                console.WriteLine();
            }
            else
            {
                table.AddRow(metrics.Select(metric => new Text(metric.Value, Style.Parse(metric.ValueColor))).ToArray());
            }
        }

        if (!stacked) console.Write(table);
        console.Write(new Text(text.Text("Preview.Total", preview.Effects.Count, preview.Effects.Sum(effect => effect.Bytes)),
            Style.Parse($"bold {TerminalTheme.Primary}")));
        console.WriteLine();
    }

    /// <summary>Offers individual command review after the complete effect snapshot, defaulting to no action.</summary>
    public bool ConfirmReview() => TerminalConversationPrompt.Confirm(console, text, text.Text("Preview.Review"));

    #endregion
}
