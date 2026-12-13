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


using HelpMe.Application;
using HelpMe.Models;
using Decision = HelpMe.Views.CommandAuthorizationView.CommandDecision;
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
        IReadOnlyList<CommandRiskAssessment> assessments, bool copyOnly, bool canInsertDraft, int initialIndex,
        CancellationToken cancellationToken);

    #endregion
}

/// <summary>Presents AI-suggested commands and captures the user's next navigation or copy decision.</summary>
public sealed class CommandSuggestionView(
    IAnsiConsole console,
    ILocalizationService text,
    IConsoleShellView shell,
    ICommandClipboard clipboard) : ICommandSuggestionView
{

    /// <summary>Requires two terminal streams before asking for a selection.</summary>
    public bool IsInteractive => !Console.IsInputRedirected && !Console.IsOutputRedirected;

    /// <summary>Browses local previews without contacting the provider, starting a countdown or executing a selection.</summary>
    public CommandSuggestionDecision Select(IReadOnlyList<SuggestedCommand> suggestions,
        IReadOnlyList<CommandRiskAssessment> assessments, bool copyOnly, bool canInsertDraft, int initialIndex,
        CancellationToken cancellationToken)
    {
        if (!IsInteractive || suggestions.Count == 0) return new(CommandSuggestionAction.DoNotExecute, null);

        /// <summary>Binds the displayed text and local assessment to the same suggestion.</summary>
        CommandPresentation Present(int index) =>
            CommandPresentation.Create(text, suggestions[index].Command, assessments[index], shell.Options);

        /// <summary>Keeps the page counter and label together through review.</summary>
        CommandPage Page(int index) => new(suggestions[index].Label, index, suggestions.Count);

        while (true)
        {
            (Decision Action, int Index) choice;
            using (var view = new InlineCommandView(console, text))
                choice = new InlineCommandMenu(console, text, view).Browse(suggestions.Count, Present, Page, copyOnly,
                    canInsertDraft, copyOnly ? text.Text("Shell.CopyOnly") : null, cancellationToken, initialIndex);

            var command = suggestions[choice.Index];
            switch (choice.Action)
            {
                case Decision.Copy:
                case Decision.CopyAndExit:
                    if (CommandCopyView.Copy(console, text, clipboard, command.Command, choice.Action == Decision.CopyAndExit))
                        return new(CommandSuggestionAction.Copy, command);
                    initialIndex = choice.Index;
                    continue;
                case Decision.Manual when !copyOnly:
                    return new(CommandSuggestionAction.SelectCommand, command);
                case Decision.Edit when !copyOnly:
                    return new(CommandSuggestionAction.Edit, command);
                case Decision.Draft when canInsertDraft && !copyOnly:
                    return new(CommandSuggestionAction.InsertDraft, command);
                default:
                    return new(CommandSuggestionAction.DoNotExecute, null);
            }
        }
    }
}
