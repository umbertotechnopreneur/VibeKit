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
using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Shares a readable, indented text column between static and animated conversation output.</summary>
internal static class ConversationText
{

    #region Fields

    internal const int MaximumWidth = 108;

    #endregion

    #region Methods

    /// <summary>Fits the waterfall column and its left margin to the available terminal cells.</summary>
    internal static (int Width, int Indent) Column(IAnsiConsole console)
    {
        var width = Math.Max(1, Math.Min(MaximumWidth, console.Profile.Width - 1));
        var indent = Math.Min(2, width - 1);
        return (width - indent, indent);
    }

    /// <summary>Lets Spectre wrap styled text before writing it without clearing or redrawing terminal history.</summary>
    internal static void Write(IAnsiConsole console, IRenderable content, bool animate = false,
        int chunkSize = 1, CancellationToken cancellationToken = default)
    {
        var (width, indent) = Column(console);
        if (TerminalSession.For(console).TurnBorder?.Parent is not null) width = Math.Max(1, width - indent);
        var options = new RenderOptions(console.Profile.Capabilities, new Size(console.Profile.Width, console.Profile.Height));
        var segments = content.Render(options, width);
        var gutter = TerminalSession.For(console).TurnBorder?.Gutter(indent, options.Unicode) ?? new string(' ', indent);

        foreach (var line in Segment.SplitLines(segments))
        {
            cancellationToken.ThrowIfCancellationRequested();
            console.Markup(gutter);

            foreach (var segment in line)
            {
                if (!animate)
                {
                    console.Write(new Text(segment.Text, segment.Style));
                    continue;
                }

                WriteAnimated(console, segment, Math.Max(1, chunkSize), cancellationToken);
            }

            console.WriteLine();
        }
    }

    /// <summary>Separates content vertically while continuing any active section edge.</summary>
    internal static void Blank(IAnsiConsole console)
    {
        var indent = Column(console).Indent;
        if (TerminalSession.For(console).TurnBorder is { } border)
            console.Markup(border.Gutter(indent, console.Profile.Capabilities.Unicode));
        console.WriteLine();
    }

    #endregion

    #region Implementation

    /// <summary>Types already wrapped styled segments in complete Unicode graphemes using a bounded animation budget.</summary>
    private static void WriteAnimated(IAnsiConsole console, Segment segment, int chunkSize, CancellationToken cancellationToken)
    {
        var elements = StringInfo.GetTextElementEnumerator(segment.Text);
        var chunk = new StringBuilder();
        var count = 0;

        while (elements.MoveNext())
        {
            cancellationToken.ThrowIfCancellationRequested();
            chunk.Append(elements.GetTextElement());

            if (++count < chunkSize)
            {
                continue;
            }

            console.Write(new Text(chunk.ToString(), segment.Style));
            chunk.Clear();
            count = 0;
            Thread.Sleep(4);
        }

        if (chunk.Length > 0)
        {
            console.Write(new Text(chunk.ToString(), segment.Style));
        }
    }

    #endregion
}
