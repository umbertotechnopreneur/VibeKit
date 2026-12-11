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


using System.Threading.Channels;
using HelpMe.Models;
using HelpMe.Services;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Returns either approval of the current preview, cancellation, or replacement text requiring a new review.</summary>
public readonly record struct CommandReviewDecision(CommandReviewAction Action, string? EditedCommand = null)
{
    internal bool LiveInput { get; init; }
    internal bool ConfirmRevision { get; init; }
}

/// <summary>Represents mutually exclusive choices at the command authorization boundary.</summary>
public enum CommandReviewAction { Cancel, Execute, Edit, Explain, Terminal }

/// <summary>Presents command previews, authorization choices, and execution results.</summary>
public interface ICommandAuthorizationView
{

    #region Methods

    /// <summary>Renders the same exact command, risk assessment and output notice for both interaction views.</summary>
    void RenderPreview(string command, CommandRiskAssessment assessment);

    /// <summary>Chooses the normal confirmation or direct countdown without performing execution or risk review.</summary>
    Task<CommandReviewDecision> AuthorizeAsync(CommandExecutionMode executionMode, CancellationToken cancellationToken, int? editLimit = null);

    /// <summary>Shows the effect and options and waits until the user chooses whether to return to review.</summary>
    bool ShowExplanation(CommandRiskAssessment assessment);

    /// <summary>Shows how to use a separate terminal and offers an explicit copy of the approved command.</summary>
    void OfferTerminal(string command, CommandShell shell, string directory);

    /// <summary>Creates a passive live-output view that can request local command interruption.</summary>
    ICommandOutputSession BeginExecution(TimeSpan silenceNoticeInterval, ChannelWriter<string>? input = null);

    /// <summary>Shows bounded stdout, stderr, timeout, and exit metadata after an authorized command finishes.</summary>
    void RenderExecutionResult(CommandExecutionResult result);

    #endregion
}

/// <summary>Lets the terminal keep command review and execution above the originating chat.</summary>
internal interface ICommandPopupReview
{
    /// <summary>Indicates that live output will appear in the current dialog.</summary>
    bool IsPopupOpen { get; }

    /// <summary>Restores the chat before a command exits, fails or needs its own terminal.</summary>
    void ClosePopup();

    /// <summary>Shows pending review before starting the assessment and keeps the popup open for its result.</summary>
    Task<CommandRiskAssessment> WaitForReviewAsync(string command,
        Func<CancellationToken, Task<CommandRiskAssessment>> assess, CancellationToken cancellationToken);

    /// <summary>Shows a read-only review when a popup can be displayed.</summary>
    bool ShowBlockedPreview(string reason, CancellationToken cancellationToken);
}

/// <summary>Presents command risk, authorization choices, and execution results in the terminal.</summary>
public sealed class CommandAuthorizationView : ICommandAuthorizationView, ICommandPopupReview
{

    #region Fields

    private readonly IAnsiConsole _console;
    private readonly ILocalizationService _text;
    private readonly IPoorMarkdownRenderer _markdown;
    private readonly IConsoleShellView _shell;
    private readonly ICommandClipboard _clipboard;
    private readonly Func<CommandDecision>? _decisionOverride;
    private string? _previewedCommand;
    private CommandRiskAssessment? _pendingPopup;
    private CommandReviewPopup? _reviewPopup;

    #endregion

    #region Initialization

    /// <summary>Creates the mandatory preview and authorization gate for shell commands.</summary>
    public CommandAuthorizationView(
        IAnsiConsole console,
        ILocalizationService text,
        IPoorMarkdownRenderer markdown,
        IConsoleShellView shell,
        ICommandClipboard clipboard)
    {
        _console = console ?? throw new ArgumentNullException(nameof(console));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _markdown = markdown ?? throw new ArgumentNullException(nameof(markdown));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
    }

    /// <summary>Allows command-decision tests to exercise the authorization gate without a physical terminal.</summary>
    internal CommandAuthorizationView(IAnsiConsole console, ILocalizationService text,
        IPoorMarkdownRenderer markdown, IConsoleShellView shell, ICommandClipboard clipboard,
        Func<CommandDecision> decisionOverride) : this(console, text, markdown, shell, clipboard)
    {
        _decisionOverride = decisionOverride ?? throw new ArgumentNullException(nameof(decisionOverride));
    }

    #endregion

    #region Methods

