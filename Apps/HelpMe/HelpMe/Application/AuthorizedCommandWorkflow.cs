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

using HelpMe.Models;
using HelpMe.Services;
using HelpMe.Views;

namespace HelpMe.Application;

/// <summary>Reviews commands locally and coordinates approved execution and result analysis.</summary>
public interface IAuthorizedCommandWorkflow
{

    #region Methods

    /// <summary>Reviews a command and returns its bounded result after authorized execution.</summary>
    Task<CommandExecutionResult?> RunForResultAsync(
        string sessionId,
        string command,
        AppSettings settings,
        CancellationToken cancellationToken,
        CommandExecutionMode executionMode = CommandExecutionMode.Confirm);

    /// <summary>Reviews and executes a command, then prepares redacted evidence for AI follow-up.</summary>
    Task<CommandFollowUp?> RunAsync(
        string sessionId,
        string command,
        AppSettings settings,
        CancellationToken cancellationToken,
        CommandExecutionMode executionMode = CommandExecutionMode.Confirm);

    #endregion

}

/// <summary>Coordinates risk assessment, authorization, execution, and output review for local commands.</summary>
public sealed class AuthorizedCommandWorkflow : IAuthorizedCommandWorkflow
{

    #region Fields

    private readonly ICommandRiskAssessmentService _riskAssessment;
    private readonly ICommandExecutionService _commandExecution;
    private readonly IActivityAuditService _audit;
    private readonly ISensitiveDataRedactor _redactor;
    private readonly ICommandAuthorizationView _commandView;
    private readonly IConsoleShellView _shell;
    private readonly ILocalizationService _text;
    private readonly IPromptCatalogService _prompts;

    #endregion

    #region Initialization

    /// <summary>Creates the command workflow that preserves assessment, authorization, execution, and redaction boundaries.</summary>
    public AuthorizedCommandWorkflow(
        ICommandRiskAssessmentService riskAssessment,
        ICommandExecutionService commandExecution,
        IActivityAuditService audit,
        ISensitiveDataRedactor redactor,
        ICommandAuthorizationView commandView,
        IConsoleShellView shell,
        ILocalizationService text,
        IPromptCatalogService prompts)
    {
        _riskAssessment = riskAssessment ?? throw new ArgumentNullException(nameof(riskAssessment));
        _commandExecution = commandExecution ?? throw new ArgumentNullException(nameof(commandExecution));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _redactor = redactor ?? throw new ArgumentNullException(nameof(redactor));
        _commandView = commandView ?? throw new ArgumentNullException(nameof(commandView));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
    }

    #endregion

    #region Methods

    /// <summary>Assesses, previews, authorizes, executes, audits, and prepares bounded command output for the next AI turn.</summary>
    public async Task<CommandFollowUp?> RunAsync(
        string sessionId,
        string command,
        AppSettings settings,
        CancellationToken cancellationToken,
        CommandExecutionMode executionMode = CommandExecutionMode.Confirm)
    {
        var prompt = await _prompts.GetAsync("command-result", cancellationToken).ConfigureAwait(false);
        var result = await ReviewAndRunAsync(sessionId, command, settings, cancellationToken, executionMode, allowEdit: true).ConfigureAwait(false);

        return result is null ? null : CreateFollowUp(result.Evidence, settings, prompt.ResolveText(_text.Language)) with
        {
            Failure = result.Failure,
            AwaitingTerminal = result.HandedOff
        };
    }

    /// <summary>Shares execution gates, renders the local result, and returns bounded redacted evidence for downstream consumers.</summary>
    public async Task<CommandExecutionResult?> RunForResultAsync(
        string sessionId,
        string command,
        AppSettings settings,
        CancellationToken cancellationToken,
        CommandExecutionMode executionMode = CommandExecutionMode.Confirm) =>
        (await ReviewAndRunAsync(sessionId, command, settings, cancellationToken, executionMode, allowEdit: false).ConfigureAwait(false))?.Evidence;

