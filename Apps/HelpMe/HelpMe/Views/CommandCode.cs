// SPDX-License-Identifier: MIT

using System.Text.RegularExpressions;
using Spectre.Console;

namespace HelpMe.Views;

/// <summary>Highlights shell tokens for display only. Execution and copying always use the original string.</summary>
internal static partial class CommandCode
{
    /// <summary>Appends unrecognized text verbatim, including spacing, brackets and hard line breaks.</summary>
    internal static Paragraph Render(string value)
    {
        var line = new Paragraph();
        var offset = 0;
        foreach (Match token in Tokens().Matches(value))
        {
            if (token.Index > offset) line.Append(value[offset..token.Index], Style.Parse(TerminalTheme.Primary));
            var color = token.Value[0] switch
            {
                '\'' or '"' => TerminalTheme.Success,
                '$' => TerminalTheme.AccentSecondary,
                '-' => TerminalTheme.Muted,
                _ => TerminalTheme.Info
            };
            line.Append(token.Value, Style.Parse(color));
            offset = token.Index + token.Length;
        }
        if (offset < value.Length) line.Append(value[offset..], Style.Parse(TerminalTheme.Primary));
        return line;
    }

    /// <summary>Recognizes common PowerShell and shell display tokens in linear time.</summary>
    [GeneratedRegex("""'[^'\r\n]*'|"[^"\r\n]*"|\$[\w]+|--?[\w-]+|[A-Za-z]+-[A-Za-z]+|\[\w+\]""", RegexOptions.NonBacktracking)]
    private static partial Regex Tokens();
}
