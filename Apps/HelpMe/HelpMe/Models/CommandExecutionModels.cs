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

namespace HelpMe.Models;

/// <summary>Selects confirmation or direct execution through the shared authorization gate.</summary>
public enum CommandExecutionMode
{
    Confirm,
    Direct
}

/// <summary>Classifies the local risk assessment used to gate command execution.</summary>
public enum CommandRiskLevel
{
    Unknown,
    Low,
    Medium,
    High,
    Critical
}

/// <summary>Combines deterministic risk scoring with optional advisory AI review.</summary>
public sealed record CommandRiskAssessment(
    int Score,
    CommandRiskLevel Level,
    string DescriptionMarkdown,
    bool UsedAi,
    string? Advisory)
{

    #region Properties

    /// <summary>Explains the command's purpose and arguments separately from its short risk summary.</summary>
    public string? ExplanationMarkdown { get; init; }

    public bool CanRunDirect => UsedAi && Score is >= 0 and < 60
        && Level is CommandRiskLevel.Low or CommandRiskLevel.Medium;

    public CommandShell Shell { get; init; } = CommandShell.PowerShell;

    /// <summary>Binds local execution to the directory shown during review.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string WorkingDirectory { get; init; } = Environment.CurrentDirectory;

    #endregion

}

/// <summary>Describes a locally reviewed command that may be executed in the selected mode.</summary>
public sealed class ApprovedCommand
{

    #region Initialization

    /// <summary>Creates the execution capability after the workflow completes the selected authorization gate.</summary>
    private ApprovedCommand(string text, CommandRiskAssessment assessment, bool liveInput)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentNullException.ThrowIfNull(assessment);
        if (assessment.Shell is not (CommandShell.PowerShell or CommandShell.Bash))
            throw new ArgumentException("Approval requires a concrete shell.", nameof(assessment));
        Text = text;
        Assessment = assessment;
        if (liveInput) StandardInput = System.Threading.Channels.Channel.CreateBounded<string>(4);
        ApprovedAt = DateTimeOffset.UtcNow;
        AuthorizationId = Guid.NewGuid().ToString("N");
    }

    #endregion

    #region Properties

    public string Text { get; }

    public CommandRiskAssessment Assessment { get; }

    public CommandShell Shell => Assessment.Shell;

    public DateTimeOffset ApprovedAt { get; }

    internal string AuthorizationId { get; }

    internal System.Threading.Channels.Channel<string>? StandardInput { get; }

    #endregion

    #region Methods

    /// <summary>Creates the short-lived capability after confirmation or an explicitly requested direct countdown.</summary>
    internal static ApprovedCommand Create(string text, CommandRiskAssessment assessment, bool liveInput = false) =>
        new(text, assessment, liveInput);

    #endregion

}

/// <summary>Captures command output, termination status, timing, and truncation flags.</summary>
public sealed record CommandExecutionResult(
    string Command,
    int? ExitCode,
    string StandardOutput,
    string StandardError,
    bool TimedOut,
    bool OutputTruncated,
    long ElapsedMilliseconds)
{

    #region Properties

    public bool Cancelled { get; init; }

    /// <summary>Classifies the observed process outcome independently of a request to stop it.</summary>
    public CommandRunState State => Cancelled ? CommandRunState.Interrupted
        : ExitCode == 0 && !TimedOut ? CommandRunState.Completed : CommandRunState.Failed;

    public bool OutputWasStreamed { get; init; }

    public CommandShell Shell { get; init; } = CommandShell.PowerShell;

    #endregion

}

/// <summary>Pairs the bounded AI message with its redacted execution result for local evidence checks.</summary>
public sealed record CommandFollowUp(string Text, CommandExecutionResult Result)
{
    /// <summary>Retains an exact retry draft only in local session memory.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public FailedCommand? Failure { get; init; }

    /// <summary>Returns control to the user after a terminal handoff instead of chaining suggestions.</summary>
    public bool AwaitingTerminal { get; init; }
}

/// <summary>Binds a local retry draft to the interpreter and directory used by the failed attempt.</summary>
public sealed record FailedCommand(
    [property: System.Text.Json.Serialization.JsonIgnore] string Command,
    CommandShell Shell,
    [property: System.Text.Json.Serialization.JsonIgnore] string WorkingDirectory);

/// <summary>Distinguishes a running process, a pending stop and the process's observed outcome.</summary>
public enum CommandRunState { Running, StopRequested, Completed, Failed, Interrupted }

/// <summary>Describes one styled segment of streamed terminal output.</summary>
public sealed record CommandOutputSpan(string Text, int Foreground, bool Bold);

/// <summary>Carries streamed output segments and their error-stream and line-completion flags.</summary>
public sealed record CommandOutputUpdate(IReadOnlyList<CommandOutputSpan> Spans, bool IsError, bool CompleteLine);