    /// <summary>Renders the same exact command, risk assessment and output notice for both interaction views.</summary>
    /// <param name="command">The exact command requiring authorization.</param>
    /// <param name="assessment">The risk assessment and review description to display.</param>
    /// <exception cref="ArgumentException">Thrown when command is empty or whitespace.</exception>
    /// <exception cref="ArgumentNullException">Thrown when command or assessment is null.</exception>
    public void RenderPreview(string command, CommandRiskAssessment assessment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(assessment);
        _previewedCommand = command;
        _pendingPopup = CanShowPopup ? assessment : null;
        if (_pendingPopup is null) WritePreview(command, assessment);
    }

    /// <summary>Writes the preview directly into scrollback for command-line and reduced terminal sessions.</summary>
    private void WritePreview(string command, CommandRiskAssessment assessment)
    {
        var color = RiskColor(assessment.Level);

        TerminalTheme.WriteRule(
            _console,
            $"{TerminalTheme.IconPrefix(_shell.Options, "🚦", ">")}{_text.Text("Command.Preview")}",
            TerminalTheme.Info);
        _console.WriteLine();

        var context = TerminalTheme.PairGrid(
        [
            TerminalTheme.CompactMetric(_text.Text("Shell.PreviewLabel"), CommandShellResolver.Describe(assessment.Shell), TerminalTheme.Info),
            TerminalTheme.CompactMetric(_text.Text("Chat.DirectoryLabel"), TerminalText.Safe(assessment.WorkingDirectory))
        ], preferredPairs: 1, width: Math.Max(1, _console.Profile.Width - 2));
        _console.Write(new Padder(context, new Padding(2, 0, 0, 0)));
        _console.WriteLine();

        foreach (var line in command.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            _console.MarkupLine($"  [bold {TerminalTheme.Primary}]{Markup.Escape(TerminalText.VisibleControls(line))}[/]");
        }

        _console.WriteLine();
        _console.MarkupLine(
            $"  [{color}]{Markup.Escape(RiskIcon(assessment.Level))}{Markup.Escape(_text.Text("Command.Risk"))}: [bold]{assessment.Score}/100[/] · [bold]{Markup.Escape(_text.Text($"Command.Risk.{assessment.Level}"))}[/][/]");
        _console.WriteLine();
        var reviewIcon = TerminalTheme.IconPrefix(_shell.Options, assessment.UsedAi ? "🤖" : "🔎", assessment.UsedAi ? "AI" : "!");

        _console.MarkupLine($"  [bold {TerminalTheme.Info}]{Markup.Escape(reviewIcon)}{Markup.Escape(assessment.UsedAi ? _text.Text("Command.AiReview") : _text.Text("Command.LocalReview"))}[/]");
        _console.WriteLine();
        _markdown.RenderCommandReview(assessment.DescriptionMarkdown);
        _console.WriteLine();

        if (!string.IsNullOrWhiteSpace(assessment.Advisory))
        {
            ConversationText.Write(_console, new Markup($"[{TerminalTheme.Muted}]{Markup.Escape(assessment.Advisory)}[/]"));
        }

        ConversationText.Write(_console, new Markup($"[{TerminalTheme.Muted}]{Markup.Escape(_text.Text("Command.SendOutput"))}[/]"));
        _console.WriteLine();
    }

