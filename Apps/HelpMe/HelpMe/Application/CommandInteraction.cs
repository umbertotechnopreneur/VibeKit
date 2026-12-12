// SPDX-License-Identifier: MIT

using System.Threading.Channels;
using HelpMe.Models;

namespace HelpMe.Application;

/// <summary>Identifies the action selected for the currently displayed command review.</summary>
public enum CommandReviewAction { Cancel, Execute, Edit, Explain, Terminal }

/// <summary>Returns a decision made by an interactive client for the current review.</summary>
public readonly record struct CommandReviewDecision(CommandReviewAction Action, string? EditedCommand = null)
{
    public bool LiveInput { get; init; }
    public bool ConfirmRevision { get; init; }
}

/// <summary>Describes why command interaction could not continue.</summary>
public enum CommandInteractionNotice { Cancelled, DirectBlocked, DirectReviewRequired, SummaryUnavailable }

/// <summary>Provides presentation and input for command review without granting execution authority.</summary>
public interface ICommandInteraction
{
    /// <summary>Presents pending review while invoking and awaiting the supplied operation once.</summary>
    Task WaitForReviewAsync(string command, Func<CancellationToken, Task> review, CancellationToken cancellationToken);

    /// <summary>Presents the exact command and its assessment to the user.</summary>
    void RenderPreview(string command, CommandRiskAssessment assessment);

    /// <summary>Obtains a decision for the current review using confirmation or the cancellable direct countdown.</summary>
    Task<CommandReviewDecision> AuthorizeAsync(CommandExecutionMode executionMode, CancellationToken cancellationToken, int? editLimit = null);

    /// <summary>Presents the explanation and returns whether the user chose to resume review.</summary>
    Task<bool> ShowExplanationAsync(CommandRiskAssessment assessment, CancellationToken cancellationToken);

    /// <summary>Presents a command review or execution notice.</summary>
    Task ShowNoticeAsync(CommandInteractionNotice notice, CancellationToken cancellationToken = default);

    /// <summary>Offers use of a separate terminal without running the command.</summary>
    Task OfferTerminalAsync(string command, CommandShell shell, string directory, CancellationToken cancellationToken);

    /// <summary>Opens a local output session with optional explicit input forwarding.</summary>
    ICommandOutputSession BeginExecution(TimeSpan silenceNoticeInterval, ChannelWriter<string>? input = null);

    /// <summary>Closes presentation for the current interaction. Repeated calls have no effect.</summary>
    void EndInteraction();

    /// <summary>Presents the bounded local command result.</summary>
    void RenderExecutionResult(CommandExecutionResult result);
}

/// <summary>Receives live output from one authorized execution.</summary>
public interface ICommandOutputSession : IDisposable
{
    CancellationToken StopToken { get; }
    bool InputWasSent { get; }
    bool RetainsStreamedOutput { get; }

    /// <summary>Presents a normalized output update.</summary>
    void Write(CommandOutputUpdate update);

    /// <summary>Completes live reporting with the observed process result.</summary>
    void Complete(CommandExecutionResult result);
}