    /// <summary>Executes only the final approved preview. File, plan and validation callers bind their exact commands.</summary>
    private async Task<ReviewedResult?> ReviewAndRunAsync(
        string sessionId, string command, AppSettings settings, CancellationToken cancellationToken,
        CommandExecutionMode executionMode, bool allowEdit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(settings);

        if (!Enum.IsDefined(executionMode))
        {
            throw new ArgumentOutOfRangeException(nameof(executionMode));
        }

        cancellationToken.ThrowIfCancellationRequested();
        CommandExecutionResult result;
        ApprovedCommand? approved;
        try
        {
            approved = await ReviewCommandAsync(sessionId, command, settings, executionMode, allowEdit, cancellationToken).ConfigureAwait(false);
            if (approved is null) return null;
            if (allowEdit && InteractiveCommand.NeedsTerminal(approved.Text))
            {
                _commandView.OfferTerminal(approved.Text, approved.Shell, approved.Assessment.WorkingDirectory);
                return null;
            }

            using var output = _commandView.BeginExecution(TimeSpan.FromSeconds(settings.CommandTimeoutSeconds));
            // Foreground commands remain visible and interruptible, including long or silent transfers.
            result = await _commandExecution.ExecuteAsync(approved, Timeout.InfiniteTimeSpan,
                cancellationToken, output.Write, output.StopToken).ConfigureAwait(false);
            output.Complete(result);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A process-wide interrupt has no command_output result. Record the attempt independently of shutdown.
            using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                await _audit.AppendSessionEventAsync(sessionId, "command_interrupted", new { executionMode }, closing.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                _shell.RenderWarning(_text.Text("Chat.SessionSummaryUnavailable"));
            }
            throw;
        }
        _commandView.RenderExecutionResult(result);
        var prepared = PrepareResult(result, settings.MaxCommandOutputCharacters);
        await _audit.AppendSessionEventAsync(
            sessionId,
            "command_output",
            new
            {
                prepared.Command,
                prepared.Shell,
                prepared.ExitCode,
                standardOutput = prepared.StandardOutput,
                standardError = prepared.StandardError,
                prepared.TimedOut,
                prepared.Cancelled,
                prepared.OutputTruncated,
                prepared.ElapsedMilliseconds
            },
            CancellationToken.None).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        // Interrupting a command returns control to the user instead of continuing an automatic AI chain.
        if (prepared.State == CommandRunState.Interrupted) return null;
        var failure = allowEdit && prepared.State == CommandRunState.Failed
            ? new FailedCommand(approved.Text, approved.Shell, approved.Assessment.WorkingDirectory) : null;
        var handoff = failure is not null && InteractiveCommand.RequestedTerminal(prepared);
        if (handoff) _commandView.OfferTerminal(approved.Text, approved.Shell, approved.Assessment.WorkingDirectory);
        return new ReviewedResult(prepared, failure, handoff);
    }

    #endregion

    #region Implementation

    /// <summary>Holds provider-safe evidence separately from the optional local retry draft.</summary>
    private sealed record ReviewedResult(CommandExecutionResult Evidence, FailedCommand? Failure, bool HandedOff);

