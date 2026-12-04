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

    /// <summary>Shows a compact reminder of saved-memory commands available inside chat.</summary>
    void RenderMemoryHint();

    /// <summary>Reads one bounded message while showing the full editing guide only on the first prompt.</summary>
    string ReadMessage(int maximumCharacters, string? userName = null, ShellRuntimeStatus? status = null);

    /// <summary>Renders the user label above an indented text column, matching the typed-input rhythm.</summary>
    void RenderUser(string text);

    /// <summary>Renders a model response through the Markdown renderer so formatting never degrades into raw source text.</summary>
    void RenderAssistant(string markdown, bool animate, CancellationToken cancellationToken);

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
        var shortcuts = new[] { "/goal", "/shell", _text.Text("Chat.Command.RunSyntax"), "/help" };

        _console.MarkupLine($"  [{TerminalTheme.Muted}]{Markup.Escape(_text.Text("Chat.CommandsHeading"))}[/] " +
            string.Join($" [{TerminalTheme.Divider}]·[/] ", shortcuts.Select(shortcut =>
                $"[bold {TerminalTheme.Info}]{Markup.Escape(shortcut)}[/]")));
        _console.WriteLine();
    }

    /// <summary>Shows every chat command and the session-summary explanation when the user asks for help.</summary>
    public void RenderCommandGuide()
    {
        _console.WriteLine();
        _console.MarkupLine($"  [{TerminalTheme.Muted}]{Markup.Escape(_text.Text("Chat.CommandsHeading"))}[/]");
        _console.WriteLine();
        RenderCommandHint("/help", "Chat.Command.Help");
        RenderCommandHint(_text.Text("Chat.Command.RunSyntax"), "Chat.Command.Run");
        RenderCommandHint("/goal", "Chat.GoalHelp");
        RenderCommandHint("/done", "Chat.DoneHelp");
        RenderCommandHint($"/shell [{CommandShellResolver.ChatChoices}]", "Shell.ChatHelp");
        RenderCommandHint("/clear", "Chat.Command.Clear");
        RenderCommandHint("/costs", "Chat.Command.Costs");
        RenderCommandHint("/status", "Chat.Command.Status");
        RenderCommandHint("/context", "Chat.Command.Context");
        RenderCommandHint("/exit", "Chat.Command.Exit");
        _console.WriteLine();
        _console.MarkupLine($"  [{TerminalTheme.Muted}]{Markup.Escape(_text.Text("Chat.DisplayHint"))}[/]");
        _console.WriteLine();
        RenderMemoryHint();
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

    /// <summary>Reads one bounded message while showing the full editing guide only on the first prompt.</summary>
    public string ReadMessage(int maximumCharacters, string? userName = null, ShellRuntimeStatus? status = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumCharacters);
        var name = string.IsNullOrWhiteSpace(userName) ? _text.Text("Chat.You") : userName.Trim();
        var label = $"{name} ›";
        var input = new MultilineChatPrompt(_console, _text).Read(label, maximumCharacters, status, showHint: !_inputHintShown);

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
        TerminalSession.For(_console).History.Add(TerminalTurnKind.User, _text.Text("Terminal.Role.User"),
            new Text(TerminalText.Safe(text), Style.Parse(TerminalTheme.Primary)), text.Length);
    }

    /// <summary>Renders a model response through the Markdown renderer so formatting never degrades into raw source text.</summary>
    /// <param name="markdown">Completed response, including an optional leading heading.</param>
    /// <param name="animate">Whether to animate prose when console settings permit it.</param>
    /// <param name="cancellationToken">Cancels rendering without discarding retained history.</param>
    /// <exception cref="ArgumentNullException">The response is missing.</exception>
    /// <exception cref="OperationCanceledException">Rendering was cancelled.</exception>
    public void RenderAssistant(string markdown, bool animate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(markdown);
        cancellationToken.ThrowIfCancellationRequested();
        var (heading, body) = SeparateLeadingHeading(markdown);
        var document = PoorMarkdownRenderer.Parse(body);

        TerminalSession.For(_console).History.Add(TerminalTurnKind.Assistant, heading ?? string.Empty,
            document, markdown.Length);
        TerminalTurnHeader.Write(_console, _text, TerminalTurnKind.Assistant, heading);

        if (!string.IsNullOrWhiteSpace(body))
        {
            var shouldAnimate = animate && !_shell.Options.NoAnimation && !Console.IsOutputRedirected;

            _markdown.Render(document, shouldAnimate, cancellationToken);
        }

        _console.WriteLine();
    }

    /// <summary>Notifies the user when old active-context messages were pruned but remain in the session ledger.</summary>
    public void RenderMemoryPruned(int messageCount) =>
        _console.MarkupLine($"[{TerminalTheme.Warning}]{Markup.Escape(_text.Text("Chat.Pruned", messageCount))}[/]");

    #endregion

    #region Implementation

    /// <summary>Renders one slash command and its localized behavior as a compact two-column guide.</summary>
    private void RenderCommandHint(string command, string descriptionKey) =>
        _console.MarkupLine(
            $"  [bold {TerminalTheme.Info}]{Markup.Escape(command),-18}[/] " +
            $"[{TerminalTheme.Muted}]{Markup.Escape(_text.Text(descriptionKey))}[/]");

    /// <summary>Separates one leading Markdown heading so the assistant identity and response title share a single line.</summary>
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
