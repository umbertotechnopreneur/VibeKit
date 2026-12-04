// SPDX-License-Identifier: MIT
using HelpMe.Models;

namespace HelpMe.Services;

/// <summary>Resolves literal directory changes relative to one conversation.</summary>
internal static class ChatWorkingDirectory
{
    private static readonly string[] Phrases = ["change directory to ", "switch to directory ", "go to folder ",
        "spostiamoci in ", "entra in ", "vai nella cartella ", "allons dans ", "va dans le dossier ",
        "wechsle in den ordner ", "cambia al directorio ", "entra en ", "chuyển sang thư mục "];

    /// <summary>Recognizes a local /cd directive or an unambiguous request containing one path.</summary>
    internal static bool TryReadRequest(string input, out string path)
    {
        var parts = input.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 0 && parts[0].Equals("/cd", StringComparison.OrdinalIgnoreCase))
        {
            path = parts.Length == 2 ? parts[1].Trim() : string.Empty;
            return true;
        }

        var prefix = Phrases.FirstOrDefault(value => input.StartsWith(value, StringComparison.OrdinalIgnoreCase));
        path = prefix is null ? string.Empty : input[prefix.Length..].Trim();
        if (path.Length == 0 || path.Any(char.IsControl)) return false;
        // Multi-action requests stay in chat. Quoting makes a path containing spaces unambiguous.
        return IsQuotedPath(path) || !path.Any(c => char.IsWhiteSpace(c) || c is ';' or '|' or '&' or '?' or '\'' or '"');
    }

    /// <summary>Finds an existing directory without evaluating shell syntax or changing the host process.</summary>
    internal static string? Resolve(string input, string current, CommandShell shell)
    {
        var path = IsQuotedPath(input) ? input[1..^1] : input;
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl)) return null;
        try
        {
            var windows = OperatingSystem.IsWindows();
            if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal)
                || (windows && path.StartsWith(@"~\", StringComparison.Ordinal)))
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (home.Length == 0) return null;
                path = path.Length == 1 ? home : Path.Join(home, path[2..]);
            }
            else if (windows && shell == CommandShell.Bash && path.StartsWith('/'))
            {
                // Git Bash exposes Windows drives as /c, /d, and so on.
                if (path.Length < 2 || !char.IsAsciiLetter(path[1]) || (path.Length > 2 && path[2] != '/')) return null;
                path = path[1] + @":\" + path[2..].TrimStart('/');
            }
            var absolute = Path.GetFullPath(path, current);
            return Directory.Exists(absolute) ? Path.TrimEndingDirectorySeparator(absolute) : null;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Checks for one matching pair of quotes around the entire path.</summary>
    private static bool IsQuotedPath(string path) =>
        path.Length >= 2 && path[0] is '\'' or '"' && path.IndexOf(path[0], 1) == path.Length - 1;
}
