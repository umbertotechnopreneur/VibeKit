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


using System.Text.Json;
using HelpMe.Application;
using HelpMe.Models;
using HelpMe.Services;
using HelpMe.Views;

namespace HelpMe.Tests;

/// <summary>Verifies authorized command workflow behavior.</summary>
public sealed class AuthorizedCommandWorkflowTests
{

    #region Methods

    /// <summary>Verifies both approval modes produce the same session counts after execution, refusal, or interruption.</summary>
    [Theory]
    [InlineData(CommandExecutionMode.Confirm)]
    [InlineData(CommandExecutionMode.Direct)]
    public async Task RunAsync_RecordsActualCommandOutcomesInBothModes(CommandExecutionMode mode)
    {
        using var persistence = new RegressionFixture();
        await persistence.Database.InitializeAsync(default);
        const string session = "command-summary";
        const string command = "Get-Location";
        await persistence.Audit.StartSessionAsync(session, "chat", AppSettings.Default, null, default);
        var stopped = new CommandExecutionResult(command, null, "", "", false, false, 25) { Cancelled = true };
        var finished = new WorkflowFixture(true, audit: persistence.Audit);
        var denied = new WorkflowFixture(false, audit: persistence.Audit);
        var interrupted = new WorkflowFixture(true, stopped, audit: persistence.Audit);
        foreach (var fixture in new[] { finished, denied, interrupted })
        {
            fixture.RiskAssessment.AssessCommand = _ => new CommandRiskAssessment(10, CommandRiskLevel.Low,
                "Read-only query.", UsedAi: true, Advisory: null);
            await fixture.Workflow.RunAsync(session, command, AppSettings.Default, default, mode);
        }
        Assert.Equal(new SessionCommandCounts(1, 2), await persistence.Database.GetSessionCommandCountsAsync(session, default));
    }

    /// <summary>Stops an explained command at the next review when the user cancels the countdown.</summary>
    [Fact]
    public async Task OfflineScenario_ExplainThenCancel_NeverExecutes()
    {
        var fixture = new WorkflowFixture(false);
        fixture.RiskAssessment.AssessCommand = _ => new(15, CommandRiskLevel.Low, "Lists changes in short form.", true, null);
        fixture.CommandView.Decisions.Enqueue(new(CommandReviewAction.Explain));
        fixture.CommandView.Decisions.Enqueue(new(CommandReviewAction.Cancel));

        Assert.Null(await fixture.Workflow.RunAsync("explain", "git status -s", AppSettings.Default, default, CommandExecutionMode.Direct));

        Assert.Single(fixture.RiskAssessment.Commands);
        Assert.Equal(0, fixture.Execution.CallCount);
        Assert.Equal(2, fixture.Audit.Calls.Count(call => call == "event:command_preview"));
        Assert.Contains("activity:command_authorization:denied", fixture.Audit.Calls);
    }

    /// <summary>Offers the user's terminal for editors and credential prompts without counting unseen manual work.</summary>
    [Theory]
    [InlineData("git commit", "", 0)]
    [InlineData("git commit --amend", "", 0)]
    [InlineData("git add --patch", "", 0)]
    [InlineData("git push", "fatal: could not read Username for repository: terminal prompts disabled", 1)]
    [InlineData("git push", "non-fast-forward", 1)]
    public async Task OfflineScenario_TerminalHandoff_ObservesOnlyItsOwnProcess(string command, string error, int executions)
    {
        var result = new CommandExecutionResult(command, 1, "", error, false, false, 10);
        var fixture = new WorkflowFixture(true, result);

        var followUp = await fixture.Workflow.RunAsync("terminal", command, AppSettings.Default, default);

        Assert.Equal(executions, fixture.Execution.CallCount);
        var needsTerminal = error != "non-fast-forward";
        Assert.Equal(needsTerminal ? 1 : 0, fixture.CommandView.Handoffs);
        if (executions == 0) Assert.Null(followUp);
        else
        {
            Assert.NotNull(followUp);
            Assert.Equal(needsTerminal, followUp.AwaitingTerminal);
            Assert.Equal(command, followUp.Failure?.Command);
            Assert.Contains(error, followUp.Text);
            Assert.DoesNotContain("Failure", JsonSerializer.Serialize(followUp));
        }
    }

    /// <summary>A blocked direct command cannot reach the terminal handoff even when its program is interactive.</summary>
    [Fact]
    public async Task OfflineScenario_BlockedCommand_CannotOpenHandoff()
    {
        var fixture = new WorkflowFixture(true);
        fixture.RiskAssessment.AssessCommand = _ => new(80, CommandRiskLevel.High, "Requires review.", true, null);
        Assert.Null(await fixture.Workflow.RunAsync("blocked", "git commit", AppSettings.Default, default, CommandExecutionMode.Direct));
        Assert.Equal(0, fixture.CommandView.Handoffs);
        Assert.Equal(0, fixture.Execution.CallCount);
    }

