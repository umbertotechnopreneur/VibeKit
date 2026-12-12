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
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Resolves the shared terminal palette from the active theme definition.</summary>
internal static class TerminalTheme
{

    #region Properties

    internal static TerminalThemeDefinition Current { get; private set; } = TerminalThemeDefinition.Default;

    internal static string Background => Current.Colors.Background;
    internal static string Accent => Current.Colors.Accent;
    internal static string AccentSecondary => Current.Colors.AccentSecondary;
    internal static string Info => Current.Colors.Info;
    internal static string Primary => Current.Colors.Primary;

    #endregion

    #region Fields

    internal const string FieldValue = "#F5F5F5";
    internal const string White = "#FFFFFF";

    #endregion

    #region Properties

    internal static string Muted => Current.Colors.Muted;
    internal static string Divider => Current.Colors.Divider;
    internal static string Success => Current.Colors.Success;
    internal static string Warning => Current.Colors.Warning;
    internal static string Error => Current.Colors.Error;
    internal static string SelectionBackground => Current.Colors.SelectionBackground;
    internal static string SelectionForeground => Current.Colors.SelectionForeground;
    internal static string PositiveAction => $"{Background} on {Success}";
    internal static string NegativeAction => $"{TerminalThemeColors.NegativeActionForeground} on {TerminalThemeColors.NegativeActionBackground}";

    #endregion

    #region Methods

    /// <summary>Applies a validated catalog theme to subsequent terminal rendering.</summary>
    internal static void Apply(TerminalThemeDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(definition.Colors);
        Current = definition;
    }

    /// <summary>Returns an explicit emoji presentation for ambiguous icons or an ASCII fallback for constrained terminals.</summary>
    internal static string Icon(ConsoleRenderOptions options, string icon, string fallback)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(icon);
        ArgumentException.ThrowIfNullOrWhiteSpace(fallback);

        return options.NoEmoji ? fallback : icon switch
        {
            // Text-default symbols can occupy an emoji cell and visually consume the following space.
            "ℹ" or "⚙" or "🛡" or "⚠" or "⏱" or "✂" => icon + "\uFE0F",
            _ => icon
        };
    }

    /// <summary>Starts a label with an icon and one trailing space, leaving leading indentation to the layout.</summary>
    internal static string IconPrefix(ConsoleRenderOptions options, string icon, string fallback) =>
        options.NoEmoji ? $"{Icon(options, icon, fallback)}\u00A0" : $"{Icon(options, icon, fallback)} ";

    /// <summary>Creates one compact label-value metric for a dense, frameless session summary.</summary>
    internal static CompactTerminalMetric CompactMetric(string label, string value, string? valueColor = null) =>
        new(label, value, valueColor ?? Primary);

    /// <summary>Builds a frameless responsive grid of right-aligned labels and left-aligned values.</summary>
    internal static Grid PairGrid(
        IReadOnlyList<CompactTerminalMetric> metrics,
        int preferredPairs,
        int width,
        bool preservePairCount = false,
        int? firstLabelWidth = null)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(preferredPairs);
        var responsivePairs = width >= 112 ? 3 : width >= 96 ? 2 : 1;
        var pairs = preservePairCount ? preferredPairs : Math.Min(preferredPairs, responsivePairs);
        var labelWidths = metrics.Select(metric => TerminalText.Width(metric.Label + ":")).ToArray();
        var valueWidths = metrics.Select(metric => TerminalText.Width(metric.Value)).ToArray();
        while (!preservePairCount && pairs > 1)
        {
            // Each grid column has to fit its widest entry, even if those entries occur on different rows.
            var requiredWidth = pairs + (pairs - 1) * 2;
            for (var pair = 0; pair < pairs; pair++)
            {
                requiredWidth += Math.Max(pair == 0 ? firstLabelWidth ?? 0 : 0,
                    labelWidths.Where((_, index) => index % pairs == pair).DefaultIfEmpty().Max());
                requiredWidth += valueWidths.Where((_, index) => index % pairs == pair).DefaultIfEmpty().Max();
            }

            if (requiredWidth <= width) break;
            pairs--;
        }
        var grid = new Grid();

        var widestLabel = Math.Max(firstLabelWidth ?? 0, labelWidths.DefaultIfEmpty().Max());
        if (pairs == 1 && width - widestLabel - 1 < Math.Min(16, valueWidths.DefaultIfEmpty().Max()))
        {
            grid.AddColumn(new GridColumn { Padding = new Padding(0) });
            foreach (var metric in metrics)
            {
                grid.AddRow(new Text(TerminalText.PadLeft(metric.Label + ":", Math.Min(width, widestLabel)),
                    Style.Parse(Muted)));
                grid.AddRow(new Text(metric.Value, Style.Parse($"bold {metric.ValueColor}")));
            }
            return grid;
        }

        for (var pair = 0; pair < pairs; pair++)
        {
            grid.AddColumn(new GridColumn
            {
                Width = pair == 0 ? firstLabelWidth : null,
                Padding = new Padding(0, 0, 1, 0)
            }.RightAligned().NoWrap());
            grid.AddColumn(new GridColumn { Padding = new Padding(0, 0, pair + 1 < pairs ? 2 : 0, 0) }.LeftAligned());
        }

        for (var offset = 0; offset < metrics.Count; offset += pairs)
        {
            var row = new IRenderable[pairs * 2];

            for (var pair = 0; pair < pairs; pair++)
            {
                if (offset + pair < metrics.Count)
                {
                    var metric = metrics[offset + pair];

                    row[pair * 2] = new Text(metric.Label + ":", Style.Parse(Muted));
                    row[(pair * 2) + 1] = new Markup($"[bold {metric.ValueColor}]{Markup.Escape(metric.Value)}[/]");
                }
                else
                {
                    row[pair * 2] = new Text(string.Empty);
                    row[(pair * 2) + 1] = new Text(string.Empty);
                }
            }

            grid.AddRow(row);
        }

        return grid;
    }

    /// <summary>Writes an accessible 80%-width divider with a concise section label.</summary>
    internal static void WriteRule(IAnsiConsole console, string title, string? color = null, int indent = 0)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var targetWidth = Math.Max(1, (int)Math.Floor(console.Profile.Width * 0.8d));

        console.WriteLine();
        var rule = new ThemeSeparator(title, color, targetWidth);
        console.Write(indent > 0 ? new Padder(rule, new Padding(indent, 0, 0, 0)) : rule);
        console.WriteLine();
    }

    /// <summary>Writes an unboxed section with a continuous divider and escaped multiline content.</summary>
    internal static void WriteSection(IAnsiConsole console, string title, string content, string? color = null)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(content);
        WriteRule(console, title, color);

        foreach (var line in content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            console.MarkupLine($"  [{Primary}]{Markup.Escape(line)}[/]");
        }

        console.WriteLine();
    }

    /// <summary>Writes escaped multiline content under a colored label without surrounding it with a card.</summary>
    internal static void WriteBlock(IAnsiConsole console, string label, string content, string? color = null)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(content);
        console.MarkupLine($"[bold {color ?? Info}]{Markup.Escape(label)}[/]");

        foreach (var line in content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            console.MarkupLine($"  [{Primary}]{Markup.Escape(line)}[/]");
        }

        console.WriteLine();
    }

    #endregion
}

/// <summary>Pairs a compact status metric with its display styling.</summary>
internal sealed record CompactTerminalMetric(string Label, string Value, string ValueColor);
