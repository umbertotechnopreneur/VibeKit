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
using Spectre.Console.Rendering;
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

        ConversationText.Write(console, new Markup(ShortcutMarkup(allowEdit)));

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
                var decision = await WaitForDecisionAsync(cancellationToken, allowEdit, remaining =>
                {
                    task.Value = (Duration - remaining).TotalMilliseconds;
                    task.Description = Description((int)Math.Ceiling(remaining.TotalSeconds));
                    return true;
                }).ConfigureAwait(false);
                if (decision == CommandDecision.Execute)
                {
                    task.Value = task.MaxValue;
                    task.Description = Markup.Escape(text.Text("Command.Running"));
                }
                task.StopTask();
                return decision;
            }).ConfigureAwait(false);
    }

    /// <summary>Runs the same countdown in a caller-owned modal, stopping if the review can no longer be displayed.</summary>
    internal async Task<CommandDecision> WaitForDecisionAsync(CancellationToken cancellationToken, bool allowEdit,
        Func<TimeSpan, bool> paint, Action<ConsoleKey>? navigate = null, Func<bool>? isVisible = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!paint(Duration)) return CommandDecision.Cancel;

        var started = _time.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Poll availability so no pending read can steal input from the next prompt.
            while (console.Input.IsKeyAvailable())
            {
                var key = await console.Input.ReadKeyAsync(true, cancellationToken).ConfigureAwait(false);
                var decision = InterpretKey(key, allowEdit);
                if (decision.HasValue)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (decision.Value == CommandDecision.Execute && isVisible?.Invoke() == false) return CommandDecision.Cancel;
                    return decision.Value;
                }
                if (key.HasValue) navigate?.Invoke(key.Value.Key);
            }

            var remaining = Duration - _time.GetElapsedTime(started);
            if (!paint(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero)) return CommandDecision.Cancel;
            if (remaining <= TimeSpan.Zero)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return CommandDecision.Execute;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Creates the compact countdown status and keeps its execution shortcuts grouped.</summary>
    internal IReadOnlyList<IRenderable> PopupRows(TimeSpan remaining, bool allowEdit)
    {
        return
        [
            new Markup(Description((int)Math.Ceiling(remaining.TotalSeconds)).TrimStart()),
            new Text(text.Text("Direct.Keys"), Style.Parse(TerminalTheme.Warning)),
            new Markup(ShortcutMarkup(allowEdit))
        ];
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

    /// <summary>Shares the same available shortcuts between the modal and inline countdowns.</summary>
    private string ShortcutMarkup(bool allowEdit) => allowEdit
        ? string.Join("   ", Key("C", "Command.CopyAndExit"), Key("E", "Command.Edit"),
            Key("T", "Command.TerminalTitle"), Key("?", "Command.Explain"))
        : string.Join("   ", Key("C", "Command.CopyAndExit"), Key("?", "Command.Explain"));

    /// <summary>Highlights a key separately from its localized action.</summary>
    private string Key(string key, string action) =>
        $"[bold {TerminalTheme.Info}]{key}[/] {Markup.Escape(text.Text(action))}";

    #endregion
}
