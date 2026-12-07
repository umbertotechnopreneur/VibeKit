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
using Spectre.Console;
using CommandDecision = HelpMe.Views.CommandAuthorizationView.CommandDecision;

namespace HelpMe.Views;

/// <summary>Renders the cancellable countdown used before an eligible direct command executes.</summary>
internal sealed class CommandCountdownView(
    IAnsiConsole console,
    ILocalizationService text,
    TimeProvider? timeProvider = null,
    bool? isInteractive = null)
{

    #region Fields

    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(5);
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    #endregion

    #region Methods

    /// <summary>Shows a five-second progress bar and returns early for Enter or cancellation without clearing scrollback.</summary>
    /// <param name="cancellationToken">The token used to cancel the countdown.</param>
    /// <param name="allowEdit">Whether E stops the countdown and opens the command editor.</param>
    /// <exception cref="InvalidOperationException">The terminal is not interactive.</exception>
    /// <exception cref="OperationCanceledException">The countdown was cancelled.</exception>
    internal async Task<CommandDecision> WaitAsync(CancellationToken cancellationToken, bool allowEdit = false)
    {
        if (!(isInteractive ?? console.Profile.Capabilities.Interactive))
        {
            throw new InvalidOperationException(text.Text("Error.InteractiveRequired"));
        }

        ConversationText.Write(console, new Markup($"[{TerminalTheme.Warning}]{Markup.Escape(text.Text("Direct.Keys"))}[/]"));

        var keys = $"[bold {TerminalTheme.Info}]C[/] [{TerminalTheme.Primary}]{Markup.Escape(text.Text("Command.CopyAndExit"))}[/]";
        if (allowEdit) keys += $"   [bold {TerminalTheme.Info}]E[/] [{TerminalTheme.Primary}]{Markup.Escape(text.Text("Command.Edit"))}[/]";
        if (allowEdit) keys += $"   [bold {TerminalTheme.Info}]T[/] [{TerminalTheme.Primary}]{Markup.Escape(text.Text("Command.TerminalTitle"))}[/]";
        keys += $"   [bold {TerminalTheme.Info}]?[/] [{TerminalTheme.Primary}]{Markup.Escape(text.Text("Command.Explain"))}[/]";
        ConversationText.Write(console, new Markup(keys));

        console.WriteLine();
        return await console.Progress().AutoClear(true).HideCompleted(false)
            .Columns(new TaskDescriptionColumn(), new ProgressBarColumn
            {
                Width = Math.Clamp(console.Profile.Width / 3, 4, 40),
                CompletedStyle = Style.Parse(TerminalTheme.Accent),
                RemainingStyle = Style.Parse(TerminalTheme.Divider)
            })
            .StartAsync(async context =>
            {
                var task = context.AddTask(Description(5), maxValue: Duration.TotalMilliseconds);
                var started = _time.GetTimestamp();

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // Poll availability so no pending read can steal input from the following chat turn.
                    while (console.Input.IsKeyAvailable())
                    {
                        var key = await console.Input.ReadKeyAsync(true, cancellationToken).ConfigureAwait(false);

                        var decision = InterpretKey(key, allowEdit);

                        if (decision.HasValue)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (decision.Value == CommandDecision.Execute) task.Value = task.MaxValue;
                            task.StopTask();

                            return decision.Value;
                        }
                    }

                    var elapsed = _time.GetElapsedTime(started);
                    var remaining = Duration - elapsed;

                    if (remaining <= TimeSpan.Zero)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        task.Value = task.MaxValue;
                        task.Description = Markup.Escape(text.Text("Command.Running"));

                        return CommandDecision.Execute;
                    }

                    task.Value = elapsed.TotalMilliseconds;
                    task.Description = Description((int)Math.Ceiling(remaining.TotalSeconds));
                    await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken).ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
    }

    /// <summary>Recognizes immediate execution and both cancellation shortcuts, treating end of input as cancellation.</summary>
    internal static CommandDecision? InterpretKey(ConsoleKeyInfo? key, bool allowEdit) => key switch
    {
        null => CommandDecision.Cancel,
        { Key: ConsoleKey.Escape } => CommandDecision.Cancel,
        { Key: ConsoleKey.C, Modifiers: var modifiers } when modifiers.HasFlag(ConsoleModifiers.Control) => CommandDecision.Cancel,
        { Key: ConsoleKey.T, Modifiers: 0 } when allowEdit => CommandDecision.Terminal,
        { KeyChar: '?' } => CommandDecision.Explain,
        { Key: ConsoleKey.Enter, Modifiers: 0 } => CommandDecision.Execute,
        { Key: ConsoleKey.E, Modifiers: 0 } when allowEdit => CommandDecision.Edit,
        { Key: ConsoleKey.C, Modifiers: 0 } => CommandDecision.CopyAndExit,
        _ => null
    };

    #endregion

    #region Implementation

    /// <summary>Formats a high-contrast localized countdown label.</summary>
    private string Description(int seconds) =>
        $"  [bold {TerminalTheme.Accent}]{Markup.Escape(text.Text("Direct.Countdown", seconds))}[/]";

    #endregion
}
