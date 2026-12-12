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


using System.Globalization;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Aligns the terminal mark, current screen, and project metadata across fullscreen views.</summary>
internal static class FullscreenHeader
{

    #region Fields

    internal const int Height = 3;
    private const string RepositoryUrl = "https://github.com/umbertotechnopreneur/PromptMeUp";
    private static readonly string Version = typeof(FullscreenHeader).Assembly.GetName().Version?.ToString(3)
        ?? throw new InvalidOperationException("The application version is missing.");

    #endregion

    #region Methods

    /// <summary>Places a product row above a single full-width divider and a blank line.</summary>
    internal static IRenderable Create(string title, ConsoleRenderOptions options, bool showRepository = false,
        Func<int, bool, string?>? rightStatus = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(options);

        return new Rows(
            new Padder(new HeaderLine(title, options, showRepository, rightStatus), new Padding(2, 0, 2, 0)),
            new ThemeSeparator(),
            new Text(" "));
    }

    #endregion

    #region Types

    /// <summary>Keeps release metadata at the right edge while allowing the view title to shrink.</summary>
    private sealed class HeaderLine(string title, ConsoleRenderOptions renderOptions, bool showRepository,
        Func<int, bool, string?>? rightStatus) : IRenderable
    {

        #region Methods

        /// <summary>Uses the full available line for the two ends of the header.</summary>
        public Measurement Measure(RenderOptions options, int maxWidth) =>
            new(Math.Min(1, Math.Max(0, maxWidth)), Math.Max(0, maxWidth));

        /// <summary>Emits a single row without splitting graphemes or letting a long title wrap.</summary>
        public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
        {
            var width = Math.Max(0, maxWidth);
            var project = showRepository ? "GitHub" : null;
            var metadata = project is null ? $"v{Version}" : $"v{Version}  ·  {project}";
            var metadataWidth = new Segment(metadata).CellCount();

            if (width < metadataWidth + 5)
            {
                yield return new Segment(Fit($"hm  v{Version}", width, options.Capabilities.Unicode),
                    Style.Parse(TerminalTheme.Primary));
                yield break;
            }

            var unicode = options.Capabilities.Unicode;
            var mark = unicode && !renderOptions.NoEmoji ? "›_ " : ">_ ";
            var brand = width >= 44 ? mark + "HelpMe" : "hm";
            var separator = unicode ? "  │  " : "  |  ";
            var leftWidth = new Segment(brand + separator).CellCount();
            var titleWidth = TerminalText.Width(title);
            var status = rightStatus?.Invoke(width - leftWidth - titleWidth - 2, unicode);
            if (status is not null)
            {
                yield return new Segment(brand, Style.Parse("bold " + TerminalTheme.Accent));
                yield return new Segment(separator, Style.Parse(TerminalTheme.Divider));
                yield return new Segment(title, Style.Parse("bold " + TerminalTheme.Primary));
                var statusWidth = TerminalText.Width(Markup.Remove(status));
                yield return new Segment(new string(' ', width - leftWidth - titleWidth - statusWidth));
                foreach (var segment in ((IRenderable)new Markup(status)).Render(options, statusWidth))
                    yield return segment;
                yield break;
            }

            var room = width - leftWidth - metadataWidth - 2;
            if (room < 1)
            {
                separator = " ";
                leftWidth = new Segment(brand + separator).CellCount();
                room = width - leftWidth - metadataWidth - 1;
            }

            var screen = Fit(title, room, unicode);
            yield return new Segment(brand, Style.Parse("bold " + TerminalTheme.Accent));
            yield return new Segment(separator, Style.Parse(TerminalTheme.Divider));
            yield return new Segment(screen, Style.Parse("bold " + TerminalTheme.Primary));
            yield return new Segment(new string(' ', width - metadataWidth - leftWidth - new Segment(screen).CellCount()));
            yield return new Segment($"v{Version}", Style.Parse(TerminalTheme.Muted));

            if (project is not null)
            {
                yield return new Segment("  ·  ", Style.Parse(TerminalTheme.Divider));

                foreach (var segment in ((IRenderable)new Markup($"[underline {TerminalTheme.Info} link={RepositoryUrl}]{project}[/]"))
                    .Render(options, new Segment(project).CellCount()))
                {
                    yield return segment;
                }
            }
        }

        #endregion

        #region Implementation

        /// <summary>Clips header text by terminal-cell width and preserves complete Unicode text elements.</summary>
        private static string Fit(string value, int width, bool unicode)
        {
            if (width <= 0)
            {
                return string.Empty;
            }

            if (new Segment(value).CellCount() <= width)
            {
                return value;
            }

            var marker = unicode ? "…" : ".";
            var budget = width - new Segment(marker).CellCount();
            var elements = StringInfo.GetTextElementEnumerator(value);
            var cells = 0;
            var end = 0;

            while (elements.MoveNext())
            {
                var element = elements.GetTextElement();
                var elementWidth = new Segment(element).CellCount();

                if (cells + elementWidth > budget)
                {
                    break;
                }

                cells += elementWidth;
                end = elements.ElementIndex + element.Length;
            }

            return value[..end] + marker;
        }

        #endregion
    }

    #endregion
}
