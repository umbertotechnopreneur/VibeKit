// SPDX-License-Identifier: MIT
using HelpMe.Services;
using HelpMe.Views;
using Spectre.Console;

namespace HelpMe.Tests;

/// <summary>Verifies that the configured name identifies an assistant reply and its retained view.</summary>
public sealed class AssistantNameViewTests
{
    /// <summary>Uses the configured name before the response and keeps it in the scrollback navigator.</summary>
    [Fact]
    public void RenderAssistant_UsesConfiguredSpeakerInsteadOfProductName()
    {
        var output = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Out = new AnsiConsoleOutput(output)
        });
        console.Profile.Width = 80;
        var text = new LocalizationService();
        var shell = new ConsoleShellView(console, text, new AlwaysShowProjectBannerSchedule());
        var view = new ChatView(console, text, new PoorMarkdownRenderer(console), shell);

        view.RenderAssistant("## Result\nThis is your reply.", animate: false, default, "Ada Lovelace");

        var rendered = output.ToString();
        Assert.Contains("Ada Lovelace", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("HelpMe", rendered, StringComparison.Ordinal);
        Assert.True(rendered.IndexOf("Ada Lovelace", StringComparison.Ordinal) < rendered.IndexOf("Result", StringComparison.Ordinal));
        var turn = Assert.Single(TerminalSession.For(console).History.Turns);
        Assert.Equal("Ada Lovelace", turn.Speaker);
        Assert.Equal("Result", turn.Title);
    }
}
