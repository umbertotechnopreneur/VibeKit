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

using System.Diagnostics;
using Microsoft.Extensions.Logging;
using HelpMe.Models;

namespace HelpMe.Services;

/// <summary>Executes approved commands with bounded output and cancellation.</summary>
public interface ICommandExecutionService
{
    #region Methods

    /// <summary>Executes an approved command with the supplied cancellation and output handling.</summary>
    Task<CommandExecutionResult> ExecuteAsync(
        ApprovedCommand command,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        Action<CommandOutputUpdate>? output = null,
        CancellationToken stopToken = default);

    #endregion
}

/// <summary>Starts authorized local commands and streams their bounded output to the caller.</summary>
public sealed class CommandExecutionService : ICommandExecutionService
{
    #region Fields

    private const int MaximumCommandLineCharacters = 8_000;
    private readonly ILogger<CommandExecutionService> _logger;

    #endregion

    #region Initialization

    /// <summary>Creates the restricted child-process runner.</summary>
    public CommandExecutionService(ILogger<CommandExecutionService> logger) =>
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    #endregion

    #region Methods

    /// <summary>Runs a recently authorized command in its approved shell and captures bounded output.</summary>
    /// <param name="command">The exact command authorized by the user.</param>
    /// <param name="timeout">Total deadline, or InfiniteTimeSpan for supervised foreground execution.</param>
    /// <param name="cancellationToken">Application cancellation.</param>
    /// <param name="output">Receives normalized live output while the process is running.</param>
    /// <param name="stopToken">Stops only this command and returns its partial result.</param>
    /// <exception cref="InvalidOperationException">The authorization is missing or expired.</exception>
    public async Task<CommandExecutionResult> ExecuteAsync(
        ApprovedCommand command,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        Action<CommandOutputUpdate>? output = null,
        CancellationToken stopToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (string.IsNullOrWhiteSpace(command.AuthorizationId)
            || DateTimeOffset.UtcNow - command.ApprovedAt > TimeSpan.FromMinutes(10))
        {
            throw new InvalidOperationException("Command authorization is missing or expired.");
        }

        var streamSource = !CanUseSeparateInput(command.Text);
        if (streamSource && command.StandardInput is not null)
        {
            throw new InvalidOperationException("The command source already uses standard input.");
        }
        _logger.LogInformation("Authorized command starting. AuthorizationId={AuthorizationId}, RiskScore={RiskScore}", command.AuthorizationId, command.Assessment.Score);
        var result = await BoundedProcessRunner.RunAsync(BuildStartInfo(command), command.Text, timeout, cancellationToken,
            streamSource ? command.Text : null, output, stopToken, command.StandardInput).ConfigureAwait(false);
        _logger.LogInformation("Authorized command completed. AuthorizationId={AuthorizationId}, ExitCode={ExitCode}, TimedOut={TimedOut}, ElapsedMs={ElapsedMs}",
            command.AuthorizationId, result.ExitCode, result.TimedOut, result.ElapsedMilliseconds);
        return result with { Shell = command.Shell };
    }

    #endregion

    #region Implementation

    /// <summary>Checks whether the approved shell invocation leaves the input pipe free for command data.</summary>
    internal static bool CanUseSeparateInput(string command) => command.Length <= MaximumCommandLineCharacters;

    /// <summary>Builds a non-interactive child process for the exact approved interpreter and command.</summary>
    internal static ProcessStartInfo BuildStartInfo(ApprovedCommand approved)
    {
        var command = approved.Text;
        var streamSource = !CanUseSeparateInput(command);
        var startInfo = new ProcessStartInfo
        {
            WorkingDirectory = approved.Assessment.WorkingDirectory,
            Environment = { ["GIT_TERMINAL_PROMPT"] = "0", ["GCM_INTERACTIVE"] = "0" }
        };
        if (approved.Shell == CommandShell.Bash)
        {
            var executable = CommandShellResolver.BashExecutable
                ?? throw new PlatformNotSupportedException("Native Git Bash is unavailable on this host.");
            startInfo.FileName = executable;
            if (OperatingSystem.IsWindows())
            {
                // Without profile scripts, Git Bash needs its own native tools at the front of PATH.
                var bin = Path.GetDirectoryName(executable)!;
                var gitCmd = Path.GetFullPath(Path.Combine(bin, "..", "..", "cmd"));
                var path = string.Join(Path.PathSeparator, bin, gitCmd);
                startInfo.Environment["PATH"] = startInfo.Environment.TryGetValue("PATH", out var inherited) && !string.IsNullOrEmpty(inherited)
                    ? path + Path.PathSeparator + inherited : path;
            }
            startInfo.ArgumentList.Add("--noprofile");
            startInfo.ArgumentList.Add("--norc");
            // Privileged mode ignores imported shell functions, BASH_ENV and inherited shell options.
            // It does not request elevation or change the user's identity.
            startInfo.ArgumentList.Add("-p");
            startInfo.ArgumentList.Add(streamSource ? "-s" : "-c");
            if (!streamSource) startInfo.ArgumentList.Add(command);
            foreach (var name in startInfo.Environment.Keys.Where(name => name.StartsWith("BASH_FUNC_", StringComparison.Ordinal)
                         || name is "BASH_ENV" or "ENV" or "SHELLOPTS" or "BASHOPTS" or "CDPATH" or "GLOBIGNORE" or "PS4" or "PROMPT_COMMAND").ToArray())
                startInfo.Environment.Remove(name);
            return startInfo;
        }
        if (approved.Shell != CommandShell.PowerShell) throw new InvalidOperationException("Unsupported approved shell.");
        startInfo.FileName = "pwsh";
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-Command");
        startInfo.ArgumentList.Add(streamSource
            ? "[Console]::InputEncoding = [Text.UTF8Encoding]::new($false); [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false); Invoke-Expression ([Console]::In.ReadToEnd()); if (-not $?) { exit 1 }"
            : command);
        return startInfo;
    }

    #endregion
}
