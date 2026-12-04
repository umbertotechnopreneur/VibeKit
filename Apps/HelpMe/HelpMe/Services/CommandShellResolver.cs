// SPDX-License-Identifier: MIT
using System.Globalization;
using HelpMe.Models;
using Microsoft.Win32;
using System.Runtime.Versioning;

namespace HelpMe.Services;

/// <summary>Resolves an explicit shell or a bounded Linux parent chain without trusting terminal branding.</summary>
internal static class CommandShellResolver
{
    private static readonly Lazy<string?> CallingShell = new(DetectCallingShellName);

    private static readonly Lazy<string?> WindowsBash = new(() => OperatingSystem.IsWindows() ? FindGitBash() : null);

    internal static string? BashExecutable => OperatingSystem.IsWindows() ? WindowsBash.Value
        : OperatingSystem.IsLinux() ? "bash" : null;

    internal static IReadOnlyList<CommandShell> Choices => OperatingSystem.IsWindows()
        ? BashExecutable is null
            ? [CommandShell.Auto, CommandShell.PowerShell, CommandShell.Cmd]
            : [CommandShell.Auto, CommandShell.PowerShell, CommandShell.Bash, CommandShell.Cmd]
        : [CommandShell.Auto, CommandShell.PowerShell, CommandShell.Bash];

    internal static string ChatChoices => string.Join("|", Choices.Select(ToStorageValue));

    /// <summary>Checks whether this session has a concrete dialect before composing a provider request.</summary>
    internal static bool CanGenerate(CommandShell preference)
    {
        var shell = Resolve(preference);
        return shell != CommandShell.Auto && Choices.Contains(shell);
    }

    /// <summary>Parses the public shell names without accepting executable paths or arguments.</summary>
    internal static CommandShell Parse(string value) => value.Trim().ToLowerInvariant() switch
    {
        "auto" => CommandShell.Auto,
        "pwsh" or "powershell" => CommandShell.PowerShell,
        "bash" => CommandShell.Bash,
        "cmd" => CommandShell.Cmd,
        _ => throw new ArgumentException("Unsupported command shell.", nameof(value))
    };

    /// <summary>Formats a validated preference for persistence and form choices.</summary>
    internal static string ToStorageValue(CommandShell shell) => shell switch
    {
        CommandShell.Auto => "auto",
        CommandShell.PowerShell => "pwsh",
        CommandShell.Bash => "bash",
        CommandShell.Cmd => "cmd",
        _ => throw new ArgumentOutOfRangeException(nameof(shell))
    };

    /// <summary>Applies an optional invocation override while preserving the saved preference.</summary>
    internal static AppSettings ForInvocation(AppSettings settings, CommandShell? shell) => settings with
    {
        CommandShell = Resolve(shell ?? settings.PreferredCommandShell),
        CommandShellOverride = shell
    };

    /// <summary>Returns a stable shell for this process or leaves an ambiguous caller unresolved.</summary>
    internal static CommandShell Resolve(CommandShell preference)
    {
        if (!Enum.IsDefined(preference)) throw new ArgumentOutOfRangeException(nameof(preference));
        return preference == CommandShell.Auto ? CallingShell.Value switch
        {
            "bash" => CommandShell.Bash,
            "pwsh" => CommandShell.PowerShell,
            _ => CommandShell.Auto
        } : preference;
    }

    /// <summary>Resolves the dialect for generated commands, including Windows CMD for copying.</summary>
    internal static CommandShell ForGeneration(CommandShell preference, string language)
    {
        var shell = Resolve(preference);
        if (!CanGenerate(shell))
        {
            UiTextCatalog.TryGet("Shell.Choose", SupportedLanguages.Normalize(language), out var message);
            throw new InvalidOperationException(message);
        }
        return shell;
    }

    /// <summary>Returns only a shell that can review and execute the exact generated command.</summary>
    internal static CommandShell Require(CommandShell preference, string language)
    {
        var shell = ForGeneration(preference, language);
        if (shell != CommandShell.Cmd) return shell;

        UiTextCatalog.TryGet("Shell.CopyOnly", SupportedLanguages.Normalize(language), out var message);
        throw new InvalidOperationException(message);
    }

    /// <summary>Formats the interpreter contract shown to users and supplied to AI.</summary>
    internal static string Describe(CommandShell shell) => shell switch
    {
        CommandShell.PowerShell => "PowerShell 7 (pwsh -NoLogo -NoProfile -NonInteractive)",
        CommandShell.Bash when OperatingSystem.IsWindows() => "Bash (Git for Windows, bash --noprofile --norc -p)",
        CommandShell.Bash => "Bash (bash --noprofile --norc -p)",
        CommandShell.Cmd => "Windows Command Prompt (cmd.exe syntax for copying only; HelpMe cannot execute it)",
        _ => throw new InvalidOperationException("A concrete command shell is required.")
    };

    /// <summary>Finds the native MSYS Bash inside a machine installation of Git for Windows.</summary>
    [SupportedOSPlatform("windows")]
    private static string? FindGitBash()
    {
        var roots = new List<string>();
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var path = Environment.GetFolderPath(folder);
            if (path.Length > 0) roots.Add(Path.Combine(path, "Git"));
        }

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var git = machine.OpenSubKey(@"SOFTWARE\GitForWindows");
                if (git?.GetValue("InstallPath") is string root && Path.IsPathFullyQualified(root)) roots.Add(root);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // The standard installation folders remain usable when the registry cannot be read.
            }
        }

        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var bin = Path.Combine(root, "usr", "bin");
            var bash = Path.Combine(bin, "bash.exe");
            if (File.Exists(bash) && File.Exists(Path.Combine(bin, "msys-2.0.dll"))
                && File.Exists(Path.Combine(root, "cmd", "git.exe"))) return bash;
        }
        return null;
    }

    /// <summary>Uses Linux executable identity, skipping only known launchers; other platforms retain PowerShell.</summary>
    internal static string? CallingShellName => CallingShell.Value;

    /// <summary>Identifies the first calling shell without consulting terminal branding or the login-shell variable.</summary>
    private static string? DetectCallingShellName()
    {
        if (!OperatingSystem.IsLinux()) return "pwsh";
        try
        {
            var pid = Environment.ProcessId;
            var visited = new HashSet<int>();
            for (var depth = 0; depth < 8 && pid > 1 && visited.Add(pid); depth++)
            {
                var stat = File.ReadAllText($"/proc/{pid}/stat");
                var end = stat.LastIndexOf(')');
                if (end < 0) return null;
                var fields = stat[(end + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length < 2 || !int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out pid))
                    return null;
                var executable = File.ResolveLinkTarget($"/proc/{pid}/exe", returnFinalTarget: true);
                var name = executable?.Name;
                if (name is "bash" or "pwsh" or "zsh" or "fish") return name;
                if (name is not ("dotnet" or "hm" or "env" or "timeout")) return null;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // An inaccessible or disappearing parent is ambiguous, never evidence for another shell.
        }
        return null;
    }
}
