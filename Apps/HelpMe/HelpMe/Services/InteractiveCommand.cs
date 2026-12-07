// SPDX-License-Identifier: MIT
using System.Text.RegularExpressions;
using HelpMe.Models;

namespace HelpMe.Services;

/// <summary>Identifies common foreground interactions that need a real terminal owned by the user.</summary>
internal static partial class InteractiveCommand
{
    /// <summary>Recognizes standalone editors and explicit interactive Git operations before launching a child.</summary>
    internal static bool NeedsTerminal(string command) => TerminalProgram().IsMatch(command.Trim());

    /// <summary>Detects terminal-specific errors in a failed process's bounded diagnostic streams.</summary>
    internal static bool RequestedTerminal(CommandExecutionResult result) =>
        result.State == CommandRunState.Failed && (TerminalError().IsMatch(result.StandardError)
            || TerminalError().IsMatch(result.StandardOutput));

    /// <summary>Matches common editor invocations and Git options that explicitly request interaction.</summary>
    [GeneratedRegex(@"^(?:(?:vi|vim|nvim|nano|less|more|passwd)(?!\s+(?:--version|--help|-h)(?:\s|$))(?:\s|$)|git\s+(?:commit(?:\s+(?:--amend|--all|-a|--edit|-e|--verbose|-v))*\s*$|(?:add|restore|reset)\s+(?:-p|--patch|-i|--interactive)(?:\s|$)|rebase\s+(?:-i|--interactive)(?:\s|$)))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TerminalProgram();

    /// <summary>Matches explicit diagnostics about a terminal, an editor or an unavailable credential prompt.</summary>
    [GeneratedRegex(@"terminal prompts disabled|cannot prompt because user interactivity has been disabled|could not read (?:Username|Password) for|a terminal is required|not a tty|no tty present|cannot open /dev/tty|terminal is dumb, but EDITOR unset|standard input is not a terminal|input device is not a TTY", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TerminalError();
}
