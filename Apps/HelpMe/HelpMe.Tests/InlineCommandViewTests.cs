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

using System.Text.RegularExpressions;
using HelpMe.Models;
using HelpMe.Services;
using HelpMe.Views;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Tests;

/// <summary>Exercises the command waterfall without a real shell, terminal, or session database.</summary>
public sealed class InlineCommandViewTests
{
    /// <summary>A narrow viewport and its recovery do not switch screens or clear terminal history.</summary>
    [Theory]
    [InlineData("it", true)]
    [InlineData("en", false)]
    [InlineData("fr", true)]
    [InlineData("de", false)]
    [InlineData("es", true)]
    [InlineData("vi", false)]
    public void Resize_RetainsReviewAndDraft(string language, bool unicode)
    {
        var (console, writer, text) = Create(language, unicode);
        using var view = new InlineCommandView(console, text);
        var output = new InlineCommandOutput(console, text, view, Example(text));
        var draft = new ChatInputBuffer(80);
        Assert.True(draft.Insert("draft [red] 界"));
        output.BeginReply();
        foreach (var (width, height) in new[] { (120, 28), (40, 10), (16, 5), (36, 20), (120, 28) })
        {
            console.Profile.Width = width;
            console.Profile.Height = height;
            output.Paint(TimeSpan.FromSeconds(2), TimeSpan.Zero, CommandRunState.Running, draft, false, null);
        }
        Assert.Equal("draft [red] 界", draft.Text);
        var visible = writer.ToString();
        Assert.Contains("stdin", visible, StringComparison.Ordinal);
        Assert.Contains("00:00:02", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[?1049", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[2J", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[3J", visible, StringComparison.Ordinal);
    }

    /// <summary>Erasing a transient frame must return to its origin without moving into prior history.</summary>
    [Fact]
    public void Resize_OnlyReplacesOwnedRows()
    {
        var (console, writer, _) = Create("it", true);
        var region = new InlineTerminalRegion(console);
        Segment[][] rows = [[new Segment("first")], [new Segment("second")], [new Segment("third")]];
        region.Paint(rows, region.Size);
        var count = writer.GetStringBuilder().Length;
        region.Paint(rows, region.Size);
        Assert.Equal(count, writer.GetStringBuilder().Length);
        console.Profile.Width = 34;
        region.Paint([[new Segment("resized")]], region.Size);
        var patch = writer.ToString()[count..];
        Assert.Contains("resized", patch, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[3A", patch, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[2A", patch, StringComparison.Ordinal);
        Assert.True(region.Current);
        region.Erase();
        Assert.False(region.Current);
    }

    /// <summary>Replays terminal movement after shrink and expansion, including rows hidden by the smaller viewport.</summary>
    [Fact]
    public void Resize_ReplacesPromptAndClearsClippedRowsWithoutTouchingPreviousTurn()
    {
        var (console, writer, _) = Create("it", true);
        var region = new InlineTerminalRegion(console);
        var screen = Enumerable.Repeat(string.Empty, 30).ToArray();
        screen[0] = "previous turn";
        var cursor = 1;
        var saved = 1;
        foreach (var (width, height, rows) in new[] { (90, 22, 9), (32, 4, 2), (45, 6, 3), (125, 24, 4), (150, 24, 1) })
        {
            console.Profile.Width = width;
            console.Profile.Height = height;
            writer.GetStringBuilder().Clear();
            region.Paint(Enumerable.Range(0, rows).Select(index =>
                new[] { new Segment(index == rows - 1 ? "stdin > draft" : $"step {index}") }), region.Size);

            foreach (Match match in Regex.Matches(writer.ToString(), @"\x1b(?:[78]|\[[0-9;?]*[a-zA-Z])|\n|[^\r\n\x1b]+"))
            {
                var value = match.Value;
                if (value == "\n") cursor++;
                else if (value == "\u001b7") saved = cursor;
                else if (value == "\u001b8") cursor = saved;
                else if (value == "\u001b[2K") screen[cursor] = string.Empty;
                else if (value[0] != '\u001b') screen[cursor] += value;
                else if (value[^1] == 'A') cursor -= int.Parse(value[2..^1]);
                else if (value[^1] == 'B') cursor = Math.Min(height, cursor + int.Parse(value[2..^1]));
            }
            Assert.Equal(1, cursor);
            Assert.Equal("previous turn", screen[0]);
            Assert.Equal("stdin > draft", screen[rows]);
            Assert.Single(screen.Take(height + 1), line => line.Contains("stdin", StringComparison.Ordinal));
            Assert.All(screen.Take(height + 1).Skip(rows + 1), line => Assert.Empty(line));
        }
    }

    /// <summary>Checks that partial updates replace their own stream and earlier rows remain accessible.</summary>
    [Fact]
    public void Output_KeepsOrderedTailAndHidesPrivateReplies()
    {
        var (console, writer, text) = Create("it", true);
        using var view = new InlineCommandView(console, text);
        var output = new InlineCommandOutput(console, text, view, Example(text));
        output.Write(new([new("oldest", -1, false)], false, true));
        output.Write(new([new("a", -1, false)], false, true));
        output.Write(new([new("b", -1, false)], false, true));
        output.Write(new([new("partial", -1, false)], false, false));
        output.Write(new([new("warning", -1, false)], true, true));
        output.Write(new([new("final", -1, false)], false, true));
        Assert.True(output.HasEarlier);
        console.Write(new Rows(output.Finish(74, failed: false)));
        var visible = writer.ToString();
        Assert.DoesNotContain("oldest", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("partial", visible, StringComparison.Ordinal);
        Assert.Contains("stderr", visible, StringComparison.Ordinal);
        Assert.Contains("stdout", visible, StringComparison.Ordinal);
        Assert.Contains("final", visible, StringComparison.Ordinal);
        Assert.True(visible.IndexOf("warning", StringComparison.Ordinal) < visible.IndexOf("final", StringComparison.Ordinal));
        Assert.True(output.Handle(new('?', ConsoleKey.Oem2, true, false, false), true));
        Assert.True(view.Expanded);
        output.BeginReply();
        Assert.False(output.Handle(new('?', ConsoleKey.Oem2, true, false, false), true));
        output.EndReply(true);
        output.ForgetPrivateOutput();
        Assert.False(output.HasOutput);
    }

    /// <summary>Creates an in-memory console with explicitly sized terminal capabilities.</summary>
    private static (IAnsiConsole, StringWriter, LocalizationService) Create(string language, bool unicode)
    {
        var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(writer)
        });
        console.Profile.Capabilities.Unicode = unicode;
        console.Profile.Width = 80;
        console.Profile.Height = 24;
        var text = new LocalizationService();
        text.SetLanguage(language);
        return (console, writer, text);
    }

    /// <summary>Provides a fixed local assessment for rendering only.</summary>
    private static CommandPresentation Example(ILocalizationService text) =>
        new(text, "Get-Location", new CommandRiskAssessment(10, CommandRiskLevel.Low, "Read only.", false, null),
            "+ ", TerminalTheme.Success);
}
