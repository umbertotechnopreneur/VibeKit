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
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT - see LICENSE
 *
 * VBWR E */

using System.Globalization;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Paints a centered dialog over an inactive workspace in an existing alternate buffer.</summary>
internal sealed class TerminalOverlayPainter(IAnsiConsole console, Func<FullscreenFrame, IRenderable> backdrop,
    int maxWidth = 100, int maxHeight = 24, Func<FullscreenFrame, int>? topInset = null,
    Func<FullscreenFrame, int>? bottomInset = null, Func<string>? backdropVersion = null, int widthPercent = 100)
{
    private FullscreenFrame? _previousFrame;
    private string? _previousVersion;

    internal int ContentHeight => Math.Max(1, Geometry(CurrentFrame).Height - 4);
    internal int ContentWidth => Math.Max(1, Geometry(CurrentFrame).Width - 6);

    private FullscreenFrame CurrentFrame => new(console.Profile.Width, console.Profile.Height, TerminalTheme.Current.Id);

    /// <summary>Places the footer against the bottom of the dialog's current content area.</summary>
    internal void PaintWithFooter(IRenderable content, IReadOnlyList<IRenderable> footer, string title) =>
        Paint(new DockedContent(content, footer), title);

    /// <summary>Fills the area between the content and the footer, reserving the footer's physical rows.</summary>
    internal static IEnumerable<Segment> DockFooter(RenderOptions options, int width,
        IEnumerable<IEnumerable<Segment>> body, IReadOnlyList<IRenderable> footer)
    {
        var height = options.Height ?? options.ConsoleSize.Height;
        var footerLines = footer.SelectMany(item => Segment.SplitLines(item.Render(options, width)))
            .TakeLast(height).ToArray();
        var bodyHeight = height - footerLines.Length;

        var lines = body.Concat(Enumerable.Repeat<IEnumerable<Segment>>([], bodyHeight))
            .Take(bodyHeight).Concat(footerLines);
        var first = true;
        foreach (var line in lines)
        {
            if (!first) yield return Segment.LineBreak;
            first = false;
            foreach (var segment in line) yield return segment;
        }
    }

    /// <summary>Uses the dialog's assigned dimensions for a body and a bottom-aligned footer.</summary>
    private sealed class DockedContent(IRenderable content, IReadOnlyList<IRenderable> footer) : IRenderable
    {
        /// <summary>Measures the content and footer against the dialog width.</summary>
        public Measurement Measure(RenderOptions options, int maxWidth) => new(1, maxWidth);

        /// <summary>Renders content above the bottom-aligned footer.</summary>
        public IEnumerable<Segment> Render(RenderOptions options, int maxWidth) =>
            DockFooter(options, maxWidth, Segment.SplitLines(content.Render(options, maxWidth)), footer);
    }

    /// <summary>Requests a fresh rendering of the workspace on the next paint.</summary>
    internal void InvalidateBackdrop() => _previousFrame = null;

    /// <summary>Updates the dialog and repaints the workspace only when its geometry or content changes.</summary>
    internal void Paint(IRenderable content, string title)
    {
        var frame = CurrentFrame;
        var version = backdropVersion?.Invoke();
        IRenderable? workspace = null;

        if (_previousFrame != frame || _previousVersion != version)
        {
            frame = FullscreenViewport.BeginFrame(console, null);
            _previousFrame = frame;
            _previousVersion = version;
            workspace = backdrop(frame);
        }

        var bounds = Geometry(frame);
        if (workspace is not null || bounds.Width >= 7 && bounds.Height >= 5)
        {
            console.Write(new Overlay(workspace, content, title, bounds));
        }
    }

    /// <summary>Centers the panel within the requested insets and leaves a margin at both sides.</summary>
    private (int Left, int Top, int Width, int Height) Geometry(FullscreenFrame frame)
    {
        var width = Math.Max(0, frame.Width - 1);
        var height = Math.Max(0, frame.Height - 1);
        var top = Math.Clamp(topInset?.Invoke(frame) ?? 2, 0, height / 2);
        var bottom = Math.Clamp(bottomInset?.Invoke(frame) ?? 3, 0, height - top);
        var panelWidth = Math.Max(0, Math.Min(maxWidth, Math.Min(width - 8, width * widthPercent / 100)));
        var panelHeight = Math.Max(0, Math.Min(maxHeight, height - top - bottom));

        return ((width - panelWidth) / 2, top + (height - top - bottom - panelHeight) / 2, panelWidth, panelHeight);
    }

    /// <summary>Layers an opaque modal over dimmed, inactive workspace segments without changing the main scrollback.</summary>
    private sealed class Overlay(IRenderable? backdrop, IRenderable content, string title,
        (int Left, int Top, int Width, int Height) bounds) : IRenderable
    {
        /// <summary>Uses the same viewport width as the underlying workspace.</summary>
        public Measurement Measure(RenderOptions options, int maxWidth) =>
            backdrop?.Measure(options, maxWidth) ?? new Measurement(1, maxWidth);

        /// <summary>Emits the workspace first, then writes only the modal's fixed rectangle at absolute positions.</summary>
        public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
        {
            var backdropBackground = Style.Parse(TerminalTheme.Background).Foreground;
            var selectionBackground = Style.Parse(TerminalTheme.SelectionBackground).Foreground;
            foreach (var segment in backdrop?.Render(options, maxWidth) ?? [])
            {
                if (segment.IsLineBreak || segment.IsControlCode)
                {
                    yield return segment;
                    continue;
                }

                var current = segment.Style;
                var selected = current.Background == selectionBackground;
                yield return new Segment(segment.Text, new Style(
                    current.Foreground,
                    selected ? backdropBackground : current.Background, current.Decoration | Decoration.Dim));
            }

            if (bounds.Width < 7 || bounds.Height < 5) yield break;

            var outline = Style.Parse($"{TerminalTheme.Accent} on {TerminalTheme.Background}");
            var fill = Style.Parse($"{TerminalTheme.Primary} on {TerminalTheme.Background}");
            var innerWidth = bounds.Width - 6;
            var innerHeight = bounds.Height - 4;
            var shadedContent = new FormSurface(content, fitViewport: false);
            var lines = Segment.SplitLines(shadedContent.Render(options with { Height = innerHeight }, innerWidth))
                .Take(innerHeight).ToArray();
            var horizontal = options.Unicode ? '─' : '-';
            var vertical = options.Unicode ? "│" : "|";
            var heading = TerminalText.Clip(title, bounds.Width - 6);
            var headingLength = TerminalText.Width(heading);

            yield return Position(bounds.Top);
            yield return new Segment((options.Unicode ? "╭─ " : "+- ") + heading + " "
                + new string(horizontal, bounds.Width - headingLength - 5)
                + (options.Unicode ? "╮" : "+"), outline);

            for (var row = 1; row < bounds.Height - 1; row++)
            {
                yield return Position(bounds.Top + row);
                yield return new Segment(vertical, outline);
                yield return new Segment("  ", fill);
                var used = 0;
                if (row - 2 >= 0 && row - 2 < lines.Length)
                {
                    foreach (var segment in lines[row - 2])
                    {
                        if (segment.IsControlCode || segment.IsLineBreak) continue;
                        var fitted = TerminalText.Clip(segment.Text, innerWidth - used);
                        yield return new Segment(fitted, segment.Style, segment.Link);
                        used += TerminalText.Width(fitted);
                        if (used >= innerWidth) break;
                    }
                }
                yield return new Segment(new string(' ', innerWidth - used + 2), fill);
                yield return new Segment(vertical, outline);
            }

            yield return Position(bounds.Top + bounds.Height - 1);
            yield return new Segment((options.Unicode ? "╰" : "+") + new string(horizontal, bounds.Width - 2)
                + (options.Unicode ? "╯" : "+"), outline);
        }

        /// <summary>Moves within the alternate buffer without adding lines or scrolling the workspace.</summary>
        private Segment Position(int row) => Segment.Control(
            string.Create(CultureInfo.InvariantCulture, $"\u001b[{row + 1};{bounds.Left + 1}H"));
    }
}
