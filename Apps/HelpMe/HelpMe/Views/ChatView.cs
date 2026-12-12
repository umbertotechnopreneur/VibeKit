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


using HelpMe.Models;
using HelpMe.Services;
using Spectre.Console;

namespace HelpMe.Views;

/// <summary>Displays conversation turns and reads messages from the terminal.</summary>
public interface IChatView
{

    #region Methods

    /// <summary>Starts chat with its essential shortcuts, leaving the full command guide on demand.</summary>
    void RenderIntro();

    /// <summary>Shows every chat command and the session-summary explanation when the user asks for help.</summary>
    void RenderCommandGuide();

    /// <summary>Shows the current goal and any matching evidence from a completed command.</summary>
    void RenderGoal(string goal, string? evidence = null);

    /// <summary>Opens the same local editor used by the authorization preview, seeded with a failed command.</summary>
    string EditCommand(string command, int limit);

    /// <summary>Shows recent command results or the selected entry's captured output.</summary>
    void RenderCommandHistory(IReadOnlyList<CommandExecutionResult> results, int? selected = null);

    /// <summary>Shows a compact reminder of saved-memory commands available inside chat.</summary>
    void RenderMemoryHint();

    /// <summary>Reads one bounded message while showing the full editing guide only on the first prompt.</summary>
    string ReadMessage(int maximumCharacters, string? userName = null, ShellRuntimeStatus? status = null, string? initialDraft = null);

    /// <summary>Renders the user label above an indented text column, matching the typed-input rhythm.</summary>
    void RenderUser(string text);

    /// <summary>Renders a model response through the Markdown renderer so formatting never degrades into raw source text.</summary>
    void RenderAssistant(string markdown, bool animate, CancellationToken cancellationToken,
        string assistantName = AppSettings.DefaultAssistantName);

    /// <summary>Notifies the user when old active-context messages were pruned but remain in the session ledger.</summary>
    void RenderMemoryPruned(int messageCount);

    #endregion
}

/// <summary>Renders chat turns, AI activity, and follow-up choices without owning conversation state.</summary>
public sealed class ChatView : IChatView
{

    #region Fields

    private readonly IAnsiConsole _console;
    private readonly ILocalizationService _text;
    private readonly IPoorMarkdownRenderer _markdown;
    private readonly IConsoleShellView _shell;
    private bool _inputHintShown;

    #endregion

    #region Initialization

    /// <summary>Creates the lightweight multi-turn chat control.</summary>
    public ChatView(
        IAnsiConsole console,
        ILocalizationService text,
        IPoorMarkdownRenderer markdown,
        IConsoleShellView shell)
    {
        _console = console ?? throw new ArgumentNullException(nameof(console));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _markdown = markdown ?? throw new ArgumentNullException(nameof(markdown));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
    }

    #endregion

    #region Methods

    /// <summary>Starts chat with its essential shortcuts, leaving the full command guide on demand.</summary>
    public void RenderIntro()
    {
        _inputHintShown = false;
        TerminalSession.For(_console).SetMode(ConversationDisplayMode.Chat, hasPromptDock: true);
        var icon = TerminalTheme.IconPrefix(_shell.Options, "💬", ">");

        TerminalTheme.WriteRule(_console, $"{icon}{_text.Text("Chat.Title")}", TerminalTheme.Accent);
        var shortcuts = new[] { "/goal", "/results", "/suspend", "/resume", "/help" };
        ConversationText.Write(_console, new Markup($"[bold {TerminalTheme.Info}]/run[/] " +
            $"[{TerminalTheme.Primary}]{Markup.Escape(_text.Text("Chat.RunFromPrompt"))}[/]"));

        _console.MarkupLine($"  [{TerminalTheme.Muted}]{Markup.Escape(_text.Text("Chat.CommandsHeading"))}[/] " +
            string.Join($" [{TerminalTheme.Divider}]·[/] ", shortcuts.Select(shortcut =>
                $"[bold {TerminalTheme.Info}]{Markup.Escape(shortcut)}[/]")));
        _console.WriteLine();
    }