    /// <summary>Chooses the normal confirmation or direct countdown without performing execution or risk review.</summary>
    /// <param name="executionMode">The command confirmation or direct countdown mode.</param>
    /// <param name="cancellationToken">The token used to cancel the interaction.</param>
    /// <param name="editLimit">Maximum editable length, or null when the caller relies on this exact command.</param>
    /// <exception cref="ArgumentOutOfRangeException">The execution mode is unsupported.</exception>
    /// <exception cref="ApplicationExitRequestedException">The user successfully copied the command and requested exit.</exception>
    public async Task<CommandReviewDecision> AuthorizeAsync(CommandExecutionMode executionMode, CancellationToken cancellationToken, int? editLimit = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var state = new TerminalStateScope(_console, _text, TerminalActivityState.NeedsInput);

        var allowInput = editLimit.HasValue && _console.Profile.Capabilities.Interactive && _console.Profile.Capabilities.Ansi
            && _console.Profile.Out.IsTerminal && !Console.IsInputRedirected && !Console.IsOutputRedirected && _previewedCommand is { } preview
            && CommandExecutionService.CanUseSeparateInput(preview) && !InteractiveCommand.NeedsTerminal(preview);
        var pendingPopup = _pendingPopup;
        _pendingPopup = null;
        var usePopup = pendingPopup is not null && CanShowPopup;
        if (pendingPopup is not null && !usePopup) WritePreview(_previewedCommand!, pendingPopup);
        CommandDecision choice;
        if (usePopup)
        {
            var review = ShowPopup(pendingPopup!, executionMode, editLimit, cancellationToken);
            if (review.Revision is not null)
            {
                return new(CommandReviewAction.Edit, review.Revision) { ConfirmRevision = true };
            }
            choice = review.Choice;
            executionMode = review.Mode;
            if (choice is not (CommandDecision.Explain or CommandDecision.Execute)) ClosePopup();
        }
        else
        {
            choice = executionMode switch
            {
                CommandExecutionMode.Confirm => _decisionOverride?.Invoke() ??
                    TerminalConversationPrompt.Select(_console, _text, ReviewChoices(editLimit.HasValue),
                        _text.Text("Command.Authorize"), echoSelection: false),
                CommandExecutionMode.Direct => await new CommandCountdownView(_console, _text)
                    .WaitAsync(cancellationToken, editLimit.HasValue).ConfigureAwait(false),
                _ => throw new ArgumentOutOfRangeException(nameof(executionMode))
            };
        }

        if (choice == CommandDecision.Terminal && editLimit.HasValue) return new(CommandReviewAction.Terminal);
        if (choice == CommandDecision.Explain) return new(CommandReviewAction.Explain);

        if (choice == CommandDecision.Edit && editLimit is { } limit && _previewedCommand is not null)
        {
            var edited = new MultilineChatPrompt(_console, _text).ReadCommand(_previewedCommand, limit);
            return string.IsNullOrWhiteSpace(edited) ? new(CommandReviewAction.Cancel) : new(CommandReviewAction.Edit, edited);
        }

        if (choice is CommandDecision.Copy or CommandDecision.CopyAndExit)
        {
            CommandCopyView.Copy(_console, _text, _clipboard, _previewedCommand, exitAfterCopy: choice == CommandDecision.CopyAndExit);

            return new(CommandReviewAction.Cancel);
        }

        var authorized = choice == CommandDecision.Execute;

        if (authorized && !usePopup && executionMode == CommandExecutionMode.Confirm)
        {
            var command = TerminalText.ClipMiddle(_previewedCommand ?? string.Empty, 50);

            _console.Write(new Text(_text.Text("Command.Accepted", command), Style.Parse(TerminalTheme.Info)));
            _console.WriteLine();
            _console.WriteLine();
        }
        else if (!authorized)
        {
            _console.Write(new TerminalActivityRow(_text.Text("Command.Cancelled"),
                TerminalActivityState.Cancelled, useSymbols: !_shell.Options.NoEmoji));
            _console.WriteLine();
        }

        return new(authorized ? CommandReviewAction.Execute : CommandReviewAction.Cancel) { LiveInput = authorized && allowInput };
    }

    /// <summary>Tracks whether review has opened a dialog for this command.</summary>
    bool ICommandPopupReview.IsPopupOpen => _reviewPopup is not null;

    /// <summary>Restores the terminal buffer originally occupied by the active chat.</summary>
    void ICommandPopupReview.ClosePopup() => ClosePopup();

    /// <summary>Shows progress over chat or calls the assessment directly in a flowing terminal.</summary>
    Task<CommandRiskAssessment> ICommandPopupReview.WaitForReviewAsync(string command,
        Func<CancellationToken, Task<CommandRiskAssessment>> assess, CancellationToken cancellationToken) =>
        CanShowPopup ? ReviewPopup.WaitForReviewAsync(command, assess, cancellationToken) : assess(cancellationToken);

    /// <summary>Lets the chat user read the reasons a direct command was refused without offering execution.</summary>
    bool ICommandPopupReview.ShowBlockedPreview(string reason, CancellationToken cancellationToken)
    {
        var assessment = _pendingPopup;
        _pendingPopup = null;
        if (assessment is null) return false;
        if (!CanShowPopup)
        {
            WritePreview(_previewedCommand!, assessment);
            return false;
        }

        var warning = new Text(reason, Style.Parse($"bold {TerminalTheme.Warning}"));
        try
        {
            ReviewPopup.Choose(_text.Text("Command.Preview"),
                new Rows(warning, new Text(" "), PopupDetails(_previewedCommand!, assessment)),
                new[] { new TerminalMenuChoice<bool>(false, _text.Text("Common.Back")) }, false, cancellationToken);
            return true;
        }
        finally
        {
            ClosePopup();
        }
    }

