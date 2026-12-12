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

/// <summary>Lets the user choose what to do with suggested commands.</summary>
public interface ICommandSuggestionView
{
    /// <summary>Indicates whether this terminal can present a continuation or command choice.</summary>
    bool IsInteractive { get; }

    #region Methods

    /// <summary>Offers shared inline next-step choices while keeping command selection separate from authorization.</summary>
    CommandSuggestionDecision Select(IReadOnlyList<SuggestedCommand> suggestions,
        bool copyOnly = false, bool canInsertDraft = false);

    #endregion
}

/// <summary>Presents AI-suggested commands and captures the user's next navigation or copy decision.</summary>
public sealed class CommandSuggestionView(
    IAnsiConsole console,
    ILocalizationService text,
    IConsoleShellView shell,
    ICommandClipboard clipboard) : ICommandSuggestionView
{

    #region Fields

    private bool _commandHintShownOnPreviousMenu;

    #endregion

    /// <summary>Checks both terminal streams before offering interactive choices.</summary>
    public bool IsInteractive => !Console.IsInputRedirected && !Console.IsOutputRedirected;

    #region Methods

    /// <summary>Offers shared inline next-step choices while keeping command selection separate from authorization.</summary>
    /// <param name="suggestions">The commands available for preview and authorization.</param>
    /// <exception cref="ArgumentNullException">Thrown when suggestions is null.</exception>
    /// <param name="copyOnly">Whether suggested commands may only be copied.</param>
    /// <param name="canInsertDraft">Whether the conversation has an editable prompt to receive a command.</param>
    public CommandSuggestionDecision Select(IReadOnlyList<SuggestedCommand> suggestions,
        bool copyOnly = false, bool canInsertDraft = false)
    {
        ArgumentNullException.ThrowIfNull(suggestions);

        if (!IsInteractive || suggestions.Count == 0)
            return new CommandSuggestionDecision(CommandSuggestionAction.DoNotExecute, null);

        var choices = CreateChoices(suggestions, copyOnly, canInsertDraft);

        // Give the safety reminder a one-in-five chance, with a gap after each appearance.
        var showHint = !copyOnly && !_commandHintShownOnPreviousMenu && Random.Shared.Next(5) == 0;

        _commandHintShownOnPreviousMenu = showHint;

        if (showHint)
        {
            TerminalTurnHeader.End(console);
            var prefix = "    " + TerminalTheme.IconPrefix(shell.Options, "ℹ️", "i");
            var hint = prefix + text.Text("CommandMenu.Hint");

            console.MarkupLine($"[{TerminalTheme.Muted}]{Markup.Escape(hint)}[/]");
        }

        while (true)
        {
            CommandSuggestionDecision selection;
            try
            {
                selection = TerminalConversationPrompt.Select(console, text, choices,
                    text.Text(copyOnly ? "Shell.CopyOnly" : "CommandMenu.Title"), numbered: true);
            }
            catch (InteractiveFlowCanceledException)
            {
                return new CommandSuggestionDecision(CommandSuggestionAction.DoNotExecute, null);
            }

            if (selection.Action is not (CommandSuggestionAction.CopyAndExit or CommandSuggestionAction.Copy
                or CommandSuggestionAction.InsertDraft)) return selection;

            var insert = selection.Action == CommandSuggestionAction.InsertDraft;
            var title = insert ? "Command.InsertDraft" : selection.Action == CommandSuggestionAction.Copy
                ? "Command.Copy" : "Command.CopyMenuTitle";
            var command = selection.SuggestedCommand ?? SelectCommand(suggestions, title);

            if (command is null) continue;
            if (insert) return new(CommandSuggestionAction.InsertDraft, command);

            if (CommandCopyView.Copy(console, text, clipboard, command.Command, exitAfterCopy: selection.Action == CommandSuggestionAction.CopyAndExit))
                return new CommandSuggestionDecision(CommandSuggestionAction.Copy, command);
        }
    }

    #endregion

    #region Implementation

    /// <summary>Offers run, copy, and draft actions for the available commands while retaining a stop choice.</summary>
    /// <param name="suggestions">Commands available for selection or copying.</param>
    /// <param name="copyOnly">Whether to offer copies instead of execution.</param>
    /// <param name="canInsertDraft">Whether the conversation can accept a command as a draft.</param>
    private IReadOnlyList<TerminalMenuChoice<CommandSuggestionDecision>> CreateChoices(
        IReadOnlyList<SuggestedCommand> suggestions, bool copyOnly, bool canInsertDraft)
    {
        var groupedCopy = suggestions.Count > 1;
        var stop = new TerminalMenuChoice<CommandSuggestionDecision>(new(CommandSuggestionAction.DoNotExecute, null),
            TerminalTheme.IconPrefix(shell.Options, "🛑", "x") + text.Text("CommandMenu.None"),
            Tone: TerminalMenuTone.Caution);
        var choices = new List<TerminalMenuChoice<CommandSuggestionDecision>>();

        choices.Add(stop);

        foreach (var command in suggestions)
        {
            choices.Add(new(new(copyOnly ? CommandSuggestionAction.Copy : CommandSuggestionAction.SelectCommand, command),
                TerminalTheme.IconPrefix(shell.Options, "⌘", ">") + text.Text(
                    copyOnly ? "Shell.CopyLabel" : "CommandMenu.RunLabel", command.Label), command.Command));
        }

        var readyCommand = groupedCopy ? null : suggestions[0];
        if (!copyOnly)
            choices.Add(new(new(CommandSuggestionAction.Copy, readyCommand),
                TerminalTheme.IconPrefix(shell.Options, "📋", "+") + text.Text("Command.Copy")));
        if (canInsertDraft && !copyOnly)
            choices.Add(new(new(CommandSuggestionAction.InsertDraft, readyCommand),
                TerminalTheme.IconPrefix(shell.Options, "✎", ">") + text.Text("Command.InsertDraft")));
        choices.Add(new(new(CommandSuggestionAction.CopyAndExit, readyCommand),
            TerminalTheme.IconPrefix(shell.Options, "↗", "+") + text.Text("Command.CopyAndExit")));
        return choices;
    }

    /// <summary>Chooses one exact command for copying or inserting, with Escape returning to the parent menu.</summary>
    /// <param name="suggestions">Commands offered in the parent menu.</param>
    /// <param name="titleKey">The action label that explains why a command is being selected.</param>
    private SuggestedCommand? SelectCommand(IReadOnlyList<SuggestedCommand> suggestions, string titleKey)
    {
        var choices = suggestions.Select(command => new TerminalMenuChoice<SuggestedCommand?>(command,
            TerminalTheme.IconPrefix(shell.Options, "📋", "+") + command.Label, command.Command)).ToList();

        choices.Add(new(null, TerminalTheme.IconPrefix(shell.Options, "↩️", "<") + text.Text("Command.CopyMenuBack")));

        try
        {
            return TerminalConversationPrompt.Select(console, text, choices,
                text.Text(titleKey), numbered: true, echoSelection: false);
        }
        catch (InteractiveFlowCanceledException)
        {
            return null;
        }
    }

    #endregion
}
