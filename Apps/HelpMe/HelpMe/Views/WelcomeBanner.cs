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

/// <summary>Draws the shared product wordmark with active theme colors and an optional compact presentation.</summary>
internal sealed class WelcomeBanner(bool compact = false) : IRenderable
{

    #region Fields

    private static readonly IReadOnlyDictionary<char, string[]> Glyphs = new Dictionary<char, string[]>
    {
        ['H'] = ["█  █", "█  █", "████", "█  █", "█  █"],
        ['E'] = ["████", "█   ", "███ ", "█   ", "████"],
        ['L'] = ["█   ", "█   ", "█   ", "█   ", "████"],
        ['P'] = ["███ ", "█  █", "███ ", "█   ", "█   "],
        ['M'] = ["█   █", "██ ██", "█ █ █", "█   █", "█   █"]
    };
    internal static int ArtworkHeight => Glyphs['H'].Length;
    #endregion

    #region Methods

    /// <summary>Adds the shared wordmark to a scrolling surface with one blank row on either side.</summary>
    internal static void Render(IAnsiConsole console, bool compact)
    {
        console.WriteLine();
        console.Write(new WelcomeBanner(compact));
        console.WriteLine();
    }

    /// <summary>Allows the containing view to center either the complete artwork or the compact product name.</summary>
    public Measurement Measure(RenderOptions options, int maxWidth) =>
        CreateContent(options, maxWidth).Measure(options, maxWidth);

    /// <summary>Rebuilds the color bands at render time so previews and theme changes remain consistent.</summary>
    public IEnumerable<Segment> Render(RenderOptions options, int maxWidth) =>
        CreateContent(options, maxWidth).Render(options, maxWidth);

    #endregion

    #region Implementation

    /// <summary>Keeps the product name readable when the full wordmark cannot fit.</summary>
    private IRenderable CreateContent(RenderOptions options, int maxWidth)
    {
        const string word = "HELPME";

        if (compact || maxWidth < 31)
        {
            return new Text("HelpMe", Style.Parse("bold " + TerminalTheme.Accent));
        }

        Color first = Style.Parse(TerminalTheme.Accent).Foreground;
        Color last = Style.Parse(TerminalTheme.AccentSecondary).Foreground;
        var styles = new Style[word.Length];
        for (var index = 0; index < styles.Length; index++)
        {
            byte Channel(byte start, byte end) => (byte)(start + (end - start) * index / (styles.Length - 1));
            var color = new Color(Channel(first.R, last.R), Channel(first.G, last.G), Channel(first.B, last.B));
            styles[index] = new Style(color, decoration: Decoration.Bold);
        }

        var rows = new List<IRenderable>();

        for (var row = 0; row < ArtworkHeight; row++)
        {
            var line = new Paragraph();
            for (var glyph = 0; glyph < word.Length; glyph++)
            {
                if (glyph > 0) line.Append(glyph == 4 ? "  " : " ");
                var pixels = Glyphs[word[glyph]][row];
                line.Append(options.Capabilities.Unicode ? pixels : pixels.Replace('█', '#'),
                    styles[glyph]);
            }

            rows.Add(line);
        }
        return new Rows(rows);
    }

    #endregion
}