    /// <summary>A user interruption renders the partial result and prevents an automatic AI follow-up.</summary>
    [Fact]
    public async Task RunAsync_InterruptedCommand_ReturnsToUser()
    {
        var result = new CommandExecutionResult("Get-Location", null, "partial", "", false, true, 25)
        {
            Cancelled = true,
            OutputWasStreamed = true
        };
        var fixture = new WorkflowFixture(true, result);
        Assert.Null(await fixture.Workflow.RunAsync("stopped", "Get-Location", AppSettings.Default, default));
        Assert.Same(result, fixture.CommandView.RenderedResult);
        Assert.Contains("event:command_output", fixture.Audit.Calls);
    }

    /// <summary>Keeps input and any echoed text local while rendering both command streams.</summary>
    [Fact]
    public async Task RunAsync_CommandWithStandardInput_KeepsEchoOutOfAuditAndFollowUp()
    {
        const string command = "Read-ExampleInput";
        const string input = "first line\nsecond line\n";
        var result = new CommandExecutionResult(command, 0, input, input, false, false, 25);
        var fixture = new WorkflowFixture(true, result);
        fixture.CommandView.Decisions.Enqueue(new(CommandReviewAction.Execute) { LiveInput = true });

        Assert.Null(await fixture.Workflow.RunAsync("command-input", command, AppSettings.Default, default));
        Assert.True(fixture.Execution.HasLiveInput);
        Assert.Same(result, fixture.CommandView.RenderedResult);
        Assert.Contains("event:command_completed", fixture.Audit.Calls);
        Assert.DoesNotContain("event:command_output", fixture.Audit.Calls);
    }

    /// <summary>Keeps the dialog open during execution, then restores both local streams to chat before the next prompt.</summary>
    [Fact]
    public async Task RunAsync_ExecutesInExistingPopup_ClosesBeforeRenderingLocalOutput()
    {
        const string command = "Read-ExampleInput";
        var result = new CommandExecutionResult(command, 0, "reply received", "diagnostic", false, false, 25)
        {
            OutputWasStreamed = true
        };
        var fixture = new WorkflowFixture(true, result);
        fixture.CommandView.IsPopupOpen = true;
        fixture.CommandView.Decisions.Enqueue(new(CommandReviewAction.Execute) { LiveInput = true });

        Assert.Null(await fixture.Workflow.RunAsync("popup-input", command, AppSettings.Default, default));

        Assert.True(fixture.CommandView.PopupOpenAtExecution);
        Assert.False(fixture.CommandView.PopupOpenAtResult);
        var rendered = Assert.IsType<CommandExecutionResult>(fixture.CommandView.RenderedResult);
        Assert.False(rendered.OutputWasStreamed);
        Assert.Equal(result.StandardOutput, rendered.StandardOutput);
        Assert.Equal(result.StandardError, rendered.StandardError);
        Assert.DoesNotContain("event:command_output", fixture.Audit.Calls);
    }

    /// <summary>Retains final diagnostics after applying the smaller provider evidence budget.</summary>
    [Fact]
    public async Task RunForResultAsync_LargeOutput_KeepsFinalDiagnostics()
    {
        var result = new CommandExecutionResult("Get-Location", 1,
            "START\n" + new string('x', 40_000) + "\nFINAL detail", "failure", false, false, 25);
        var fixture = new WorkflowFixture(true, result);
        var prepared = await fixture.Workflow.RunForResultAsync("large", "Get-Location",
            AppSettings.Default with { MaxCommandOutputCharacters = 1000 }, default);
        Assert.NotNull(prepared);
        Assert.StartsWith("START", prepared.StandardOutput);
        Assert.EndsWith("FINAL detail", prepared.StandardOutput);
        Assert.True(prepared.StandardOutput.Length <= 1000);
    }
    /// <summary>Returns exactly the same sanitized streams as the audit while leaving the local command and result intact.</summary>
    [Fact]
    public async Task RunForResultAsync_PreparesEvidenceOnceWithoutChangingLocalPreview()
    {
        using var persistence = new RegressionFixture();
        await persistence.Database.InitializeAsync(default);
        await persistence.Audit.StartSessionAsync("prepared-output", "test", AppSettings.Default, null, default);
        const string command = "Write-Output 'password=synthetic-preview'";
        var raw = new CommandExecutionResult(command, 0, "password=synthetic-output " + new string('x', 200),
            "safe error", false, false, 5);
        var fixture = new WorkflowFixture(true, raw, audit: persistence.Audit);

        var prepared = await fixture.Workflow.RunForResultAsync("prepared-output", command,
            AppSettings.Default with { MaxCommandOutputCharacters = 80 }, default);

        Assert.NotNull(prepared);
        Assert.Equal(command, fixture.CommandView.PreviewedCommand);
        Assert.Same(raw, fixture.CommandView.RenderedResult);
        Assert.DoesNotContain("synthetic-", prepared.Command);
        Assert.DoesNotContain("synthetic-", prepared.StandardOutput);
        Assert.True(prepared.OutputTruncated);
        Assert.Equal(80, prepared.StandardOutput.Length);
        using var stored = JsonDocument.Parse(Assert.IsType<string>(await persistence.ScalarAsync(
            "SELECT payload_json FROM ai_session_events WHERE event_type = 'command_output';")));
        Assert.Equal(prepared.Command, stored.RootElement.GetProperty("Command").GetString());
        Assert.Equal(prepared.StandardOutput, stored.RootElement.GetProperty("standardOutput").GetString());
        Assert.Equal(prepared.StandardError, stored.RootElement.GetProperty("standardError").GetString());
        Assert.True(stored.RootElement.GetProperty("OutputTruncated").GetBoolean());
    }