    /// <summary>Shows every chat command and the session-summary explanation when the user asks for help.</summary>
    public void RenderCommandGuide()
    {
        TerminalTurnHeader.End(_console);
        RenderGuideGroup("Chat.Guide.Goals",
            [("/goal", "Chat.GoalHelp"), ("/done", "Chat.DoneHelp"), ("/suspend", "Chat.SuspendHelp"), ("/resume", "Chat.ResumeHelp")]);
        RenderGuideGroup("Chat.Guide.Commands",
            [(_text.Text("Chat.Command.RunSyntax"), "Chat.Command.Run"), ("/results [N]", "Chat.ResultsHelp"),
             ("/retry", "Command.RetryHint"), ("/cd", "Chat.DirectoryHelp"), ("/mode", "Chat.ModeHelp"),
             ($"/shell [{CommandShellResolver.ChatChoices}]", "Shell.ChatHelp")]);
        RenderGuideGroup("Chat.Guide.Session",
            [("/help", "Chat.Command.Help"), ("/status", "Chat.Command.Status"), ("/context", "Chat.Command.Context"),
             ("/costs", "Chat.Command.Costs"), ("/clear", "Chat.Command.Clear"), ("/exit", "Chat.Command.Exit")]);
        var indent = ConversationText.Column(_console).Indent;
        _console.Write(new Padder(new Text(_text.Text("Chat.DisplayHint"), Style.Parse(TerminalTheme.Muted)),
            new Padding(indent, 0, 0, 0)));
        _console.WriteLine();
        RenderGuideGroup("Lab.Title",
            [("/skills", "Help.Skills"), ("/learning", "Help.Learning"), ("/proposals", "Help.Proposals"),
             ("/dream", "Help.Dream"), ("/heartbeat", "Help.Heartbeat")]);
        _console.WriteLine();
        RenderMemoryHint();
    }

    /// <summary>Shows the full goal and the command evidence the user can evaluate before closing it.</summary>
    public void RenderGoal(string goal, string? evidence = null)
    {
        var metrics = new List<CompactTerminalMetric>
        {
            TerminalTheme.CompactMetric(_text.Text("Chat.GoalLabel"), TerminalText.Safe(goal), TerminalTheme.Accent)
        };
        if (evidence is not null)
            metrics.Add(TerminalTheme.CompactMetric(_text.Text("Chat.GoalEvidence"), TerminalText.Safe(evidence)));

        var (width, _) = ConversationText.Column(_console);
        ConversationText.Blank(_console);
        ConversationText.Write(_console, TerminalTheme.PairGrid(metrics, preferredPairs: 1, width: width));
        if (evidence is not null)
        {
            ConversationText.Blank(_console);
            ConversationText.Write(_console, new Text(_text.Text("Chat.GoalDecision"), Style.Parse(TerminalTheme.Muted)));
        }
        ConversationText.Blank(_console);
    }

    /// <summary>Shows a compact reminder of saved-memory commands available inside chat.</summary>
    public void RenderMemoryHint()
    {
        var remember = $"[bold {TerminalTheme.Info}]{Markup.Escape(_text.Text("Chat.Command.RememberSyntax"))}[/]";
        var memories = $"[bold {TerminalTheme.Info}]/memories[/]";
        var forget = $"[bold {TerminalTheme.Info}]/forget <id>[/]";

        _console.MarkupLine($"  [{TerminalTheme.Muted}]{_text.Text("Chat.MemoryHint", remember, memories, forget)}[/]");
        _console.WriteLine();
    }

