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


using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Gives fullscreen views consistent notice, action, and shortcut rows without enclosing frames.</summary>
internal static class FullscreenFooter
{

    #region Fields

    internal const int NoticeRows = 2;
    internal const int ActionsRows = 2;
    internal const int HintRows = 2;
    internal const int SingleLineHeight = NoticeRows + ActionsRows;

    #endregion

    #region Methods

    /// <summary>Reserves the shared footer rows while allowing a notice to use additional space.</summary>
    internal static int Height(int noticeRows = NoticeRows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(noticeRows, NoticeRows);

        return checked(noticeRows + ActionsRows + HintRows);
    }

    /// <summary>Aligns notices and shortcuts with the action row beneath one full-width separator.</summary>
    internal static IRenderable Create(
        IRenderable notice,
        IRenderable actions,
        IRenderable? hints = null,
        int noticeRows = NoticeRows)
    {
        ArgumentNullException.ThrowIfNull(notice);
        ArgumentNullException.ThrowIfNull(actions);
        _ = Height(noticeRows);

        var footer = new Layout("fullscreen-footer");
        var noticeLayout = new Layout("notice", new Rows(new Text(" "), Inset(notice))).Size(noticeRows);
        var actionLayout = new Layout("actions", new Rows(new ThemeSeparator(), Inset(actions))).Size(ActionsRows);
        return hints is null ? footer.SplitRows(noticeLayout, actionLayout)
            : footer.SplitRows(noticeLayout, actionLayout,
                new Layout("hints", new Rows(Inset(hints), new Text(" "))).Size(HintRows));
    }

    /// <summary>Highlights the keys and keeps their descriptions readable alongside the action row.</summary>
    internal static IRenderable Shortcuts(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return new ShortcutLine(value);
    }

    /// <summary>Chooses the localized compact shortcut row when the full text exceeds the content width.</summary>
    internal static IRenderable Shortcuts(string value, string compactValue, int availableWidth)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(compactValue);

        return new ShortcutLine(new Segment(value).CellCount() > availableWidth ? compactValue : value);
    }

    #endregion

    #region Implementation

    /// <summary>Matches the horizontal margins of shared fullscreen headings and form fields.</summary>
    private static Padder Inset(IRenderable content) => new(content, new Padding(2, 0, 2, 0));

    #endregion

    #region Types

    /// <summary>Keeps literal shortcut descriptions on one terminal row with distinct label and action styles.</summary>
    private sealed class ShortcutLine(string value) : IRenderable
    {

        #region Methods

        /// <summary>Measures the complete shortcut row within the available terminal width.</summary>
        public Measurement Measure(RenderOptions options, int maxWidth) =>
            new(0, Math.Min(new Segment(value).CellCount(), Math.Max(0, maxWidth)));

        /// <summary>Preserves literal labels, punctuation, and actions while clipping complete terminal cells.</summary>
        public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
        {
            var label = Style.Parse(TerminalTheme.Primary);
            var divider = Style.Parse(TerminalTheme.Divider);
            var key = Style.Parse($"bold {TerminalTheme.Info}");
            var segments = new List<Segment>();
            var start = 0;

            while (start < value.Length)
            {
                var separator = value.AsSpan(start).IndexOfAny('|', '·');
                var end = separator < 0 ? value.Length : start + separator;
                var colon = value.IndexOf(':', start, end - start);

                if (colon < 0)
                {
                    segments.Add(new Segment(value[start..end], label));
                }
                else
                {
                    segments.Add(new Segment(value[start..(colon + 1)], key));
                    segments.Add(new Segment(value[(colon + 1)..end], label));
                }

                if (separator >= 0)
                {
                    segments.Add(new Segment(value[end..(end + 1)], divider));
                }

                start = end + 1;
            }

            return maxWidth > 0 ? Segment.Truncate(segments, maxWidth) : [];
        }

        #endregion
    }

    #endregion
}
