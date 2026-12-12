// SPDX-License-Identifier: MIT

using HelpMe.Application;
using HelpMe.Models;
using HelpMe.Services;

namespace HelpMe.Views;

/// <summary>Presents an application turn in the current terminal conversation.</summary>
internal sealed class TerminalConversationTurnFeedback(IChatView chat, IConsoleShellView shell, ILocalizationService text,
    string assistantName, string? goal, CancellationToken cancellationToken) : IConversationTurnFeedback
{
    /// <summary>Shows model activity while the application sends the request.</summary>
    public Task WaitForModelAsync(Func<Task> operation) =>
        shell.RunWithStatusAsync(text.Text("Status.Thinking"), async () =>
        {
            await operation().ConfigureAwait(false);
            return true;
        }, compact: true);

    /// <summary>Shows the skills selected by the application.</summary>
    public void ShowSkills(IReadOnlyList<SkillDefinition> skills) => shell.RenderActiveSkills(skills);

    /// <summary>Shows a recoverable context warning.</summary>
    public void ShowWarning(string message) => shell.RenderWarning(message);

    /// <summary>Shows the number of messages removed from active model context.</summary>
    public void ShowMemoryPruned(int count) => chat.RenderMemoryPruned(count);

    /// <summary>Renders the answer and local confirmations using the user's terminal preferences.</summary>
    public void ShowResult(ConversationTurnResult result)
    {
        if (result.CommandEvidence is { } evidence)
            shell.RenderNotice(text.Text("Command.Evidence", evidence.Stream,
                TerminalText.Safe(TerminalText.ClipMiddle(evidence.Text, 240))));

        var body = result.Response.Text;
        if (result.Confirmations.Count > 0)
        {
            var confirmations = FormatConfirmations(result.Confirmations, shell.Options);
            body = body.Length == 0 ? confirmations : confirmations + "\n\n" + body;
        }
        chat.RenderAssistant(body, animate: true, cancellationToken, assistantName);

        if (goal is not null && result.GoalEvidence is { } excerpt) chat.RenderGoal(goal, excerpt);
    }

    /// <summary>Formats application confirmations in the same style for model turns and local commands.</summary>
    internal static string FormatConfirmations(IReadOnlyList<string> confirmations, ConsoleRenderOptions options)
    {
        var icon = TerminalTheme.IconPrefix(options, "✅", "+");
        return string.Join("\n\n", confirmations.Select(confirmation => icon + confirmation));
    }
}