    /// <summary>Uses semantic accents for command outcomes and keeps the literal output in terminal scrollback.</summary>
    public void RenderCommandHistory(IReadOnlyList<CommandExecutionResult> results, int? selected = null)
    {
        TerminalTheme.WriteRule(_console, _text.Text("Chat.ResultsTitle"), TerminalTheme.Accent);
        if (results.Count == 0)
        {
            _console.MarkupLine($"[{TerminalTheme.Muted}]{Markup.Escape(_text.Text("Chat.ResultsEmpty"))}[/]");
            return;
        }

        var start = selected is int number ? number - 1 : 0;
        var end = selected ?? results.Count;
        for (var index = start; index < end; index++)
        {
            var result = results[index];
            var tone = result.State == CommandRunState.Completed ? TerminalTheme.Success
                : result.State == CommandRunState.Interrupted ? TerminalTheme.Warning : TerminalTheme.Error;
            var exit = result.Cancelled ? _text.Text("Command.Interrupted") : result.TimedOut ? _text.Text("Command.Timeout")
                : result.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "—";
            var command = selected is null
                ? TerminalText.ClipMiddle(result.Command, Math.Max(20, _console.Profile.Width - 8)).Replace('\n', ' ')
                : TerminalText.VisibleControls(result.Command.ReplaceLineEndings("\n"));
            _console.MarkupLine($"[bold {tone}]{index + 1}[/]  [bold {TerminalTheme.Primary}]{Markup.Escape(command)}[/]");
            _console.MarkupLine($"   [{TerminalTheme.Muted}]{Markup.Escape(CommandShellResolver.Describe(result.Shell))} · " +
                $"{Markup.Escape(_text.Text("Command.ExitCode"))}[/] [{tone}]{Markup.Escape(exit)}[/]");

            if (selected is not null)
            {
                var streams = new[] { (Label: "STDOUT", Text: result.StandardOutput), (Label: "STDERR", Text: result.StandardError) };
                foreach (var stream in streams.Where(stream => !string.IsNullOrWhiteSpace(stream.Text)))
                {
                    _console.WriteLine();
                    _console.MarkupLine($"[underline {TerminalTheme.Info}]{stream.Label}[/]");
                    _console.Write(new Text(TerminalText.Safe(stream.Text), Style.Parse(TerminalTheme.Primary)));
                    _console.WriteLine();
                }
                if (streams.All(stream => string.IsNullOrWhiteSpace(stream.Text)))
                    _console.WriteLine(_text.Text("Command.NoOutput"));
                if (result.OutputTruncated) _console.WriteLine(_text.Text("Command.OutputTruncated"));
            }
        }

        if (selected is null)
        {
            _console.WriteLine();
            _console.MarkupLine($"[bold {TerminalTheme.Info}]/results N[/]  [{TerminalTheme.Muted}]{Markup.Escape(_text.Text("Chat.ResultsHelp"))}[/]");
        }
        _console.WriteLine();
    }

    /// <summary>Edits a retry draft and shows both revisions locally before a new review.</summary>
    public string EditCommand(string command, int limit)
    {
        var edited = new MultilineChatPrompt(_console, _text).ReadCommand(command, limit);
        if (!string.IsNullOrWhiteSpace(edited) && !string.Equals(edited, command, StringComparison.Ordinal))
        {
            _console.Write(new Text("− " + TerminalText.VisibleControls(command), Style.Parse(TerminalTheme.Muted)));
            _console.WriteLine();
            _console.Write(new Text("+ " + TerminalText.VisibleControls(edited), Style.Parse(TerminalTheme.Primary)));
            _console.WriteLine();
        }
        return edited;
    }

    /// <summary>Reads one bounded message while showing the full editing guide only on the first prompt.</summary>
    public string ReadMessage(int maximumCharacters, string? userName = null, ShellRuntimeStatus? status = null, string? initialDraft = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumCharacters);
        var name = string.IsNullOrWhiteSpace(userName) ? _text.Text("Chat.You") : userName.Trim();
        var label = $"{name} ›";
        var input = new MultilineChatPrompt(_console, _text).Read(label, maximumCharacters, status,
            showHint: !_inputHintShown, initialDraft: initialDraft);

        _inputHintShown = true;

