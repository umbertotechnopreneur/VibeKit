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


using System.Text.RegularExpressions;
using HelpMe.Models;
using HelpMe.Services;
using HelpMe.Views;
using Spectre.Console;

namespace HelpMe.Tests;

/// <summary>Verifies shell banner behavior.</summary>
public sealed class ShellBannerTests
{

    #region Methods

    /// <summary>Verifies that help ends with the shared banner and process exit does not duplicate it.</summary>
    [Theory]
    [InlineData(48, true)]
    [InlineData(120, false)]
    public void HelpThenExit_RendersOneCompleteProjectBanner(int width, bool noEmoji)
    {
        var (console, output, text, shell) = CreateConsole(width, noEmoji);

        new HelpView(console, text, shell, new AboutView(console, text, shell, BuildInformationReader.Read())).Render();
        var help = output.ToString();
        shell.RenderFooter();

        Assert.Equal(help, output.ToString());
        var compact = Compact(help);
        Assert.Contains(Compact(text.Text("Footer.Thanks")), compact, StringComparison.Ordinal);
        Assert.Contains(Compact(text.Text("Footer.Support")), compact, StringComparison.Ordinal);
        Assert.Contains("https://github.com/umbertotechnopreneur/PromptMeUp", compact, StringComparison.Ordinal);
        Assert.Contains("Copyright(c)umbertogiacobbi.biz", compact, StringComparison.Ordinal);
        Assert.Contains("--ai-settings", compact, StringComparison.Ordinal);
        Assert.True(help.LastIndexOf("--dry-run", StringComparison.Ordinal) < help.IndexOf("hm · help me", StringComparison.Ordinal));
    }

    /// <summary>Verifies that the prompt header omits the redundant current directory.</summary>
    [Theory]
    [InlineData(48, true)]
    [InlineData(120, false)]
    public void Header_DoesNotRenderCurrentDirectory(int width, bool noEmoji)
    {
        var (_, output, text, shell) = CreateConsole(width, noEmoji);
        const string directory = "/workspace/[draft]/project with spaces/subdirectory";

        shell.RenderHeader("query", AppSettings.Default with { Language = "it" }, true);

        var compact = Compact(output.ToString());
        Assert.DoesNotContain(Compact(text.Text("Shell.CurrentDirectory")), compact, StringComparison.Ordinal);
        Assert.DoesNotContain(Compact(directory), compact, StringComparison.Ordinal);
    }

    /// <summary>Checks the startup summary's separator column with all locales, icon modes and a narrow layout.</summary>
    [Theory]
    [InlineData("it", 104, false)]
    [InlineData("en", 104, false)]
    [InlineData("fr", 104, false)]
    [InlineData("de", 104, false)]
    [InlineData("es", 104, false)]
    [InlineData("vi", 104, false)]
    [InlineData("it", 104, true)]
    [InlineData("it", 80, false)]
    public void Header_AlignsFieldSeparatorsByTerminalCell(string language, int width, bool noEmoji)
    {
        var (_, output, text, shell) = CreateConsole(width, noEmoji);
        text.SetLanguage(language);
        shell.RenderHeader("query", AppSettings.Default with { Language = language }, true);

        var lines = output.ToString().Split('\n');
        var fields = new[] { text.Text("Status.Language"), text.Text("Status.Model"), text.Text("Shell.Thinking"), "AI" };
        var positions = fields.Select(field =>
        {
            var label = field + ":";
            var line = Assert.Single(lines, line => line.Contains(label, StringComparison.Ordinal));
            var beforeColon = line[..(line.IndexOf(label, StringComparison.Ordinal) + field.Length)];
            Assert.DoesNotContain("\uFE0F", beforeColon, StringComparison.Ordinal);
            return TerminalText.Width(beforeColon);
        }).ToArray();

        Assert.Equal(positions[0], positions[2]);
        Assert.Equal(positions[1], positions[3]);
        if (width < 96) Assert.Equal(positions[0], positions[1]);
    }

    /// <summary>Verifies wrapped direct notices retain the same two-cell left margin as conversation text.</summary>
    [Fact]
    public void Notice_WrappedLinesKeepTwoCellIndent()
    {
        var (_, output, text, shell) = CreateConsole(48, noEmoji: true);

        shell.RenderNotice(text.Text("Direct.Active"));

        var lines = output.ToString().Split('\n').Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
        Assert.True(lines.Length > 1);
        Assert.All(lines, line => Assert.StartsWith("  ", line, StringComparison.Ordinal));
    }

    /// <summary>Closing a session shows its command outcomes and only a relevant cost, without detailed token accounting.</summary>
    [Theory]
    [InlineData(0, 0, 0, true)]
    [InlineData(2, 1, 12, true)]
    [InlineData(0, 1, 0, false)]
    public void RuntimeStatus_FinalSummary_IsProportionate(int executed, int cancelled, int cents, bool costKnown)
    {
        var (_, output, text, shell) = CreateConsole(80, noEmoji: true);
        shell.RenderRuntimeStatus(ShellRuntimeStatus.FromSettings(AppSettings.Default) with
        {
            FinalCommands = new SessionCommandCounts(executed, cancelled),
            RunningCostUsd = cents / 100m,
            SessionCostKnown = costKnown
        });
        var rendered = output.ToString();
        Assert.Contains(executed == 0 && cancelled == 0 ? text.Text("Chat.NoCommands")
            : text.Text("Shell.FinalCommands", executed, cancelled), rendered, StringComparison.Ordinal);
        if (cents > 0 || !costKnown)
            Assert.Contains(text.Text("Shell.FinalCost", costKnown ? "0,12 USD" : text.Text("Costs.Unavailable")), rendered, StringComparison.Ordinal);
        else
            Assert.Equal(text.Text("Chat.NoCommands"), rendered.Trim());
        Assert.DoesNotContain(text.Text("Shell.ContextBudget"), rendered, StringComparison.Ordinal);
    }

