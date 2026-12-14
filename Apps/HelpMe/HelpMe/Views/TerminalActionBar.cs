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


using Spectre.Console;
using Spectre.Console.Rendering;

namespace HelpMe.Views;

/// <summary>Describes one terminal action without coupling its presentation to a command handler.</summary>
internal sealed record TerminalAction(string Label, string Color, bool Selected = false);

/// <summary>Renders consistently spaced, keyboard-focused actions without an enclosing frame.</summary>
internal static class TerminalActionBar
{

    #region Methods

    /// <summary>Places actions in one open row and optionally omits each button's brackets.</summary>
    internal static IRenderable Create(IReadOnlyList<TerminalAction> actions, bool showBrackets = true, int preferredIndent = 0)
    {
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentOutOfRangeException.ThrowIfNegative(preferredIndent);

        if (actions.Count == 0)
        {
            throw new ArgumentException("An action bar needs at least one action.", nameof(actions));
        }

        return new ActionRow(actions, showBrackets, preferredIndent);
    }

    /// <summary>Renders a row of menu actions with the active theme's semantic colors.</summary>
    internal static IRenderable Create<T>(IReadOnlyList<TerminalMenuChoice<T>> choices, int selected, bool numbered = false,
        int preferredIndent = 0) =>
        Create(choices.Select((choice, index) => new TerminalAction(
            (numbered ? $"{index}  " : string.Empty) + choice.Label, choice.Tone switch
            {
                TerminalMenuTone.Positive => TerminalTheme.PositiveAction,
                TerminalMenuTone.Negative => TerminalTheme.NegativeAction,
                _ => TerminalChoiceMenu.Color(choice.Tone)
            }, index == selected)).ToArray(), showBrackets: false, preferredIndent: preferredIndent);

    /// <summary>Moves focus across the row while retaining the existing vertical shortcuts.</summary>
    internal static int MoveFocus(ConsoleKeyInfo key, int selected, int count, int firstAction = 0) => key.Key switch
    {
        ConsoleKey.LeftArrow when selected >= firstAction => selected == firstAction ? count - 1 : selected - 1,
        ConsoleKey.RightArrow when selected >= firstAction => selected == count - 1 ? firstAction : selected + 1,
        ConsoleKey.UpArrow => (selected + count - 1) % count,
        ConsoleKey.DownArrow => (selected + 1) % count,
        ConsoleKey.Tab => (selected + (key.Modifiers.HasFlag(ConsoleModifiers.Shift) ? count - 1 : 1)) % count,
        ConsoleKey.Home => 0,
        ConsoleKey.End => count - 1,
        _ => selected
    };

    #endregion

    #region Types

    /// <summary>Fits all buttons into a single terminal row and keeps focus visible.</summary>
    private sealed class ActionRow(IReadOnlyList<TerminalAction> actions, bool showBrackets, int preferredIndent) : IRenderable
    {
        private readonly string[] _labels = actions.Select(action => showBrackets ? $"[ {action.Label} ]" : action.Label).ToArray();

        /// <summary>Accepts the available width without requesting a wrapped action row.</summary>
        public Measurement Measure(RenderOptions options, int maxWidth) =>
            new(0, Math.Min(_labels.Sum(TerminalText.Width) + 4 * actions.Count - 2 + preferredIndent, Math.Max(0, maxWidth)));

        /// <summary>Shares the available cells among the buttons, giving unused cells to longer labels.</summary>
        public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
        {
            var gap = maxWidth >= 8 * actions.Count ? 2 : maxWidth >= 5 * actions.Count ? 1 : 0;
            var remaining = Math.Max(0, maxWidth - gap * (actions.Count - 1));
            var widths = new int[actions.Count];
            var desired = _labels.Select(label => TerminalText.Width(label) + 2).ToArray();
            var order = Enumerable.Range(0, actions.Count).OrderByDescending(index => actions[index].Selected).ToArray();
            var focused = order[0];
            if (actions[focused].Selected)
            {
                var focusedWidth = Math.Min(desired[focused], Math.Max(0, Math.Min(remaining / 2, remaining - 4 * (actions.Count - 1))));
                widths[focused] = focusedWidth;
                remaining -= focusedWidth;
            }
            while (remaining > 0)
            {
                var previous = remaining;
                foreach (var index in order)
                {
                    if (widths[index] == desired[index]) continue;
                    widths[index]++;
                    if (--remaining == 0) break;
                }
                if (remaining == previous) break;
            }

            // Reduce indentation before shortening either label on a narrow terminal.
            var indent = Math.Min(preferredIndent, remaining);
            if (indent > 0) yield return new Segment(new string(' ', indent));
            var separator = new Segment(new string(' ', gap));
            for (var index = 0; index < actions.Count; index++)
            {
                if (widths[index] == 0) continue;
                if (index > 0 && gap > 0) yield return separator;
                var action = actions[index];
                var style = action.Selected && !action.Color.Contains(" on ", StringComparison.Ordinal)
                    ? $"{TerminalTheme.SelectionForeground} on {TerminalTheme.SelectionBackground}"
                    : action.Color;
                var marker = action.Selected ? ">" : " ";
                var label = widths[index] == 1 ? marker : marker + " " + TerminalText.Clip(_labels[index], widths[index] - 2);
                yield return new Segment(label, Style.Parse(action.Selected ? $"bold {style}" : style));
            }
        }
    }

    #endregion
}