    /// <summary>Loads every localized follow-up template and preserves literal braces in untrusted output values.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("it")]
    [InlineData("fr")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("vi")]
    public async Task ResultPrompt_AllLanguages_FormatLiteralEvidence(string language)
    {
        var prompt = await RegressionFixture.CreatePackagedPrompts().GetAsync("command-result", default);
        const string evidence = "literal {0} and {\"safe\":true}";
        var formatted = string.Format(System.Globalization.CultureInfo.InvariantCulture, prompt.ResolveText(language),
            "pwd", 0, evidence, "stderr", false, true, CommandShell.Bash);
        Assert.Contains(evidence, formatted);
        Assert.Contains("pwd", formatted);
        Assert.Contains("Bash", formatted);
        Assert.Contains("stderr", formatted);
        Assert.Contains("False", formatted);
        Assert.Contains("True", formatted);
    }

    /// <summary>Verifies reviewed credential formats are removed from persistence and AI evidence while local previews stay exact.</summary>
    [Theory]
    [InlineData("{\"accessToken\":\"synthetic-output-syntheticSuffixSentinel\",\"safe\":\"keep\",\"inputTokens\":23}", "{\"Credentials\":{\"SecretAccessKey\":\"synthetic-error-syntheticSuffixSentinel\",\"SessionToken\":\"synthetic-session-syntheticSuffixSentinel\"},\"safe\":\"error-keep\"}")]
    [InlineData("PASSWORD='synthetic-output''syntheticSuffixSentinel'; safe=keep", "PASSWORD='synthetic-error''syntheticSuffixSentinel'; safe=error-keep")]
    [InlineData("PASSWORD=\"synthetic-output`\"syntheticSuffixSentinel\"; safe=keep", "PASSWORD=\"synthetic-error`\"syntheticSuffixSentinel\"; safe=error-keep")]
    [InlineData("safe=keep; PASSWORD=\"synthetic-output head syntheticSuffixSentinel", "safe=error-keep; PASSWORD='synthetic-error head syntheticSuffixSentinel")]
    public async Task RunAsync_ReviewedCredentialFormats_PreservesLocalPreviewAndRedactsPersistence(string stdout, string stderr)
    {
        using var persistence = new RegressionFixture();
        await persistence.Database.InitializeAsync(default);
        await persistence.Audit.StartSessionAsync("privacy-workflow", "chat", AppSettings.Default, null, default);
        const string command = "$env:PASSWORD='synthetic-command''syntheticSuffixSentinel'; Get-Location";
        var executionResult = new CommandExecutionResult(command, 0, stdout, stderr, false, false, 5);
        var fixture = new WorkflowFixture(authorized: true, executionResult, audit: persistence.Audit);

        var followUp = await fixture.Workflow.RunAsync("privacy-workflow", command, AppSettings.Default, default);

        Assert.NotNull(followUp);
        Assert.Equal(command, fixture.CommandView.PreviewedCommand);
        Assert.Equal(command, fixture.Execution.ExecutedCommand);
        Assert.Same(executionResult, fixture.CommandView.RenderedResult);
        Assert.DoesNotContain("synthetic-", followUp.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-", followUp.Result.Command, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-", followUp.Result.StandardOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-", followUp.Result.StandardError, StringComparison.Ordinal);
        Assert.DoesNotContain("syntheticSuffixSentinel", followUp.Text, StringComparison.Ordinal);
        Assert.Contains("keep", ExtractSection(followUp.Text, "Standard output:", "Standard error:"), StringComparison.Ordinal);
        Assert.Contains("error-keep", ExtractSection(followUp.Text, "Standard error:", "If this result answers"), StringComparison.Ordinal);

        foreach (var eventType in new[] { "command_preview", "command_output" })
        {
            var stored = Assert.IsType<string>(await persistence.ScalarAsync(
                "SELECT payload_json FROM ai_session_events WHERE event_type = $type;", ("$type", eventType)));
            Assert.DoesNotContain("synthetic-", stored, StringComparison.Ordinal);
            Assert.DoesNotContain("syntheticSuffixSentinel", stored, StringComparison.Ordinal);
            using var payload = JsonDocument.Parse(stored);
            if (eventType == "command_output")
            {
                var storedOutput = payload.RootElement.GetProperty("standardOutput").GetString()!;
                var storedError = payload.RootElement.GetProperty("standardError").GetString()!;
                Assert.Contains("keep", storedOutput, StringComparison.Ordinal);
                Assert.Contains("error-keep", storedError, StringComparison.Ordinal);
                Assert.Equal(0, payload.RootElement.GetProperty("ExitCode").GetInt32());
                Assert.Equal(5, payload.RootElement.GetProperty("ElapsedMilliseconds").GetInt64());
                if (stdout.StartsWith('{'))
                {
                    using var outputJson = JsonDocument.Parse(storedOutput);
                    using var errorJson = JsonDocument.Parse(storedError);
                    Assert.Equal(23, outputJson.RootElement.GetProperty("inputTokens").GetInt32());
                    Assert.Equal("keep", outputJson.RootElement.GetProperty("safe").GetString());
                    Assert.Equal("error-keep", errorJson.RootElement.GetProperty("safe").GetString());
                }
            }
        }

        var authorization = Assert.IsType<string>(await persistence.ScalarAsync("SELECT payload_json FROM activity_audit;"));
        Assert.DoesNotContain("synthetic-", authorization, StringComparison.Ordinal);
        Assert.DoesNotContain("syntheticSuffixSentinel", authorization, StringComparison.Ordinal);
        using var authorizationJson = JsonDocument.Parse(authorization);
        Assert.Equal(15, authorizationJson.RootElement.GetProperty("Score").GetInt32());
    }

    /// <summary>Verifies JSON credentials in both command streams are removed before the AI follow-up is assembled.</summary>
    [Fact]
    public async Task RunAsync_JsonCredentialsInStreams_RedactsProviderFollowUp()
    {
        var result = new CommandExecutionResult("Get-Location", 0,
            "{\"password\":\"synthetic-output\",\"safe\":\"keep\"}",
            "{\"api_key\":\"synthetic-error\"}", false, false, 5);
        var fixture = new WorkflowFixture(authorized: true, result);

        var followUp = await fixture.Workflow.RunAsync("json-output", "Get-Location", AppSettings.Default, default);

        Assert.NotNull(followUp);
        Assert.DoesNotContain("synthetic-output", followUp.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-error", followUp.Text, StringComparison.Ordinal);
        Assert.Contains("keep", followUp.Text, StringComparison.Ordinal);
        Assert.Equal(2, CountOccurrences(followUp.Text, "[redacted-credential]"));
    }

    /// <summary>Executes only the exact revision after two reviews and a fresh confirmation.</summary>
    [Fact]
    public async Task RunAsync_EditedCommand_RequiresFreshApproval()
    {
        var fixture = new WorkflowFixture(authorized: true);
        fixture.CommandView.Decisions.Enqueue(new(CommandReviewAction.Edit, "Get-Date"));
        var followUp = await fixture.Workflow.RunAsync("edit", "Get-Location", AppSettings.Default, default);
        Assert.NotNull(followUp);
        Assert.Equal("Get-Date", followUp.Result.Command);
        Assert.Contains("Get-Date", followUp.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Get-Location", followUp.Text, StringComparison.Ordinal);
        Assert.Equal(["Get-Location", "Get-Date"], fixture.RiskAssessment.Commands);
        Assert.Equal("Get-Date", fixture.Execution.ExecutedCommand);
        Assert.Equal("Get-Date", fixture.CommandView.PreviewedCommand);
        Assert.Equal(1, fixture.Execution.CallCount);
    }

    /// <summary>A direct countdown for the first command cannot approve a higher-risk revision.</summary>
    [Fact]
    public async Task RunAsync_DirectRevisionBlocked_NeverRunsEitherCommand()
    {
        var fixture = new WorkflowFixture(authorized: true);
        fixture.CommandView.Decisions.Enqueue(new(CommandReviewAction.Edit, "Get-ChildItem") { ConfirmRevision = true });
        fixture.RiskAssessment.AssessCommand = command => command == "Get-Location"
            ? new(10, CommandRiskLevel.Low, "Read", true, null)
            : new(80, CommandRiskLevel.High, "Block", true, null);
        var result = await fixture.Workflow.RunAsync("edit", "Get-Location", AppSettings.Default, default, CommandExecutionMode.Direct);
        Assert.Null(result);
        Assert.Equal(["Get-Location", "Get-ChildItem"], fixture.RiskAssessment.Commands);
        Assert.Equal(0, fixture.Execution.CallCount);
        Assert.Contains("activity:command_authorization:blocked", fixture.Audit.Calls);
    }

    /// <summary>Requires a manual decision for a revised chat command even when the first preview used a countdown.</summary>
    [Fact]
    public async Task RunAsync_DirectPopupRevision_RequiresManualConfirmation()
    {
        var fixture = new WorkflowFixture(authorized: true);
        fixture.RiskAssessment.AssessCommand = _ => new(10, CommandRiskLevel.Low, "Read", true, null);
        fixture.CommandView.Decisions.Enqueue(new(CommandReviewAction.Edit, "Get-Date") { ConfirmRevision = true });
        fixture.CommandView.Decisions.Enqueue(new(CommandReviewAction.Cancel));

        var result = await fixture.Workflow.RunAsync("edit", "Get-Location", AppSettings.Default, default, CommandExecutionMode.Direct);

        Assert.Null(result);
        Assert.Equal(["Get-Location", "Get-Date"], fixture.RiskAssessment.Commands);
        Assert.Equal([CommandExecutionMode.Direct, CommandExecutionMode.Confirm], fixture.CommandView.AuthorizationModes);
        Assert.Equal(0, fixture.Execution.CallCount);
    }

    /// <summary>Verifies that rejecting the exact preview prevents execution and records the denial in order.</summary>
    [Fact]
    public async Task RunAsync_DeniedAuthorization_DoesNotExecuteAndAuditsDenial()
    {
        var fixture = new WorkflowFixture(authorized: false);

        var followUp = await fixture.Workflow.RunAsync(
            "session-denied",
            "Get-Location",
            AppSettings.Default,
            CancellationToken.None);

        Assert.Null(followUp);
        Assert.Equal(0, fixture.Execution.CallCount);
        Assert.Equal(0, fixture.CommandView.RenderCount);
        Assert.Equal(
            ["event:command_preview", "activity:command_authorization:denied"],
            fixture.Audit.Calls);
    }

    /// <summary>Verifies that Escape at the authorization prompt behaves as a denial and never executes the command.</summary>
    [Fact]
    public async Task RunAsync_CancelledAuthorization_DoesNotExecuteAndAuditsDenial()
    {
        var fixture = new WorkflowFixture(authorized: false, cancelAuthorization: true);

        var followUp = await fixture.Workflow.RunAsync(
            "session-cancelled",
            "Get-Location",
            AppSettings.Default,
            CancellationToken.None);

        Assert.Null(followUp);
        Assert.Equal(0, fixture.Execution.CallCount);
        Assert.Equal(0, fixture.CommandView.RenderCount);
        Assert.Equal(1, fixture.Shell.WarningCount);
        Assert.Equal(
            ["event:command_preview", "activity:command_authorization:denied"],
            fixture.Audit.Calls);
    }

    /// <summary>Verifies that one explicit approval yields exactly one execution and the expected audit sequence.</summary>
    [Fact]
    public async Task RunAsync_ApprovedAuthorization_ExecutesOnceAndAuditsInOrder()
    {
        var fixture = new WorkflowFixture(authorized: true);

        var followUp = await fixture.Workflow.RunAsync(
            "session-approved",
            "Get-Location",
            AppSettings.Default,
            CancellationToken.None);

        Assert.NotNull(followUp);
        Assert.Equal(1, fixture.Execution.CallCount);
        Assert.Equal(1, fixture.CommandView.RenderCount);
        Assert.Equal(
            [
                "event:command_preview",
                "activity:command_authorization:approved",
                "event:command_output"
            ],
            fixture.Audit.Calls);
    }

    /// <summary>Verifies that command and stream credentials are redacted before bounded provider follow-up text is returned.</summary>
    [Fact]
    public async Task RunAsync_SensitiveLongOutput_RedactsAndBoundsEachStream()
    {
        var syntheticKey = "sk-" + new string('a', 24);
        var syntheticBearer = new string('b', 24);
        const int streamLimit = 72;
        var command = $"Write-Output {syntheticKey}";
        var result = new CommandExecutionResult(
            command,
            0,
            $"stdout {syntheticKey} {new string('o', 160)}",
            $"Bearer {syntheticBearer} {new string('e', 160)}",
            TimedOut: false,
            OutputTruncated: false,
            ElapsedMilliseconds: 5);
        var fixture = new WorkflowFixture(authorized: true, result);
        var settings = AppSettings.Default with
        {
            MaxCommandOutputCharacters = streamLimit,
            MaxMessageCharacters = 4_096
        };

        var followUp = await fixture.Workflow.RunAsync(
            "session-redacted",
            command,
            settings,
            CancellationToken.None);

        Assert.NotNull(followUp);
        Assert.DoesNotContain(syntheticKey, followUp.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(syntheticBearer, followUp.Text, StringComparison.Ordinal);
        Assert.Contains("[redacted-openai-key]", followUp.Text, StringComparison.Ordinal);
        Assert.Contains("[redacted-bearer-token]", followUp.Text, StringComparison.Ordinal);
        Assert.True(ExtractSection(followUp.Text, "Standard output:", "Standard error:").Length <= streamLimit);
        Assert.True(ExtractSection(followUp.Text, "Standard error:", "If this result answers").Length <= streamLimit);
        Assert.Equal(2, CountOccurrences(followUp.Text, "characters omitted"));
    }

    /// <summary>Verifies that the complete provider follow-up never exceeds the configured message boundary.</summary>
    [Fact]
    public async Task RunAsync_LongFollowUp_RespectsMessageCharacterLimit()
    {
        const int messageLimit = 96;
        var result = new CommandExecutionResult(
            "Get-Location",
            0,
            new string('o', 200),
            string.Empty,
            TimedOut: false,
            OutputTruncated: false,
            ElapsedMilliseconds: 5);
        var fixture = new WorkflowFixture(authorized: true, result);
        var settings = AppSettings.Default with
        {
            MaxCommandOutputCharacters = 500,
            MaxMessageCharacters = messageLimit
        };

        var followUp = await fixture.Workflow.RunAsync(
            "session-bounded",
            "Get-Location",
            settings,
            CancellationToken.None);

        Assert.NotNull(followUp);
        Assert.Equal(messageLimit, followUp.Text.Length);
        Assert.True(followUp.Result.OutputTruncated);
        Assert.Contains("characters omitted", followUp.Text, StringComparison.Ordinal);
    }

    #endregion

    #region Implementation

    /// <summary>Extracts and trims text between two stable follow-up labels.</summary>
    private static string ExtractSection(string value, string startLabel, string endLabel)
    {
        var start = value.IndexOf(startLabel, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing start label: {startLabel}");
        start += startLabel.Length;
        var end = value.IndexOf(endLabel, start, StringComparison.Ordinal);
        Assert.True(end >= 0, $"Missing end label: {endLabel}");
        return value[start..end].Trim();
    }

    /// <summary>Counts non-overlapping occurrences of one expected marker.</summary>
    private static int CountOccurrences(string value, string marker)
    {
        var count = 0;
        var index = 0;
        while ((index = value.IndexOf(marker, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += marker.Length;
        }

        return count;
    }

    #endregion

    #region Types

    /// <summary>Assembles controlled command-workflow collaborators and records their interactions.</summary>
    private sealed class WorkflowFixture
    {

        #region Initialization

        /// <summary>Creates a complete in-memory command workflow with deterministic collaborators.</summary>
        public WorkflowFixture(
            bool authorized,
            CommandExecutionResult? executionResult = null,
            bool cancelAuthorization = false,
            IActivityAuditService? audit = null)
        {
            var assessment = new CommandRiskAssessment(
                15,
                CommandRiskLevel.Low,
                "Read-only diagnostic command.",
                UsedAi: false,
                Advisory: null);
            RiskAssessment = new FakeRiskAssessmentService(assessment);
            Execution = new FakeCommandExecutionService(executionResult ?? new CommandExecutionResult(
                "Get-Location",
                0,
                "E:\\workspace",
                string.Empty,
                TimedOut: false,
                OutputTruncated: false,
                ElapsedMilliseconds: 5));
            Audit = new FakeActivityAuditService();
            CommandView = new FakeCommandAuthorizationView(authorized, cancelAuthorization);
            Shell = new FakeConsoleShellView();
            Workflow = new AuthorizedCommandWorkflow(
                RiskAssessment,
                Execution,
                audit ?? Audit,
                new SensitiveDataRedactor(),
                CommandView,
                Shell,
                new FakeLocalizationService(), RegressionFixture.CreatePackagedPrompts());
        }

        #endregion

        #region Properties

        public AuthorizedCommandWorkflow Workflow { get; }

        public FakeRiskAssessmentService RiskAssessment { get; }

        public FakeCommandExecutionService Execution { get; }

        public FakeActivityAuditService Audit { get; }

        public FakeCommandAuthorizationView CommandView { get; }

        public FakeConsoleShellView Shell { get; }

        #endregion
    }

    /// <summary>Returns a configured risk assessment and records review requests.</summary>
    private sealed class FakeRiskAssessmentService : ICommandRiskAssessmentService
    {

        #region Fields

        private readonly CommandRiskAssessment _assessment;

        public List<string> Commands { get; } = [];

        public Func<string, CommandRiskAssessment>? AssessCommand { get; set; }

        #endregion

        #region Initialization

        /// <summary>Creates a risk assessor that returns one fixed local assessment.</summary>
        public FakeRiskAssessmentService(CommandRiskAssessment assessment) => _assessment = assessment;

        #endregion

        #region Methods

        /// <summary>Returns the configured assessment without making an AI request.</summary>
        public Task<CommandRiskAssessment> AssessAsync(
            string sessionId,
            string command,
            bool useAi,
            AppSettings settings,
            string language,
            CancellationToken cancellationToken)
        {
            Commands.Add(command);
            return Task.FromResult(AssessCommand?.Invoke(command) ?? _assessment);
        }

        #endregion
    }

    /// <summary>Records authorized command execution and returns a configured result.</summary>
    private sealed class FakeCommandExecutionService : ICommandExecutionService
    {

        #region Fields

        private readonly CommandExecutionResult _result;

        #endregion

        #region Initialization

        /// <summary>Creates an executor that returns a fixed result without starting a process.</summary>
        public FakeCommandExecutionService(CommandExecutionResult result) => _result = result;

        #endregion

        #region Properties

        public int CallCount { get; private set; }

        public string? ExecutedCommand { get; private set; }

        public bool HasLiveInput { get; private set; }

        #endregion

        #region Methods

        /// <summary>Records one execution request and returns the in-memory result.</summary>
        public Task<CommandExecutionResult> ExecuteAsync(
            ApprovedCommand command,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            Action<CommandOutputUpdate>? output = null,
            CancellationToken stopToken = default)
        {
            CallCount++;
            ExecutedCommand = command.Text;
            HasLiveInput = command.StandardInput is not null;
            Assert.Equal(Timeout.InfiniteTimeSpan, timeout);
            Assert.NotNull(output);
            return Task.FromResult(_result.Command == command.Text && _result.Shell == command.Shell
                ? _result : _result with { Command = command.Text, Shell = command.Shell });
        }

        #endregion
    }

    /// <summary>Records command audit events without writing persistent data.</summary>
    private sealed class FakeActivityAuditService : IActivityAuditService
    {

        #region Properties

        public List<string> Calls { get; } = [];

        #endregion

        #region Methods

        /// <summary>Rejects unexpected session starts in this focused workflow fixture.</summary>
        public Task StartSessionAsync(
            string sessionId,
            string kind,
            AppSettings settings,
            object? metadata,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Session start is outside this workflow.");

        /// <summary>Rejects unexpected session closes in this focused workflow fixture.</summary>
        public Task CloseSessionAsync(
            string sessionId,
            string status,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Session close is outside this workflow.");

        /// <summary>Records the ordered session event name without persisting data.</summary>
        public Task AppendSessionEventAsync(
            string sessionId,
            string eventType,
            object payload,
            CancellationToken cancellationToken)
        {
            Calls.Add($"event:{eventType}");
            return Task.CompletedTask;
        }

        /// <summary>Records the ordered activity type and outcome without persisting data.</summary>
        public Task RecordAsync(
            string activityType,
            string outcome,
            string? sessionId,
            object payload,
            CancellationToken cancellationToken)
        {
            Calls.Add($"activity:{activityType}:{outcome}");
            return Task.CompletedTask;
        }

        #endregion
    }

    /// <summary>Models preview and approval decisions without terminal input.</summary>
    private sealed class FakeCommandAuthorizationView : ICommandAuthorizationView, ICommandPopupReview
    {

        #region Fields

        private readonly bool _authorized;
        private readonly bool _cancelAuthorization;

        #endregion

        #region Initialization

        /// <summary>Creates an authorization view with a deterministic decision.</summary>
        public FakeCommandAuthorizationView(bool authorized, bool cancelAuthorization)
        {
            _authorized = authorized;
            _cancelAuthorization = cancelAuthorization;
        }

        #endregion

        #region Properties

        public int RenderCount { get; private set; }

        public Queue<CommandReviewDecision> Decisions { get; } = new();
        public List<CommandExecutionMode> AuthorizationModes { get; } = [];

        public string? PreviewedCommand { get; private set; }

        public CommandExecutionResult? RenderedResult { get; private set; }
        public bool IsPopupOpen { get; set; }
        public bool PopupOpenAtExecution { get; private set; }
        public bool PopupOpenAtResult { get; private set; }

        #endregion

        #region Methods

        public int Handoffs { get; private set; }

        /// <summary>Records that a reviewed command was offered for interactive use.</summary>
        public void OfferTerminal(string command, CommandShell shell, string directory) => Handoffs++;

        /// <summary>Simulates returning to the preview after reading an explanation.</summary>
        public bool ShowExplanation(CommandRiskAssessment assessment) => true;

        /// <summary>Provides an in-memory output scope without terminal polling.</summary>
        /// <param name="silenceNoticeInterval">The requested status-notice interval.</param>
        public ICommandOutputSession BeginExecution(TimeSpan silenceNoticeInterval, System.Threading.Channels.ChannelWriter<string>? input = null)
        {
            PopupOpenAtExecution = IsPopupOpen;
            return new FakeOutputSession(input is not null);
        }

        /// <summary>Records restoration of the chat after the popup closes.</summary>
        public void ClosePopup() => IsPopupOpen = false;

        /// <summary>Runs the supplied assessment without a terminal or animation.</summary>
        public Task<CommandRiskAssessment> WaitForReviewAsync(string command,
            Func<CancellationToken, Task<CommandRiskAssessment>> assess, CancellationToken cancellationToken) =>
            assess(cancellationToken);

        /// <summary>Leaves blocked notices to the fallback view during workflow tests.</summary>
        public bool ShowBlockedPreview(string reason, CancellationToken cancellationToken) => false;

        /// <summary>Records the unredacted command that precedes either authorization mode.</summary>
        public void RenderPreview(string command, CommandRiskAssessment assessment) => PreviewedCommand = command;

        /// <summary>Returns the configured authorization decision without terminal input.</summary>
        public Task<CommandReviewDecision> AuthorizeAsync(CommandExecutionMode executionMode, CancellationToken cancellationToken, int? editLimit = null)
        {
            AuthorizationModes.Add(executionMode);
            if (_cancelAuthorization)
            {
                throw new InteractiveFlowCanceledException();
            }

            return Task.FromResult(Decisions.TryDequeue(out var decision) ? decision : new CommandReviewDecision(_authorized ? CommandReviewAction.Execute : CommandReviewAction.Cancel));
        }

        /// <summary>Records rendering of the fixed execution result.</summary>
        public void RenderExecutionResult(CommandExecutionResult result)
        {
            PopupOpenAtResult = IsPopupOpen;
            RenderCount++;
            RenderedResult = result;
        }

        #endregion
    }

    /// <summary>Provides a command output session without a live terminal.</summary>
    private sealed class FakeOutputSession(bool inputWasSent) : ICommandOutputSession
    {

        #region Properties

        public CancellationToken StopToken => CancellationToken.None;

        public bool InputWasSent => inputWasSent;

        /// <summary>Accepts the observed final state without rendering output.</summary>
        public void Complete(CommandExecutionResult result) { }

        #endregion

        #region Methods

        /// <summary>Accepts fixture output without rendering.</summary>
        /// <param name="update">The synthetic normalized update.</param>
        public void Write(CommandOutputUpdate update) { }

        /// <summary>Ends the in-memory scope.</summary>
        public void Dispose() { }

        #endregion
    }

    /// <summary>Records shell output and executes supplied workflow operations in memory.</summary>
    private sealed class FakeConsoleShellView : IConsoleShellView
    {

        #region Properties

        public ConsoleRenderOptions Options { get; private set; } = new(true, true);

        public int WarningCount { get; private set; }

        #endregion

        #region Methods

        /// <summary>Stores rendering options for completeness.</summary>
        public void Configure(ConsoleRenderOptions options) => Options = options;

        /// <summary>Updates the font preference without resetting the fixture.</summary>
        public void ApplyNerdFontPreference(bool enabled) => Options = Options with { NerdFont = enabled };

        /// <summary>Rejects unexpected header rendering in this focused workflow fixture.</summary>
        public void RenderHeader(string command, AppSettings? settings, bool hasApiKey) =>
            throw new InvalidOperationException("Header rendering is outside this workflow.");

        /// <summary>Rejects unexpected runtime-status rendering in this focused workflow fixture.</summary>
        public void RenderRuntimeStatus(ShellRuntimeStatus status) =>
            throw new InvalidOperationException("Runtime status is outside this workflow.");

        /// <summary>Rejects chat status updates in this command-only fixture.</summary>
        public void UpdatePromptStatus(ShellRuntimeStatus status) =>
            throw new InvalidOperationException("Prompt status is outside this workflow.");

        /// <summary>Runs the supplied in-memory action without terminal animation.</summary>
        public Task<T> RunWithStatusAsync<T>(string message, Func<Task<T>> action) => action();

        /// <summary>Rejects unexpected footer rendering in this focused workflow fixture.</summary>
        public void RenderFooter() =>
            throw new InvalidOperationException("Footer rendering is outside this workflow.");

        /// <summary>Rejects unexpected project-banner rendering in this focused workflow fixture.</summary>
        public void RenderProjectBanner() =>
            throw new InvalidOperationException("Project-banner rendering is outside this workflow.");

        /// <summary>Rejects unexpected error rendering in this focused workflow fixture.</summary>
        public void RenderError(string message) =>
            throw new InvalidOperationException("Error rendering is outside this workflow.");

        /// <summary>Rejects unexpected notice rendering in this focused workflow fixture.</summary>
        public void RenderNotice(string message) =>
            throw new InvalidOperationException("Notice rendering is outside this workflow.");

        /// <summary>Rejects unexpected skill rendering in this focused workflow fixture.</summary>
        public void RenderActiveSkills(IReadOnlyList<SkillDefinition> skills) =>
            throw new InvalidOperationException("Skill rendering is outside this workflow.");

        /// <summary>Rejects unexpected success rendering in this focused workflow fixture.</summary>
        public void RenderSuccess(string message) =>
            throw new InvalidOperationException("Success rendering is outside this workflow.");

        /// <summary>Accepts cancellation warnings without writing to a terminal.</summary>
        public void RenderWarning(string message)
        {
            WarningCount++;
        }

        /// <summary>Rejects unexpected muted rendering in this focused workflow fixture.</summary>
        public void RenderMuted(string message) =>
            throw new InvalidOperationException("Muted rendering is outside this workflow.");

        /// <summary>Rejects unexpected section-title rendering in this focused workflow fixture.</summary>
        public void RenderSectionTitle(string message) =>
            throw new InvalidOperationException("Section titles are outside this workflow.");

        /// <summary>Rejects unexpected interactive input in this focused workflow fixture.</summary>
        public string ReadText(string prompt) =>
            throw new InvalidOperationException("Interactive input is outside this workflow.");

        /// <summary>Rejects unexpected version rendering in this focused workflow fixture.</summary>
        public void RenderVersion(BuildInformation buildInformation, string runtimeVersion, string runtimeIdentifier) =>
            throw new InvalidOperationException("Version rendering is outside this workflow.");

        /// <summary>Rejects unexpected blank-line rendering in this focused workflow fixture.</summary>
        public void WriteLine() =>
            throw new InvalidOperationException("Line rendering is outside this workflow.");

        #endregion
    }

    /// <summary>Supplies deterministic text for command-workflow assertions.</summary>
    private sealed class FakeLocalizationService : ILocalizationService
    {

        #region Properties

        public string Language { get; private set; } = "en";

        public System.Globalization.CultureInfo Culture => System.Globalization.CultureInfo.InvariantCulture;

        #endregion

        #region Methods

        /// <summary>Stores the requested supported language for completeness.</summary>
        public void SetLanguage(string language) => Language = language;

        /// <summary>Returns stable localization keys without loading external resources.</summary>
        public string Text(string key, params object?[] args) => key;

        #endregion
    }

    #endregion
}