    #endregion

    #region Implementation

    private bool CanShowPopup => _reviewPopup is not null || _decisionOverride is null && TerminalSession.For(_console) is
    { ModeKey: "Terminal.Mode.Chat", HasPromptDock: true } && FullscreenViewport.CanUse(_console);

    private CommandReviewPopup ReviewPopup => _reviewPopup ??= new CommandReviewPopup(_console, _text);

    /// <summary>Restores the chat scrollback before displaying the final result or handing off to another terminal.</summary>
    private void ClosePopup()
    {
        var popup = _reviewPopup;
        _reviewPopup = null;
        popup?.Dispose();
    }

    /// <summary>Switches between preview and editor while keeping one dialog open.</summary>
    private (CommandDecision Choice, string? Revision, CommandExecutionMode Mode) ShowPopup(
        CommandRiskAssessment assessment, CommandExecutionMode mode, int? editLimit,
        CancellationToken cancellationToken)
    {
        var popup = ReviewPopup;
        var command = _previewedCommand!;
        var details = PopupDetails(command, assessment);
        var title = _text.Text("Command.Preview");
        while (true)
        {
            var choice = mode switch
            {
                CommandExecutionMode.Confirm => popup.Choose(title, details, ReviewChoices(editLimit.HasValue, compact: true),
                    CommandDecision.Cancel, cancellationToken),
                CommandExecutionMode.Direct => popup.CountDown(title, details, editLimit.HasValue, cancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            };
            if (choice != CommandDecision.Edit || editLimit is not { } limit) return (choice, null, mode);

            var revision = popup.Edit(command, limit, cancellationToken);
            mode = CommandExecutionMode.Confirm;
            if (string.IsNullOrWhiteSpace(revision) || string.Equals(revision, command, StringComparison.Ordinal)) continue;

            return (choice, revision, mode);
        }
    }

    /// <summary>Builds the scrollable command, context, risk score, and review disclosure for the modal.</summary>
    private IRenderable PopupDetails(string command, CommandRiskAssessment assessment)
    {
        var rows = new List<IRenderable>
        {
            new Text(TerminalText.VisibleControls(command.ReplaceLineEndings("\n")), Style.Parse($"bold {TerminalTheme.Info}")),
            new Text($"{RiskIcon(assessment.Level)}{_text.Text("Command.Risk")}  {assessment.Score}/100 · {_text.Text($"Command.Risk.{assessment.Level}")}",
                Style.Parse($"bold {RiskColor(assessment.Level)}")),
            new Text(" "),
            TerminalTheme.PairGrid(
            [
                TerminalTheme.CompactMetric(_text.Text("Shell.PreviewLabel"), CommandShellResolver.Describe(assessment.Shell),
                    TerminalTheme.AccentSecondary),
                TerminalTheme.CompactMetric(_text.Text("Chat.DirectoryLabel"), TerminalText.Safe(assessment.WorkingDirectory))
            ], preferredPairs: 1, width: Math.Max(1, _console.Profile.Width - 6)),
            new Text(" "),
            new Text(_text.Text(assessment.UsedAi ? "Command.AiReview" : "Command.LocalReview"), Style.Parse($"bold {TerminalTheme.Accent}")),
            PoorMarkdownRenderer.CommandReviewContent(assessment.DescriptionMarkdown)
        };
        if (!string.IsNullOrWhiteSpace(assessment.Advisory))
            rows.Add(new Text(TerminalText.Safe(assessment.Advisory), Style.Parse(TerminalTheme.Warning)));
        rows.Add(new Text(" "));
        rows.Add(new Text(_text.Text("Command.SendOutput"), Style.Parse(TerminalTheme.Muted)));
        return new Rows(rows);
    }

    /// <summary>Offers approval, optional editing, and copying with cancellation selected by default.</summary>
    private IReadOnlyList<TerminalMenuChoice<CommandDecision>> ReviewChoices(bool allowEdit, bool compact = false)
    {
        var choices = new List<TerminalMenuChoice<CommandDecision>>
        {
            ReviewChoice(CommandDecision.Cancel, "Common.Cancel", "X", "X", TerminalMenuTone.Caution),
            ReviewChoice(CommandDecision.Execute, "Command.Execute", "▶", ">", TerminalMenuTone.Positive)
        };
        if (allowEdit)
        {
            choices.Add(ReviewChoice(CommandDecision.Edit, "Command.Edit", "✎", "~"));
            choices.Add(ReviewChoice(CommandDecision.Terminal, "Command.TerminalTitle", "⌘", "#"));
        }
        choices.Add(ReviewChoice(CommandDecision.Explain, "Command.Explain", "?", "?"));
        choices.Add(ReviewChoice(CommandDecision.Copy, compact ? "Command.PopupCopy" : "Command.Copy", "▤", "+"));
        choices.Add(ReviewChoice(CommandDecision.CopyAndExit, compact ? "Command.PopupCopyAndExit" : "Command.CopyAndExit", "↗", "^"));
        return choices;
    }

    /// <summary>Pairs an action label with its symbol and an accessible monochrome fallback.</summary>
    private TerminalMenuChoice<CommandDecision> ReviewChoice(
        CommandDecision decision, string labelKey, string icon, string fallback, TerminalMenuTone tone = TerminalMenuTone.Primary) =>
        new(decision, TerminalTheme.IconPrefix(_shell.Options, icon, fallback) + _text.Text(labelKey), Tone: tone);

    #endregion

    #region Types

    /// <summary>Identifies the user's decision after reviewing a proposed command.</summary>
    internal enum CommandDecision { Cancel, Execute, Edit, Explain, Terminal, Copy, CopyAndExit }


    #endregion

    #region Methods

    /// <summary>Pauses the direct timer while the user reads the review and chooses the next action.</summary>
    public bool ShowExplanation(CommandRiskAssessment assessment)
    {
        var choices = new TerminalMenuChoice<bool>[]
        {
            new(false, _text.Text("Common.Cancel")),
            new(true, _text.Text("Command.BackToReview"))
        };
        if (CanShowPopup)
        {
            var review = PoorMarkdownRenderer.CommandReviewContent(assessment.ExplanationMarkdown ?? assessment.DescriptionMarkdown);
            IRenderable body = assessment.ExplanationMarkdown is null
                ? new Rows(new Text(_text.Text("Command.ExplanationLocal"), Style.Parse(TerminalTheme.Muted)), new Text(" "), review)
                : review;
            var back = ReviewPopup.Choose(_text.Text("Command.Explain"), body, choices,
                cancelled: false, CancellationToken.None);
            if (!back) ClosePopup();
            return back;
        }

        TerminalTheme.WriteRule(_console, _text.Text("Command.Explain"), TerminalTheme.Info);
        if (assessment.ExplanationMarkdown is null) _shell.RenderNotice(_text.Text("Command.ExplanationLocal"));
        _markdown.RenderCommandReview(assessment.ExplanationMarkdown ?? assessment.DescriptionMarkdown);
        return TerminalConversationPrompt.Select(_console, _text, choices, _text.Text("Command.Authorize"), echoSelection: false);
    }

    /// <summary>Leaves interactive input with the user's terminal and copies only when explicitly selected.</summary>
    public void OfferTerminal(string command, CommandShell shell, string directory)
    {
        _shell.RenderNotice(_text.Text("Command.TerminalHandoff", CommandShellResolver.Describe(shell), TerminalText.Safe(directory)));
        try
        {
            if (TerminalConversationPrompt.Select(_console, _text, new List<TerminalMenuChoice<bool>>
            {
                new(false, _text.Text("Common.Back")),
                new(true, _text.Text("Command.Copy"))
            }, _text.Text("Command.TerminalTitle"), echoSelection: false))
                CommandCopyView.Copy(_console, _text, _clipboard, command, exitAfterCopy: false);
        }
        catch (InteractiveFlowCanceledException) { }
    }

    /// <summary>Creates a passive live-output view that can request local command interruption.</summary>
    /// <param name="silenceNoticeInterval">How long silence lasts before displaying an elapsed-time notice.</param>
    public ICommandOutputSession BeginExecution(TimeSpan silenceNoticeInterval, ChannelWriter<string>? input = null) =>
        new TerminalCommandOutput(_console, _text, silenceNoticeInterval, input: input,
            popup: _reviewPopup?.CreateExecutionView(_previewedCommand!));

    /// <summary>Shows bounded stdout, stderr, timeout, and exit metadata after an authorized command finishes.</summary>
    /// <param name="result">The captured output and execution status of the authorized command.</param>
    /// <exception cref="ArgumentNullException">Thrown when result is null.</exception>
    public void RenderExecutionResult(CommandExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var succeeded = result.State == CommandRunState.Completed;
        var exitLabel = result.Cancelled ? _text.Text("Command.Interrupted")
            : result.TimedOut ? _text.Text("Command.Timeout") : result.ExitCode?.ToString() ?? _text.Text("Command.Timeout");
        TerminalTurnHeader.Write(_console, _text, TerminalTurnKind.Tool, speaker: _text.Text("Command.Output"));
        var summary = _text.Text("Command.ExitCode") + ": " + exitLabel;
        var details = new List<IRenderable>
        {
            new TerminalActivityRow(summary,
                result.Cancelled ? TerminalActivityState.Cancelled : succeeded ? TerminalActivityState.Completed : TerminalActivityState.Failed,
                TimeSpan.FromMilliseconds(result.ElapsedMilliseconds), !_shell.Options.NoEmoji)
        };

        if (!result.OutputWasStreamed && !string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            details.Add(new Text(" "));
            details.Add(new Text("STDOUT", Style.Parse($"bold {TerminalTheme.Info}")));
            details.Add(new Text(TerminalText.Safe(result.StandardOutput).TrimEnd('\r', '\n'), Style.Parse(TerminalTheme.Primary)));
        }

        if (!result.OutputWasStreamed && !string.IsNullOrWhiteSpace(result.StandardError))
        {
            // Successful commands can also write progress and informational messages to stderr.
            var errorColor = succeeded ? TerminalTheme.Warning : TerminalTheme.Error;

            details.Add(new Text(" "));
            details.Add(new Text("STDERR", Style.Parse($"bold {errorColor}")));
            details.Add(new Text(TerminalText.Safe(result.StandardError).TrimEnd('\r', '\n'), Style.Parse(TerminalTheme.Primary)));
        }

        if (string.IsNullOrWhiteSpace(result.StandardOutput) && string.IsNullOrWhiteSpace(result.StandardError))
        {
            details.Add(new Text(_text.Text("Command.NoOutput"), Style.Parse(TerminalTheme.Muted)));
        }

        if (result.OutputTruncated)
        {
            details.Add(new Text(_text.Text("Command.OutputTruncated"), Style.Parse(TerminalTheme.Warning)));
        }

        ConversationText.Write(_console, new Rows(details));
        if (!succeeded && !result.Cancelled) WriteOutputIssueLink();
        _console.WriteLine();
    }

    #endregion

    #region Implementation

    /// <summary>Offers the public issue tracker without attaching command text or output.</summary>
    private void WriteOutputIssueLink()
    {
        const string issuesUrl = "https://github.com/umbertotechnopreneur/PromptMeUp/issues";
        var indent = new string(' ', ConversationText.Column(_console).Indent);

        _console.WriteLine();
        _console.MarkupLine($"{indent}[{TerminalTheme.Warning}]{TerminalTheme.IconPrefix(_shell.Options, "⚠️", "!")}{Markup.Escape(_text.Text("Command.ReportOutputProblem"))}[/]");
        _console.MarkupLine($"{indent}[{TerminalTheme.Info} link={issuesUrl}]{issuesUrl}[/]");
    }

    /// <summary>Maps risk severity to the active theme while retaining separate labels and indicators.</summary>
    private static string RiskColor(CommandRiskLevel level) => level switch
    {
        CommandRiskLevel.Low => TerminalTheme.Success,
        CommandRiskLevel.Medium => TerminalTheme.Warning,
        CommandRiskLevel.High => TerminalTheme.Warning,
        CommandRiskLevel.Critical => TerminalTheme.Error,
        _ => TerminalTheme.Muted
    };

    /// <summary>Maps each risk level to a recognisable, accessible command-review indicator.</summary>
    private string RiskIcon(CommandRiskLevel level) => level switch
    {
        CommandRiskLevel.Low => TerminalTheme.IconPrefix(_shell.Options, "🟢", "+"),
        CommandRiskLevel.Medium => TerminalTheme.IconPrefix(_shell.Options, "🟡", "!"),
        CommandRiskLevel.High => TerminalTheme.IconPrefix(_shell.Options, "🟠", "!!"),
        CommandRiskLevel.Critical => TerminalTheme.IconPrefix(_shell.Options, "🔴", "x"),
        _ => TerminalTheme.IconPrefix(_shell.Options, "⚪", "?")
    };

    #endregion
}