    /// <summary>Reviews every revision from scratch and issues approval only for the currently displayed text.</summary>
    private async Task<ApprovedCommand?> ReviewCommandAsync(string sessionId, string command, AppSettings settings,
        CommandExecutionMode executionMode, bool allowEdit, CancellationToken cancellationToken)
    {
        CommandRiskAssessment? explained = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            settings = settings with { CommandShell = CommandShellResolver.Require(settings.CommandShell, _text.Language) };
            var assessment = explained ?? await _riskAssessment.AssessAsync(
                sessionId,
                command,
                executionMode == CommandExecutionMode.Direct || settings.ReviewCommandsWithAi,
                settings,
                _text.Language,
                cancellationToken).ConfigureAwait(false);
            assessment = assessment with { WorkingDirectory = settings.WorkingDirectory };
            if (assessment.Shell != settings.CommandShell)
                throw new InvalidOperationException("The reviewed shell differs from the selected shell.");
            await _audit.AppendSessionEventAsync(
                sessionId,
                "command_preview",
                new { command, shell = assessment.Shell, assessment, executionMode },
                cancellationToken).ConfigureAwait(false);
            _commandView.RenderPreview(command, assessment);

            if (executionMode == CommandExecutionMode.Direct && !assessment.CanRunDirect)
            {
                _shell.RenderWarning(_text.Text(assessment.UsedAi ? "Direct.Blocked" : "Direct.ReviewRequired"));
                await _audit.RecordAsync("command_authorization", "blocked", sessionId,
                    new { command, assessment.Shell, assessment.Score, assessment.Level, executionMode }, cancellationToken).ConfigureAwait(false);

                return null;
            }

            var limit = allowEdit ? Math.Max(command.Length, settings.MaxMessageCharacters) : (int?)null;
            CommandReviewDecision decision;
            try
            {
                decision = await _commandView.AuthorizeAsync(executionMode, cancellationToken, limit).ConfigureAwait(false);
                if (decision.Action == CommandReviewAction.Explain)
                {
                    explained ??= assessment.UsedAi ? assessment : await _riskAssessment.AssessAsync(
                        sessionId, command, true, settings, _text.Language, cancellationToken).ConfigureAwait(false);
                    if (explained.Shell != settings.CommandShell)
                        throw new InvalidOperationException("The explanation used a different shell.");
                    if (_commandView.ShowExplanation(explained)) continue;
                    decision = new(CommandReviewAction.Cancel);
                }
            }
            catch (InteractiveFlowCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _shell.RenderWarning(_text.Text("Command.Cancelled"));
                decision = new(CommandReviewAction.Cancel);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (decision.Action == CommandReviewAction.Terminal && allowEdit)
            {
                _commandView.OfferTerminal(command, assessment.Shell, settings.WorkingDirectory);
                await _audit.RecordAsync("command_authorization", "terminal", sessionId,
                    new { assessment.Shell, executionMode }, cancellationToken).ConfigureAwait(false);
                return null;
            }

            if (decision.Action == CommandReviewAction.Edit)
            {
                var edited = decision.EditedCommand;
                if (limit is not { } maximum || string.IsNullOrWhiteSpace(edited) || edited.Length > maximum)
                    throw new InvalidOperationException("Invalid command revision.");
                await _audit.RecordAsync("command_authorization", "revised", sessionId,
                    new { assessment.Shell, assessment.Score, executionMode }, cancellationToken).ConfigureAwait(false);
                explained = null;
                command = edited;
                continue;
            }

            if (decision.Action != CommandReviewAction.Execute)
            {
                await _audit.RecordAsync(
                    "command_authorization",
                    "denied",
                    sessionId,
                    new { command, assessment.Shell, assessment.Score, executionMode },
                    cancellationToken).ConfigureAwait(false);

                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            await _audit.RecordAsync(
                "command_authorization",
                "approved",
                sessionId,
                new { command, assessment.Shell, assessment.Score, executionMode },
                cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return ApprovedCommand.Create(command, assessment);
        }
    }

    /// <summary>Prepares evidence once after local rendering so audit and follow-up share identical privacy and size boundaries.</summary>
    private CommandExecutionResult PrepareResult(CommandExecutionResult result, int streamLimit)
    {
        var output = _redactor.Redact(result.StandardOutput);
        var error = _redactor.Redact(result.StandardError);

        // Redaction can change text length; apply the transmission limit to the redacted evidence.
        var outputExceedsLimit = output.Length > streamLimit;
        var errorExceedsLimit = error.Length > streamLimit;

        return result with
        {
            Command = _redactor.Redact(result.Command),
            StandardOutput = Limit(output, streamLimit),
            StandardError = Limit(error, streamLimit),
            OutputTruncated = result.OutputTruncated || outputExceedsLimit || errorExceedsLimit
        };
    }

    /// <summary>Formats already prepared evidence with the versioned localized result-analysis prompt.</summary>
    private static CommandFollowUp CreateFollowUp(CommandExecutionResult result, AppSettings settings, string template)
    {
        var followUp = FormatResult(result, template);
        if (followUp.Length > settings.MaxMessageCharacters && !result.OutputTruncated)
        {
            // The combined message can exceed its budget even when each captured stream fits.
            result = result with { OutputTruncated = true };
            followUp = FormatResult(result, template);
        }

        return new CommandFollowUp(Limit(followUp, settings.MaxMessageCharacters), result);
    }

    /// <summary>Formats local evidence using the actual approved interpreter and its capture status.</summary>
    private static string FormatResult(CommandExecutionResult result, string template) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, template, result.Command,
            result.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null",
            result.StandardOutput, result.StandardError, result.TimedOut, result.OutputTruncated, result.Shell);

    /// <summary>Limits output retained and transmitted after an authorized command.</summary>
    /// <param name="value">Already-redacted text.</param>
    /// <param name="maximumCharacters">The final character budget.</param>
    private static string Limit(string value, int maximumCharacters) => CommandOutputExcerpt.Limit(value, maximumCharacters);

    #endregion

}
