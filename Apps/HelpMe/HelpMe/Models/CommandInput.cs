// SPDX-License-Identifier: MIT

namespace HelpMe.Models;

/// <summary>Rejects terminal protocol bytes before a draft can become an executable command.</summary>
internal static class CommandInput
{
    /// <summary>Preserves ordinary multiline shell text, including tabs, without stripping or joining unsafe fragments.</summary>
    internal static bool HasUnsafeControls(string value) =>
        value.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'));
}