        return input;
    }

    /// <summary>Renders the user label above an indented text column, matching the typed-input rhythm.</summary>
    /// <param name="text">The accepted user message.</param>
    /// <exception cref="ArgumentException">The message is blank.</exception>
    public void RenderUser(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        TerminalTurnHeader.Write(_console, _text, TerminalTurnKind.User);
        ConversationText.Write(_console, new Text(TerminalText.Safe(text), Style.Parse(TerminalTheme.Primary)));
        TerminalTurnHeader.End(_console);
        TerminalSession.For(_console).History.Add(TerminalTurnKind.User, _text.Text("Terminal.Role.User"),
            new Text(TerminalText.Safe(text), Style.Parse(TerminalTheme.Primary)), text.Length);
    }

    /// <summary>Renders a model response through the Markdown renderer so formatting never degrades into raw source text.</summary>
    /// <param name="markdown">Completed response, including an optional leading heading.</param>
    /// <param name="animate">Whether to animate prose when console settings permit it.</param>
    /// <param name="cancellationToken">Cancels rendering without discarding retained history.</param>
    /// <param name="assistantName">The local display name for this reply.</param>
    /// <exception cref="ArgumentNullException">The response is missing.</exception>
    /// <exception cref="OperationCanceledException">Rendering was cancelled.</exception>
    public void RenderAssistant(string markdown, bool animate, CancellationToken cancellationToken,
        string assistantName = AppSettings.DefaultAssistantName)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        cancellationToken.ThrowIfCancellationRequested();
        var (heading, body) = SeparateLeadingHeading(markdown);
        var document = PoorMarkdownRenderer.Parse(body);

        TerminalSession.For(_console).History.Add(TerminalTurnKind.Assistant, heading ?? string.Empty,
            document, markdown.Length, speaker: assistantName);
        TerminalTurnHeader.Write(_console, _text, TerminalTurnKind.Assistant, heading, speaker: assistantName);

        try
        {
            if (!string.IsNullOrWhiteSpace(body))
            {
                var shouldAnimate = animate && !_shell.Options.NoAnimation && !Console.IsOutputRedirected;
                _markdown.Render(document, shouldAnimate, cancellationToken);
            }

            ConversationText.Blank(_console);
        }
        catch
        {
            TerminalTurnHeader.End(_console);
            throw;
        }

        if (!TerminalSession.For(_console).HasPromptDock) TerminalTurnHeader.End(_console);
    }

    /// <summary>Notifies the user when old active-context messages were pruned but remain in the session ledger.</summary>
    public void RenderMemoryPruned(int messageCount) =>
        _console.MarkupLine($"[{TerminalTheme.Warning}]{Markup.Escape(_text.Text("Chat.Pruned", messageCount))}[/]");

    #endregion

    #region Implementation

    /// <summary>Groups related commands in two columns, stacking the description when space is limited.</summary>
    private void RenderGuideGroup(string titleKey, (string Command, string DescriptionKey)[] commands)
    {
        var indent = ConversationText.Column(_console).Indent;
        TerminalTheme.WriteRule(_console, _text.Text(titleKey), TerminalTheme.Accent, indent);
        var grid = new Grid().AddColumn(new GridColumn { Padding = new Padding(0, 0, 2, 0) });
        var stacked = _console.Profile.Width - indent - commands.Max(item => TerminalText.Width(item.Command)) < 32;
        if (!stacked) grid.AddColumn(new GridColumn { Padding = new Padding(0) });
        foreach (var (command, key) in commands)
        {
            var label = new Text(command, Style.Parse($"bold {TerminalTheme.Info}"));
            var description = new Text(_text.Text(key), Style.Parse(TerminalTheme.Muted));
            if (stacked)
            {
                grid.AddRow(label);
                grid.AddRow(new Padder(description, new Padding(2, 0, 0, 0)));
                grid.AddRow(new Text(" "));
            }
            else
            {
                grid.AddRow(label, description);
            }
        }
        _console.Write(new Padder(grid, new Padding(indent, 0, 0, 0)));
    }

    /// <summary>Separates one leading Markdown heading so it can appear below the assistant’s name.</summary>
    private static (string? Heading, string Body) SeparateLeadingHeading(string markdown)
    {
        var normalized = markdown.Replace("\r\n", "\n", StringComparison.Ordinal);
        var lineEnd = normalized.IndexOf('\n');
        var firstLine = lineEnd >= 0 ? normalized[..lineEnd] : normalized;
        var markerCount = firstLine.TakeWhile(character => character == '#').Count();

        if (markerCount is < 1 or > 3 || firstLine.Length <= markerCount || !char.IsWhiteSpace(firstLine[markerCount]))
        {
            return (null, markdown);
        }

        var heading = firstLine[markerCount..].Trim();

        if (string.IsNullOrWhiteSpace(heading))
        {
            return (null, markdown);
        }

        var body = lineEnd < 0 ? string.Empty : normalized[(lineEnd + 1)..].TrimStart('\n');

        return (heading, body);
    }

    #endregion
}
