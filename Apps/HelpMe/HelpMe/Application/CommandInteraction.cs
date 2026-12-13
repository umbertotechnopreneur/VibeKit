// SPDX-License-Identifier: MIT

using System.Threading.Channels;
using HelpMe.Models;

namespace HelpMe.Application;

/// <summary>Identifies the action selected for the currently displayed command review.</summary>
public enum CommandReviewAction { Cancel, Execute, Edit, Explain, Terminal, RequestManual, InsertDraft, Back }

/// <summary>Describes the decisions available for a reviewed command in interactive chat.</summary>
public sealed record ChatCommandReview(bool AutomaticBlocked, bool CanInsertDraft, bool ConfirmOnce, CommandPage? Page);

/// <summary>Identifies the displayed suggestion without granting approval to any other item.</summary>
public sealed record CommandPage(string Label, int Index, int Count);

/// <summary>Limits one-shot confirmation and draft insertion to a single chat command.</summary>
public sealed record ChatCommandRequest(Action<string>? StageDraft, bool ConfirmOnce = false, CommandPage? Page = null)
{
    public bool ReturnToPicker { get; internal set; }
    public CommandFailureAction Recovery { get; internal set; } = CommandFailureAction.Analyze;
}

/// <summary>Describes the local choice after a failed command. Retries still need fresh authorization.</summary>
public enum CommandFailureAction { Analyze, Dismiss, Retry, Edit, Draft }

/// <summary>Returns a decision made by an interactive client for the current review.</summary>
public readonly record struct CommandReviewDecision(CommandReviewAction Action, string? EditedCommand = null)
{
    public bool LiveInput { get; init; }
    public bool ConfirmRevision { get; init; }
}

/// <summary>Describes why command interaction could not continue.</summary>
public enum CommandInteractionNotice { Cancelled, DirectBlocked, DirectReviewRequired, SummaryUnavailable, InvalidInput }

/// <summary>Provides presentation and input for command review without granting execution authority.</summary>
public interface ICommandInteraction
{
    /// <summary>Presents pending review while invoking and awaiting the supplied operation once.</summary>
    Task WaitForReviewAsync(string command, Func<CancellationToken, Task> review, CancellationToken cancellationToken);

    /// <summary>Presents the exact command and its assessment to the user.</summary>
    void RenderPreview(string command, CommandRiskAssessment assessment);

    /// <summary>Obtains a decision for the current review using confirmation or the cancellable direct countdown.</summary>
    Task<CommandReviewDecision> AuthorizeAsync(CommandExecutionMode executionMode, CancellationToken cancellationToken,
        int? editLimit = null, ChatCommandReview? chat = null);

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

    /// <summary>Offers local actions for a failed command before submitting its evidence for analysis.</summary>
    CommandFailureAction ReviewFailure(CommandExecutionResult result, bool canStage, CancellationToken cancellationToken);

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
