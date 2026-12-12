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


using HelpMe.Services;
using HelpMe.Views;
using Spectre.Console;
using CommandDecision = HelpMe.Views.CommandAuthorizationView.CommandDecision;

namespace HelpMe.Tests;

/// <summary>Verifies command countdown view behavior.</summary>
public sealed class CommandCountdownViewTests
{

    #region Methods

    /// <summary>Completes only after all five seconds elapse when no key is pressed.</summary>
    [Fact]
    public async Task Countdown_NoKeys_WaitsForFiveSeconds()
    {
        var clock = new AdvancingTimeProvider();
        var view = CreateView([], clock);
        Assert.Equal(CommandDecision.Execute, await view.WaitAsync(default));
        Assert.True(clock.Timestamp >= 6_000);
    }

    /// <summary>Executes immediately for Enter and refuses both cancellation shortcuts without waiting for the deadline.</summary>
    [Theory]
    [InlineData(ConsoleKey.Enter, false, true)]
    [InlineData(ConsoleKey.Escape, false, false)]
    [InlineData(ConsoleKey.C, true, false)]
    public async Task Countdown_Keyboard_ActsBeforeDeadline(ConsoleKey key, bool control, bool expected)
    {
        var clock = new AdvancingTimeProvider();
        var view = CreateView([new ConsoleKeyInfo('\0', key, false, false, control)], clock);
        Assert.Equal(expected ? CommandDecision.Execute : CommandDecision.Cancel, await view.WaitAsync(default));
        Assert.Equal(1_000, clock.Timestamp);
    }

    /// <summary>Checks buffered Escape even if another unrelated key arrives before it at the deadline.</summary>
    [Fact]
    public async Task Countdown_UnrelatedKeyBeforeEscape_Cancels()
    {
        var view = CreateView([new ConsoleKeyInfo('x', ConsoleKey.X, false, false, false),
            new ConsoleKeyInfo('\0', ConsoleKey.Escape, false, false, false)], new AdvancingTimeProvider());
        Assert.Equal(CommandDecision.Cancel, await view.WaitAsync(default));
    }

    /// <summary>Checks that copying cancels the countdown and Ctrl+C never triggers the copy callback.</summary>
    /// <param name="control">Whether Control is held with the C key.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Countdown_CopyShortcut_NeverApprovesExecution(bool control)
    {
        var clock = new AdvancingTimeProvider();
        var view = CreateView([new ConsoleKeyInfo('c', ConsoleKey.C, false, false, control)], clock);
        var decision = await view.WaitAsync(default);
        Assert.Equal(control ? CommandDecision.Cancel : CommandDecision.CopyAndExit, decision);
        Assert.Equal(1_000, clock.Timestamp);
    }

    /// <summary>Stops the countdown before editing so it cannot approve the original command.</summary>
    [Fact]
    public async Task Countdown_Edit_StopsBeforeDeadline()
    {
        var clock = new AdvancingTimeProvider();
        var view = CreateView([new ConsoleKeyInfo('e', ConsoleKey.E, false, false, false)], clock);

        Assert.Equal(CommandDecision.Edit, await view.WaitAsync(default, allowEdit: true));

        Assert.Equal(1_000, clock.Timestamp);
    }

    /// <summary>Explanation and terminal handoff both stop the timer without approving the command.</summary>
    [Theory]
    [InlineData('?', ConsoleKey.Oem2)]
    [InlineData('t', ConsoleKey.T)]
    public async Task OfflineScenario_ReviewShortcut_StopsCountdown(char character, ConsoleKey key)
    {
        var clock = new AdvancingTimeProvider();
        var view = CreateView([new ConsoleKeyInfo(character, key, false, false, false)], clock);
        Assert.Equal(character == '?' ? CommandDecision.Explain : CommandDecision.Terminal, await view.WaitAsync(default, allowEdit: true));
        Assert.Equal(1_000, clock.Timestamp);
    }

    /// <summary>Hiding the command during resize suspends automatic approval until a visible five-second interval elapses.</summary>
    [Fact]
    public async Task Countdown_HiddenPreviewPausesUntilRestored()
    {
        var clock = new AdvancingTimeProvider();
        var view = CreateView([], clock);
        var paints = 0;
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var choice = await view.WaitForDecisionAsync(guard.Token, false, _ => ++paints >= 4);
        Assert.Equal(CommandDecision.Execute, choice);
        Assert.True(clock.Timestamp >= 9_000);
    }

    /// <summary>A hidden command cannot be executed with Enter but remains cancellable.</summary>
    [Fact]
    public async Task Countdown_HiddenEnterDoesNotExecute()
    {
        var view = CreateView([new('\r', ConsoleKey.Enter, false, false, false),
            new('\u001b', ConsoleKey.Escape, false, false, false)], new AdvancingTimeProvider());
        Assert.Equal(CommandDecision.Cancel, await view.WaitForDecisionAsync(default, false, _ => false));
    }

    /// <summary>Honors application shutdown before producing an execution decision.</summary>
    [Fact]
    public async Task Countdown_Shutdown_NeverApproves()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var view = CreateView([], new AdvancingTimeProvider());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => view.WaitAsync(cancellation.Token));
    }

    #endregion

    #region Implementation

    /// <summary>Creates an isolated terminal renderer with scripted keys and a deterministic monotonic clock.</summary>
    private static CommandCountdownView CreateView(IEnumerable<ConsoleKeyInfo> keys, TimeProvider clock)
    {
        var queued = new Queue<ConsoleKeyInfo>(keys);
        var input = TestProxy.Create<IAnsiConsoleInput>((method, _) => method.Name switch
        {
            "IsKeyAvailable" => queued.Count > 0,
            "ReadKeyAsync" => Task.FromResult<ConsoleKeyInfo?>(queued.Dequeue()),
            _ => throw new NotSupportedException(method.Name)
        });
        var rendering = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            Interactive = InteractionSupport.Yes,
            Out = new AnsiConsoleOutput(new StringWriter())
        });
        var console = TestProxy.Create<IAnsiConsole>((method, args) =>
            method.Name == "get_Input" ? input : method.Invoke(rendering, args));
        return new CommandCountdownView(console, new LocalizationService(), clock, isInteractive: true);
    }

    #endregion

    #region Types

    /// <summary>Advances simulated time so countdown assertions do not wait on a real clock.</summary>
    private sealed class AdvancingTimeProvider : TimeProvider
    {

        #region Properties

        public long Timestamp { get; private set; }

        public override long TimestampFrequency => 1_000;

        #endregion

        #region Methods

        /// <summary>Advances one synthetic second per observation without delaying the test for real seconds.</summary>
        public override long GetTimestamp() => Timestamp += 1_000;

        #endregion
    }

    #endregion
}
