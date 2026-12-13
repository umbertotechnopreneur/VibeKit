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
using HelpMe.Application;
using HelpMe.Models;
using HelpMe.Services;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Presents command risk, authorization choices, and execution results in the terminal.</summary>
public sealed class CommandAuthorizationView : ICommandInteraction
{

    #region Fields

    private readonly IAnsiConsole _console;
    private readonly ILocalizationService _text;
    private readonly IPoorMarkdownRenderer _markdown;
    private readonly IConsoleShellView _shell;
    private readonly ICommandClipboard _clipboard;
    private readonly Func<CommandDecision>? _decisionOverride;
    private string? _previewedCommand;
    private CommandPresentation? _presentation;
    private InlineCommandView? _inline;
    private InlineCommandOutput? _output;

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
        if (UseInlineChat)
        {
            _presentation = CommandPresentation.Create(_text, command, assessment, _shell.Options);
            Inline.Reset();
        }
        else WritePreview(command, assessment);
    }

    /// <summary>Writes the preview directly into scrollback for command-line and reduced terminal sessions.</summary>
    private void WritePreview(string command, CommandRiskAssessment assessment)
    {
        var color = CommandPresentation.RiskColor(assessment.Level);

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
            $"  [{color}]{Markup.Escape(CommandPresentation.RiskIcon(_shell.Options, assessment.Level))}{Markup.Escape(_text.Text("Command.Risk"))}: [bold]{assessment.Score}/100[/] · [bold]{Markup.Escape(_text.Text($"Command.Risk.{assessment.Level}"))}[/][/]");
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
    /// <param name="chat">One-shot actions offered only for commands attached to an interactive conversation.</param>
    public async Task<CommandReviewDecision> AuthorizeAsync(CommandExecutionMode executionMode, CancellationToken cancellationToken,
        int? editLimit = null, ChatCommandReview? chat = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var state = new TerminalStateScope(_console, _text, TerminalActivityState.NeedsInput);

        var allowInput = editLimit.HasValue && _console.Profile.Capabilities.Interactive && _console.Profile.Capabilities.Ansi
            && _console.Profile.Out.IsTerminal && !Console.IsInputRedirected && !Console.IsOutputRedirected && _previewedCommand is { } preview
            && CommandExecutionService.CanUseSeparateInput(preview) && !InteractiveCommand.NeedsTerminal(preview);
        CommandDecision choice;
        if (_presentation is { } presentation)
        {
            var view = Inline;
            var menu = new InlineCommandMenu(_console, _text, view);
            /// <summary>Reflows the selected command at the current terminal width.</summary>
            IRenderable Preview(bool expanded) => presentation.Preview(view.Width, expanded);
            var confirm = chat?.ConfirmOnce == true;
            var browse = chat is not null && (chat.AutomaticBlocked || executionMode == CommandExecutionMode.Confirm);
            while (true)
            {
                if (confirm)
                {
                    choice = menu.Confirm(presentation, chat?.Page, cancellationToken, chat?.AutomaticBlocked == true);
                    if (choice == CommandDecision.Back)
                    {
                        if (chat?.Page is not null) return new(CommandReviewAction.Back);
                        confirm = false;
                        browse = true;
                        continue;
                    }
                }
                else if (browse)
                {
                    var reason = chat?.AutomaticBlocked == true
                        ? _text.Text(presentation.HasAiReview ? "Command.AutoStopped" : "Command.NoReview") : null;
                    choice = menu.Browse(1, _ => presentation, _ => chat?.Page, false, chat?.CanInsertDraft == true, reason, cancellationToken).Action;
                    if (choice == CommandDecision.Manual)
                    {
                        if (chat is { AutomaticBlocked: true, ConfirmOnce: false }) return new(CommandReviewAction.RequestManual);
                        confirm = true;
                        continue;
                    }
                }
                else choice = executionMode switch
                {
                    CommandExecutionMode.Confirm => view.Choose(_text.Text("Command.Preview"), Preview,
                        ReviewChoices(editLimit.HasValue, compact: true), CommandDecision.Cancel, cancellationToken, allowDisclosure: true),
                    CommandExecutionMode.Direct => await view.CountDownAsync(Preview, editLimit.HasValue, cancellationToken,
                        chat?.CanInsertDraft == true, () => presentation.Context(view.Width)).ConfigureAwait(false),
                    _ => throw new ArgumentOutOfRangeException(nameof(executionMode))
                };
                if (choice != CommandDecision.Edit || editLimit is not { } maxLength) break;

                view.Reset();
                var revision = new InlineCommandEditor(_console, _text, view).Edit(_previewedCommand!, maxLength, cancellationToken);
                executionMode = CommandExecutionMode.Confirm;
                browse = chat is not null;
                if (!string.IsNullOrWhiteSpace(revision) && revision != _previewedCommand)
                    return new(CommandReviewAction.Edit, revision) { ConfirmRevision = true };
            }
            if (choice is not (CommandDecision.Explain or CommandDecision.Execute)) CloseInline();
        }
        else
        {
            if (chat?.AutomaticBlocked == true)
            {
                _shell.RenderWarning(_text.Text("Command.AutoStopped"));
                return new(CommandReviewAction.Cancel);
            }
            choice = executionMode switch
            {
                CommandExecutionMode.Confirm => _decisionOverride?.Invoke() ??
                    TerminalConversationPrompt.Select(_console, _text, ReviewChoices(editLimit.HasValue),
                        _text.Text("Command.Authorize"), echoSelection: false, actions: true),
                CommandExecutionMode.Direct => await new CommandCountdownView(_console, _text)
                    .WaitAsync(cancellationToken, editLimit.HasValue).ConfigureAwait(false),
                _ => throw new ArgumentOutOfRangeException(nameof(executionMode))
            };
        }

        if (choice == CommandDecision.Terminal && editLimit.HasValue) return new(CommandReviewAction.Terminal);
        if (choice == CommandDecision.Draft) return new(CommandReviewAction.InsertDraft);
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

        if (authorized && _presentation is null && executionMode == CommandExecutionMode.Confirm)
        {
            var command = TerminalText.ClipMiddle(_previewedCommand ?? string.Empty, 50);

            _console.Write(new Text(_text.Text("Command.Accepted", command), Style.Parse(TerminalTheme.Info)));
            _console.WriteLine();
            _console.WriteLine();
        }
        else if (!authorized)
        {
            ConversationText.Write(_console, new TerminalActivityRow(_text.Text("Command.Cancelled"),
                TerminalActivityState.Cancelled, useSymbols: !_shell.Options.NoEmoji));
        }

        return new(authorized ? CommandReviewAction.Execute : CommandReviewAction.Cancel) { LiveInput = authorized && allowInput };
    }

    /// <summary>Releases the current transient command while preserving committed conversation output.</summary>
    public void EndInteraction()
    {
        _presentation = null;
        _previewedCommand = null;
        _output = null;
        CloseInline();
    }

    /// <summary>Shows assessment progress inside the active chat.</summary>
    public Task WaitForReviewAsync(string command, Func<CancellationToken, Task> assess, CancellationToken cancellationToken) =>
        UseInlineChat ? Inline.WaitForReviewAsync(command, assess, cancellationToken) : assess(cancellationToken);

    /// <summary>Localizes command workflow notices and shows blocked previews inside the conversation.</summary>
    public Task ShowNoticeAsync(CommandInteractionNotice notice, CancellationToken cancellationToken = default)
    {
        var message = _text.Text(notice switch
        {
            CommandInteractionNotice.Cancelled => "Command.Cancelled",
            CommandInteractionNotice.InvalidInput => "Command.BadPaste",
            CommandInteractionNotice.DirectBlocked => "Direct.Blocked",
            CommandInteractionNotice.DirectReviewRequired => "Direct.ReviewRequired",
            CommandInteractionNotice.SummaryUnavailable => "Chat.SessionSummaryUnavailable",
            _ => throw new ArgumentOutOfRangeException(nameof(notice))
        });
        if ((notice is CommandInteractionNotice.DirectBlocked or CommandInteractionNotice.DirectReviewRequired)
            && ShowBlockedPreview(message, cancellationToken)) return Task.CompletedTask;

        _shell.RenderWarning(message);
        return Task.CompletedTask;
    }

    /// <summary>Lets the chat user read the reasons a direct command was refused without offering execution.</summary>
    private bool ShowBlockedPreview(string reason, CancellationToken cancellationToken)
    {
        if (_presentation is not { } presentation) return false;
        var warning = new Text(reason, Style.Parse($"bold {TerminalTheme.Warning}"));
        Inline.Choose(_text.Text("Command.Preview"),
            _ => new Rows(warning, new Text(" "), presentation.Preview(Inline.Width, expanded: true)),
            new[] { new TerminalMenuChoice<bool>(false, _text.Text("Common.Back")) }, false, cancellationToken);
        return true;
    }

    #endregion

    #region Implementation

    private bool UseInlineChat => _decisionOverride is null
        && TerminalSession.For(_console) is { ModeKey: "Terminal.Mode.Chat", HasPromptDock: true }
        && _console.Profile.Capabilities.Ansi && _console.Profile.Capabilities.Interactive && _console.Profile.Out.IsTerminal
        && !Console.IsInputRedirected && !Console.IsOutputRedirected;

    private InlineCommandView Inline => _inline ??= new InlineCommandView(_console, _text);

    /// <summary>Consumes temporary rows before emitting persistent text or switching input owners.</summary>
    private void CloseInline()
    {
        _inline?.Dispose();
        _inline = null;
    }

    /// <summary>Offers approval, optional editing, and copying with cancellation selected by default.</summary>
    private IReadOnlyList<TerminalMenuChoice<CommandDecision>> ReviewChoices(bool allowEdit, bool compact = false)
    {
        var choices = new List<TerminalMenuChoice<CommandDecision>>
        {
            ReviewChoice(CommandDecision.Cancel, "Common.Cancel", "X", "X", TerminalMenuTone.Negative),
            ReviewChoice(CommandDecision.Execute, "Command.Execute", "▶", ">", TerminalMenuTone.Positive)
        };
        if (allowEdit)
        {
            choices.Add(ReviewChoice(CommandDecision.Edit, "Command.Edit", "✎", "~"));
            choices.Add(ReviewChoice(CommandDecision.Terminal, "Command.TerminalTitle", "⌘", "#"));
        }
        choices.Add(ReviewChoice(CommandDecision.Explain, "Command.Explain", "?", "?"));
        choices.Add(ReviewChoice(CommandDecision.Copy, compact ? "Command.ShortCopy" : "Command.Copy", "▤", "+"));
        choices.Add(ReviewChoice(CommandDecision.CopyAndExit, compact ? "Command.ShortCopyAndExit" : "Command.CopyAndExit", "↗", "^"));
        return choices;
    }

    /// <summary>Pairs an action label with its symbol and an accessible monochrome fallback.</summary>
    private TerminalMenuChoice<CommandDecision> ReviewChoice(
        CommandDecision decision, string labelKey, string icon, string fallback, TerminalMenuTone tone = TerminalMenuTone.Primary) =>
        new(decision, TerminalTheme.IconPrefix(_shell.Options, icon, fallback) + _text.Text(labelKey), Tone: tone);

    #endregion

    #region Types

    /// <summary>Identifies the user's decision after reviewing a proposed command.</summary>
    internal enum CommandDecision { Cancel, Execute, Edit, Explain, Terminal, Copy, CopyAndExit, Manual, Draft, Back, Retry, Analyze }


    #endregion

    #region Methods

    /// <summary>Pauses the direct timer while the user reads the review and chooses the next action.</summary>
    public Task<bool> ShowExplanationAsync(CommandRiskAssessment assessment, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var choices = new TerminalMenuChoice<bool>[]
        {
            new(false, _text.Text("Common.Cancel"), Tone: TerminalMenuTone.Negative),
            new(true, _text.Text("Command.BackToReview"))
        };
        if (_presentation is not null)
        {
            var details = CommandPresentation.Create(_text, _previewedCommand!, assessment, _shell.Options);
            var back = Inline.Choose(_text.Text("Command.Explain"), _ => details.Preview(Inline.Width, true),
                choices, cancelled: false, cancellationToken);
            if (!back) CloseInline();
            return Task.FromResult(back);
        }

        TerminalTheme.WriteRule(_console, _text.Text("Command.Explain"), TerminalTheme.Info);
        if (assessment.ExplanationMarkdown is null) _shell.RenderNotice(_text.Text("Command.ExplanationLocal"));
        _markdown.RenderCommandReview(assessment.ExplanationMarkdown ?? assessment.DescriptionMarkdown);
        return Task.FromResult(TerminalConversationPrompt.Select(_console, _text, choices, _text.Text("Command.Authorize"),
            echoSelection: false, actions: true));
    }

    /// <summary>Leaves interactive input with the user's terminal and copies only when explicitly selected.</summary>
    public Task OfferTerminalAsync(string command, CommandShell shell, string directory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _shell.RenderNotice(_text.Text("Command.TerminalHandoff", CommandShellResolver.Describe(shell), TerminalText.Safe(directory)));
        try
        {
            if (TerminalConversationPrompt.Select(_console, _text, new List<TerminalMenuChoice<bool>>
            {
                new(false, _text.Text("Common.Back")),
                new(true, _text.Text("Command.Copy"))
            }, _text.Text("Command.TerminalTitle"), echoSelection: false, actions: true))
                CommandCopyView.Copy(_console, _text, _clipboard, command, exitAfterCopy: false);
        }
        catch (InteractiveFlowCanceledException) { }
        return Task.CompletedTask;
    }

    /// <summary>Creates a passive live-output view that can request local command interruption.</summary>
    /// <param name="silenceNoticeInterval">How long silence lasts before displaying an elapsed-time notice.</param>
    public ICommandOutputSession BeginExecution(TimeSpan silenceNoticeInterval, ChannelWriter<string>? input = null)
    {
        if (_presentation is not null)
        {
            Inline.Reset();
            _output = new InlineCommandOutput(_console, _text, Inline, _presentation);
        }
        return new TerminalCommandOutput(_console, _text, silenceNoticeInterval, input: input, inline: _output);
    }

    /// <summary>Shows bounded stdout, stderr, timeout, and exit metadata after an authorized command finishes.</summary>
    /// <param name="result">The captured output and execution status of the authorized command.</param>
    /// <exception cref="ArgumentNullException">Thrown when result is null.</exception>
    public void RenderExecutionResult(CommandExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var succeeded = result.State == CommandRunState.Completed;
        var exitLabel = result.Cancelled ? _text.Text("Command.Interrupted")
            : result.TimedOut ? _text.Text("Command.Timeout") : result.ExitCode?.ToString() ?? _text.Text("Command.Timeout");
        CloseInline();
        var title = _text.Text(_output is null ? "Command.Output" : "Command.InlineTitle");
        TerminalTurnHeader.Write(_console, _text, TerminalTurnKind.Tool, speaker: title, separate: _output is null);
        var summary = _text.Text("Command.ExitCode") + ": " + exitLabel;
        var details = new List<IRenderable>
        {
            new TerminalActivityRow(summary,
                result.Cancelled ? TerminalActivityState.Cancelled : succeeded ? TerminalActivityState.Completed : TerminalActivityState.Failed,
                TimeSpan.FromMilliseconds(result.ElapsedMilliseconds), !_shell.Options.NoEmoji)
        };

        var inline = _output is { HasOutput: true } && _presentation is not null;
        if (_output is { } log && _presentation is { } presentation)
        {
            var width = Math.Max(1, ConversationText.Column(_console).Width -
                (TerminalSession.For(_console).TurnBorder?.Parent is null ? 0 : 2));
            details.Insert(0, presentation.Summary(width));
            if (result.Cancelled && (result.StandardOutput.Length > 0 || result.StandardError.Length > 0))
                details.Add(new Text(_text.Text("Command.Partial"), Style.Parse(TerminalTheme.Warning)));
            details.AddRange(log.Finish(width, result.State == CommandRunState.Failed));
            var session = TerminalSession.For(_console);
            log.ForgetPrivateOutput();
            session.LastCommand = log;
        }

        if (!inline && !result.OutputWasStreamed && !string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            details.Add(new Text(" "));
            details.Add(new Text("STDOUT", Style.Parse($"bold {TerminalTheme.Info}")));
            details.Add(new Text(TerminalText.Safe(result.StandardOutput).TrimEnd('\r', '\n'), Style.Parse(TerminalTheme.Primary)));
        }

        if (!inline && !result.OutputWasStreamed && !string.IsNullOrWhiteSpace(result.StandardError))
        {
            // Successful commands can also write progress and informational messages to stderr.
            var errorColor = succeeded ? TerminalTheme.Warning : TerminalTheme.Error;

            details.Add(new Text(" "));
            details.Add(new Text("STDERR", Style.Parse($"bold {errorColor}")));
            details.Add(new Text(TerminalText.Safe(result.StandardError).TrimEnd('\r', '\n'), Style.Parse(TerminalTheme.Primary)));
        }

        if (string.IsNullOrWhiteSpace(result.StandardOutput) && string.IsNullOrWhiteSpace(result.StandardError))
        {
            details.Add(new Text(_text.Text(succeeded ? "Command.EmptySuccess" : "Command.NoOutput"), Style.Parse(TerminalTheme.Muted)));
        }

        if (result.OutputTruncated)
        {
            details.Add(new Text(_text.Text("Command.OutputTruncated"), Style.Parse(TerminalTheme.Warning)));
        }

        ConversationText.Write(_console, new Rows(details));
        if (!succeeded && !result.Cancelled && _output is null) WriteOutputIssueLink();
        TerminalTurnHeader.End(_console);
    }

    /// <summary>Lets the user inspect a failed command before sending its output for analysis.</summary>
    public CommandFailureAction ReviewFailure(CommandExecutionResult result, bool canStage, CancellationToken cancellationToken)
    {
        if (_output is null) return CommandFailureAction.Analyze;
        var action = new InlineCommandMenu(_console, _text, Inline).Failure(_output, result, canStage, cancellationToken);
        if (action == CommandDecision.Copy)
        {
            CloseInline();
            CommandCopyView.Copy(_console, _text, _clipboard, _previewedCommand, exitAfterCopy: false);
        }
        return action switch
        {
            CommandDecision.Analyze => CommandFailureAction.Analyze,
            CommandDecision.Edit => CommandFailureAction.Edit,
            CommandDecision.Retry => CommandFailureAction.Retry,
            CommandDecision.Draft => CommandFailureAction.Draft,
            CommandDecision.Cancel or CommandDecision.Copy => CommandFailureAction.Dismiss,
            _ => throw new InvalidOperationException("Unsupported command recovery action.")
        };
    }

    #endregion

    #region Implementation

    /// <summary>Offers the public issue tracker without attaching command text or output.</summary>
    private void WriteOutputIssueLink()
    {
        const string issuesUrl = "https://github.com/umbertotechnopreneur/PromptMeUp/issues";
        var columns = ConversationText.Column(_console);
        var indent = TerminalSession.For(_console).TurnBorder?.Gutter(columns.Indent, _console.Profile.Capabilities.Unicode)
            ?? new string(' ', columns.Indent);

        ConversationText.Blank(_console);
        _console.MarkupLine($"{indent}[{TerminalTheme.Warning}]{TerminalTheme.IconPrefix(_shell.Options, "⚠️", "!")}{Markup.Escape(_text.Text("Command.ReportOutputProblem"))}[/]");
        _console.MarkupLine($"{indent}[{TerminalTheme.Info} link={issuesUrl}]{issuesUrl}[/]");
    }

    #endregion
}