    /// <summary>Verifies active context and operating budgets remain distinct from last-call and cumulative usage.</summary>
    [Theory]
    [InlineData(48, true)]
    [InlineData(120, false)]
    public void RuntimeStatus_RendersSeparateActiveContextAndUsage(int width, bool noEmoji)
    {
        var (_, output, text, shell) = CreateConsole(width, noEmoji);
        var status = ShellRuntimeStatus.FromSettings(AppSettings.Default) with
        {
            ActiveContextTokens = 8_400,
            ContextWindowTokens = 1_050_000,
            ContextBudgetTokens = 16_000,
            ContextTotalTokens = 987_654,
            InputTokens = 710,
            OutputTokens = 95,
            MemoryCount = 4,
            MemoryTokens = 620,
            SessionInputTokens = 2_300,
            SessionOutputTokens = 450,
            HasSessionUsage = true
        };

        shell.RenderRuntimeStatus(status);

        var compact = Compact(output.ToString());
        Assert.Contains(Compact(text.Text("Shell.ActiveContext")), compact, StringComparison.Ordinal);
        Assert.Contains("~8.400/1.050.000·0,8%", compact, StringComparison.Ordinal);
        Assert.Contains(Compact(text.Text("Shell.ContextBudget")), compact, StringComparison.Ordinal);
        Assert.Contains("~8.400/16.000·52,5%", compact, StringComparison.Ordinal);
        Assert.Contains(Compact(text.Text("Shell.MemoryUsageValue", 4, "620")), compact, StringComparison.Ordinal);
        Assert.Contains(Compact(text.Text("Shell.LastInput") + ":710"), compact, StringComparison.Ordinal);
        Assert.Contains(Compact(text.Text("Shell.LastOutput") + ":95"), compact, StringComparison.Ordinal);
        Assert.Contains(Compact(text.Text("Shell.SessionInput") + ":" + 2_300.ToString("N0")), compact, StringComparison.Ordinal);
        Assert.Contains(Compact(text.Text("Shell.SessionOutput") + ":450"), compact, StringComparison.Ordinal);
        Assert.DoesNotContain(Compact(text.Text("Shell.Context")), compact, StringComparison.Ordinal);
        Assert.DoesNotContain("987", compact, StringComparison.Ordinal);
    }

    /// <summary>Verifies absent active estimates retain the known capacities without inventing zero utilization.</summary>
    [Theory]
    [InlineData(48, true)]
    [InlineData(120, false)]
    public void RuntimeStatus_WithoutActiveEstimate_RendersUnavailableAndCapacity(int width, bool noEmoji)
    {
        var (_, output, text, shell) = CreateConsole(width, noEmoji);
        var status = ShellRuntimeStatus.FromSettings(AppSettings.Default) with
        {
            ContextWindowTokens = 1_050_000,
            ContextBudgetTokens = 16_000,
            ContextTotalTokens = 8_050,
            InputTokens = 710,
            OutputTokens = 95
        };

        shell.RenderRuntimeStatus(status);

        var compact = Compact(output.ToString());
        var unavailable = Compact(text.Text("Costs.Unavailable"));
        Assert.Contains(unavailable + "/1.050.000", compact, StringComparison.Ordinal);
        Assert.Contains(unavailable + "/16.000", compact, StringComparison.Ordinal);
        Assert.Contains(Compact(text.Text("Shell.LastInput") + ":710"), compact, StringComparison.Ordinal);
        Assert.Contains(Compact(text.Text("Shell.LastOutput") + ":95"), compact, StringComparison.Ordinal);
        Assert.DoesNotContain("~0/", compact, StringComparison.Ordinal);
        Assert.DoesNotContain("%", compact, StringComparison.Ordinal);
        Assert.DoesNotContain(Compact(text.Text("Shell.SessionInput")), compact, StringComparison.Ordinal);
        Assert.DoesNotContain(Compact(text.Text("Shell.SessionOutput")), compact, StringComparison.Ordinal);
    }

    #endregion

    #region Implementation

    /// <summary>Creates a fixed-width in-memory console without touching the process environment.</summary>
    private static (IAnsiConsole Console, StringWriter Output, LocalizationService Text, ConsoleShellView Shell) CreateConsole(
        int width, bool noEmoji)
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(output)
        });
        console.Profile.Width = width;
        var text = new LocalizationService();
        text.SetLanguage("it");
        var shell = new ConsoleShellView(console, text, new AlwaysShowProjectBannerSchedule());
        shell.Configure(new ConsoleRenderOptions(NoAnimation: true, NoEmoji: noEmoji));
        return (console, output, text, shell);
    }

    /// <summary>Removes ANSI formatting, layout whitespace, and panel borders while preserving wrapped visible text.</summary>
    private static string Compact(string value) =>
        Regex.Replace(value, @"\x1B\[[0-?]*[ -/]*[@-~]|[\s│]", string.Empty, RegexOptions.CultureInvariant);

    #endregion
}
