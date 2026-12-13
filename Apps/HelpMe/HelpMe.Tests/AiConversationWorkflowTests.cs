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


using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using HelpMe.Application;
using HelpMe.Models;
using HelpMe.Services;
using HelpMe.Views;

namespace HelpMe.Tests;

/// <summary>Verifies AI conversation workflow behavior.</summary>
public sealed class AiConversationWorkflowTests
{

    #region Methods

    /// <summary>Reuses the post-turn accounting and context for the immediately following prompt.</summary>
    [Fact]
    public async Task RunChatAsync_UsesThePostTurnSnapshotForTheNextPrompt()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        using var http = new HttpClient(new RecordingConversationHandler(_ => RegressionFixture.ResponseJson("Ready.")));
        var provider = fixture.CreateOpenAi(http, promptId: "chat-system");
        var estimates = 0;
        var openAi = TestProxy.Create<IOpenAiService>((method, args) =>
        {
            if (method.Name == nameof(IOpenAiService.EstimateContextAsync)) estimates++;
            return method.Invoke(provider, args);
        });
        var reads = 0;
        var database = TestProxy.Create<IProviderUsageStore>((method, args) =>
        {
            if (method.Name == nameof(IProviderUsageStore.GetSessionAccountingAsync)) reads++;
            return method.Invoke(fixture.Database, args);
        });
        var inputs = new Queue<string>(["Ready?", "/exit"]);
        var workflow = CreateScriptedWorkflow(fixture, openAi, inputs.Dequeue, [], snapshotDatabase: database);

        await workflow.RunChatAsync(AppSettings.Default with { CommandShell = CommandShell.PowerShell }, default);

        Assert.Empty(inputs);
        Assert.Equal(3, reads);
        Assert.Equal(3, estimates);
    }

    /// <summary>Includes a paid classifier in the final totals when the following answer fails or the user cancels.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunChatAsync_InterruptedTurn_RefreshesFinalAccounting(bool cancel)
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        await fixture.Database.ReplaceModelPricesAsync("openai", [RegressionFixture.Price("short")], default);
        using var cancellation = new CancellationTokenSource();
        using var handler = new RecordingConversationHandler(call =>
        {
            if (call == 1) { return RegressionFixture.ResponseJson("First answer."); }
            if (cancel)
            {
                cancellation.Cancel();
                cancellation.Token.ThrowIfCancellationRequested();
            }
            throw new HttpRequestException("Synthetic response failure.");
        });
        using var http = new HttpClient(handler);
        var inputs = new Queue<string>(["First question", "Second question"]);
        var snapshots = new List<ShellRuntimeStatus>();
        var workflow = CreateScriptedWorkflow(fixture, fixture.CreateOpenAi(http), inputs.Dequeue, snapshots);

        if (cancel)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workflow.RunChatAsync(AppSettings.Default, cancellation.Token));
        }
        else
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => workflow.RunChatAsync(AppSettings.Default, default));
        }

        var final = Assert.Single(snapshots);
        Assert.True(final.HasSessionUsage);
        Assert.True(final.SessionCostKnown);
        Assert.Equal(40, final.SessionInputTokens);
        Assert.Equal(3, final.SessionOutputTokens);
        Assert.Equal(0.000040m, final.RunningCostUsd);
        Assert.Equal(4, handler.RequestBodies.Count);
    }

    /// <summary>A failed final ledger read reports unavailable totals without replacing the original flow exception.</summary>
    [Fact]
    public async Task RunQueryAsync_SnapshotFailure_PreservesOriginalErrorAndMarksTotalsUnknown()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        using var handler = new RecordingConversationHandler(_ => RegressionFixture.ResponseJson());
        using var http = new HttpClient(handler);
        var failure = new InvalidOperationException("Synthetic ledger failure.");
        var snapshots = new List<ShellRuntimeStatus>();
        var warnings = new List<string>();
        var workflow = CreateScriptedWorkflow(fixture, fixture.CreateOpenAi(http), () => "/exit", snapshots,
            snapshotDatabase: TestProxy.Create<IProviderUsageStore>((_, _) => throw failure), displayWarning: warnings.Add);

        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() => workflow.RunQueryAsync("Hello", AppSettings.Default, false, default));

        Assert.Same(failure, actual);
        Assert.Empty(snapshots);
        Assert.Contains(new LocalizationService().Text("Chat.SessionSummaryUnavailable"), warnings);
        Assert.Equal(2, handler.RequestBodies.Count);
    }

    /// <summary>Offers closure only for a verified excerpt and keeps the goal until the user closes it.</summary>
    [Theory]
    [InlineData("report-ready.txt", 0, false, true, false)]
    [InlineData("invented-result.txt", 0, false, false, false)]
    [InlineData("Get-Location", 0, false, false, false)]
    [InlineData("", 0, false, false, false)]
    [InlineData("report-ready.txt", 1, false, false, false)]
    [InlineData("report-ready.txt", 0, true, false, false)]
    [InlineData("report-ready.txt", 0, false, true, true)]
    public async Task RunChatAsync_GoalDecisionRequiresEvidenceAndExplicitClosure(
        string excerpt, int exitCode, bool truncated, bool expectDecision, bool continueQuery)
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        var verification = JsonSerializer.Serialize(new
        {
            answer_markdown = "The listing contains report-ready.txt.",
            commands = Array.Empty<object>(),
            goal_evidence = excerpt
        });
        var resultIndex = continueQuery ? 1 : 0;
        using var handler = new RecordingConversationHandler(call => call == resultIndex + 1
            ? JsonSerializer.Serialize(new
            {
                id = "synthetic-result",
                model = "gpt-5.6-terra",
                output = new[] { new { content = new[] { new { type = "output_text", text = verification } } } }
            })
            : RegressionFixture.ResponseJson("Ready for the next request."));
        using var http = new HttpClient(handler);
        const string goal = "Find the report";
        var goalUpdates = new List<(string Goal, string? Evidence)>();
        var inputs = new Queue<string>(["/goal " + goal, "/run Get-Location", "Keep going", "/done", "New question", "/exit"]);
        var notices = new List<string>();
        var result = new CommandExecutionResult("Get-Location", exitCode, "report-ready.txt", "", false, truncated, 1);
        var queryClient = fixture.CreateOpenAi(http, promptId: "query-system");
        var chatClient = fixture.CreateOpenAi(http, promptId: "chat-system");
        string? latestEstimate = null;
        var provider = TestProxy.Create<IOpenAiService>((method, args) =>
        {
            var promptId = (string)args[0]!;
            if (method.Name == nameof(IOpenAiService.EstimateContextAsync)) latestEstimate = promptId;
            return method.Invoke(promptId == "query-system" ? queryClient : chatClient, args);
        });
        var workflow = CreateScriptedWorkflow(fixture, provider, () =>
        {
            Assert.Equal("chat-system", latestEstimate);
            return inputs.Dequeue();
        }, [], displayNotice: notices.Add, displayGoal: (value, proof) => goalUpdates.Add((value, proof)), continueQuery: continueQuery,
            authorizedCommands: TestProxy.Create<IAuthorizedCommandWorkflow>((_, _) => Task.FromResult<CommandFollowUp?>(
                new CommandFollowUp("Get-Location returned report-ready.txt", result))));

        if (continueQuery)
            await workflow.RunQueryAsync("Which report exists?", AppSettings.Default, false, default);
        else
            await workflow.RunChatAsync(AppSettings.Default, default);

        var text = new LocalizationService();
        Assert.Contains((goal, (string?)null), goalUpdates);
        Assert.Equal(expectDecision ? 1 : 0, goalUpdates.Count(update => update == (goal, excerpt)));
        Assert.Contains(text.Text("Chat.GoalDone"), notices);
        Assert.Equal(resultIndex + 3, handler.ConversationRequestBodies.Count);
        Assert.Contains("helpme_goal_result", handler.ConversationRequestBodies[resultIndex]);
        Assert.DoesNotContain("helpme_goal_result", handler.ConversationRequestBodies[resultIndex + 1]);
        Assert.Contains("/goal " + goal, handler.ConversationRequestBodies[resultIndex + 1]);
        Assert.Contains("report-ready.txt", handler.ConversationRequestBodies[resultIndex + 1]);
        Assert.DoesNotContain("/goal " + goal, handler.ConversationRequestBodies[resultIndex + 2]);
        if (continueQuery)
        {
            Assert.DoesNotContain("helpme_goal_result", handler.ConversationRequestBodies[0]);
            Assert.Contains("Which report exists?", handler.ConversationRequestBodies[resultIndex]);
        }
    }

    /// <summary>Offers follow-up commands for explicit selection after the first direct command.</summary>
    [Fact]
    public async Task RunQueryAsync_Direct_RequiresSelectionForFollowUpCommands()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        using var handler = new RecordingConversationHandler(call => call switch
        {
            1 => RegressionFixture.StructuredResponseJson("Inspect the folder with `Get-Location`.",
                [new SuggestedCommand("Current folder", "Get-Location")]),
            2 => RegressionFixture.StructuredResponseJson("Check its contents with `Get-ChildItem`.",
                [new SuggestedCommand("Contents", "Get-ChildItem")]),
            _ => RegressionFixture.ResponseJson("The requested checks are complete.")
        });
        using var http = new HttpClient(handler);
        var commands = new List<string>();
        var selections = new List<string>();
        var snapshots = new List<ShellRuntimeStatus>();
        var answers = new List<string>();
        var workflow = CreateScriptedWorkflow(fixture, fixture.CreateOpenAi(http), () => "/exit", snapshots,
            displayAnswer: answers.Add,
            continueQuery: true,
            selectCommand: suggestions =>
            {
                var suggested = Assert.Single(suggestions);
                selections.Add(suggested.Command);
                return new CommandSuggestionDecision(CommandSuggestionAction.SelectCommand, suggested);
            },
            authorizedCommands: TestProxy.Create<IAuthorizedCommandWorkflow>((method, args) =>
            {
                Assert.Equal("RunAsync", method.Name);
                Assert.Equal(CommandExecutionMode.Direct, args[4]);
                commands.Add((string)args[1]!);
                Assert.Empty(snapshots);
                var output = "Verified output for " + args[1];
                var result = new CommandExecutionResult((string)args[1]!, 0, output, "", false, false, 1)
                {
                    Shell = ((AppSettings)args[2]!).CommandShell
                };
                return Task.FromResult<CommandFollowUp?>(new(output, result));
            }));
        await workflow.RunQueryAsync("Inspect this folder", AppSettings.Default, false, default,
            executionMode: CommandExecutionMode.Direct);
        Assert.Equal(new[] { "Get-Location", "Get-ChildItem" }, commands);
        Assert.Equal(new[] { "Get-ChildItem" }, selections);
        Assert.Equal(3, answers.Count);
        Assert.Equal(4, handler.RequestBodies.Count);
        Assert.Single(snapshots);
        Assert.Contains("Verified output for Get-Location", handler.ConversationRequestBodies[1]);
        Assert.Contains("Verified output for Get-ChildItem", handler.ConversationRequestBodies[2]);
    }

    /// <summary>Diagnoses a rejected push and reviews an edited retry in the original directory without running Git.</summary>
    [Fact]
    public async Task OfflineScenario_RejectedPush_EditsAndReviewsInOriginalDirectory()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        const string rejected = "! [rejected] main -> main (non-fast-forward)";
        using var handler = new RecordingConversationHandler(call => RegressionFixture.ResponseJson(
            call == 1 ? "Git reported " + rejected + ". The remote branch may have moved." : "The dry run finished."));
        using var http = new HttpClient(handler);
        var directory = Environment.CurrentDirectory;
        var inputs = new Queue<string>(["/run git push", "/cd ..", "/retry", "/clear", "/retry", "/exit"]);
        var commands = new List<string>();
        var notices = new List<string>();
        var settings = AppSettings.Default with { CommandShell = CommandShell.PowerShell, DirectModeEnabled = false, WorkingDirectory = directory };
        var workflow = CreateScriptedWorkflow(fixture, fixture.CreateOpenAi(http, promptId: "chat-system"), inputs.Dequeue, [],
            displayNotice: notices.Add, continueQuery: true, editCommand: draft =>
            {
                Assert.Equal("git push", draft);
                return "git push --dry-run";
            },
            authorizedCommands: TestProxy.Create<IAuthorizedCommandWorkflow>((method, args) =>
            {
                Assert.Equal("RunAsync", method.Name);
                var reviewed = (AppSettings)args[2]!;
                Assert.Equal(directory, reviewed.WorkingDirectory);
                Assert.Equal(CommandShell.PowerShell, reviewed.CommandShell);
                var command = (string)args[1]!;
                commands.Add(command);
                var first = commands.Count == 1;
                var result = new CommandExecutionResult(command, first ? 1 : 0, "", first ? rejected : "Everything up-to-date", false, false, 12);
                return Task.FromResult<CommandFollowUp?>(new CommandFollowUp(result.StandardError, result)
                {
                    Failure = first ? new FailedCommand(command, reviewed.CommandShell, reviewed.WorkingDirectory) : null
                });
            }));

        await workflow.RunChatAsync(settings, default);

        Assert.Empty(inputs);
        Assert.Equal(["git push", "git push --dry-run"], commands);
        Assert.Equal(2, handler.ConversationRequestBodies.Count);
        Assert.Contains(notices, notice => notice.Contains("STDERR") && notice.Contains(rejected));
        Assert.Contains(new LocalizationService().Text("Command.NoRetry"), notices);
    }

    /// <summary>Retrying a failure keeps the original interpreter, requires approval and avoids an automatic AI turn.</summary>
    [Theory]
    [InlineData(CommandFailureAction.Retry, "Get-Location")]
    [InlineData(CommandFailureAction.Edit, "Get-Date")]
    [InlineData(CommandFailureAction.Dismiss, null)]
    [InlineData(CommandFailureAction.Draft, null)]
    public async Task OfflineScenario_InlineRecovery_RequiresFreshApproval(CommandFailureAction action, string? expected)
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        using var handler = new RecordingConversationHandler(_ => throw new InvalidOperationException("Unexpected AI request."));
        using var http = new HttpClient(handler);
        var inputs = new Queue<string>(["/run Get-Location", "/exit"]);
        var directory = Environment.CurrentDirectory;
        var attempts = 0;
        var workflow = CreateScriptedWorkflow(fixture, fixture.CreateOpenAi(http, promptId: "chat-system"), inputs.Dequeue, [],
            continueQuery: true, editCommand: _ => "Get-Date",
            authorizedCommands: TestProxy.Create<IAuthorizedCommandWorkflow>((_, args) =>
            {
                var request = Assert.IsType<ChatCommandRequest>(args[5]);
                var settings = Assert.IsType<AppSettings>(args[2]);
                Assert.Equal(CommandShell.PowerShell, settings.CommandShell);
                Assert.Equal(directory, settings.WorkingDirectory);
                if (++attempts > 1)
                {
                    Assert.True(request.ConfirmOnce);
                    Assert.Equal(expected, args[1]);
                    return Task.FromResult<CommandFollowUp?>(null);
                }
                request.Recovery = action;
                var result = new CommandExecutionResult("Get-Location", 3, "", "failure", false, false, 1);
                return Task.FromResult<CommandFollowUp?>(new CommandFollowUp("failure", result)
                {
                    Failure = new FailedCommand("Get-Location", CommandShell.PowerShell, directory)
                });
            }));
        await workflow.RunChatAsync(AppSettings.Default with { CommandShell = CommandShell.PowerShell, WorkingDirectory = directory }, default);
        Assert.Equal(expected is null ? 1 : 2, attempts);
        Assert.Empty(handler.ConversationRequestBodies);
    }

    /// <summary>Resumes redacted context and past command results without calling the executor again.</summary>
    [Fact]
    public async Task OfflineScenario_SuspendResume_RestoresObservedResults()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        using var handler = new RecordingConversationHandler(call => call == 1
            ? """
              {"id":"synthetic-result","model":"gpt-5.6-terra","output":[{"content":[{"type":"output_text","text":"{\"answer_markdown\":\"Recorded.\",\"commands\":[],\"goal_evidence\":\"\"}"}]}]}
              """
            : RegressionFixture.ResponseJson("Recorded."));
        using var http = new HttpClient(handler);
        var provider = fixture.CreateOpenAi(http, promptId: "chat-system");
        var settings = AppSettings.Default with { CommandShell = CommandShell.PowerShell, WorkingDirectory = Environment.CurrentDirectory };
        var firstInput = new Queue<string>(["/goal Find the report", "/run Get-Location", "/suspend"]);
        var initial = CreateScriptedWorkflow(fixture, provider, firstInput.Dequeue, [],
            authorizedCommands: TestProxy.Create<IAuthorizedCommandWorkflow>((_, args) => RecordResultAsync((string)args[0]!)));

        await initial.RunChatAsync(settings, default);

        Assert.Empty(firstInput);
        var checkpoint = await fixture.Database.GetLatestChatCheckpointAsync(default);
        Assert.NotNull(checkpoint);
        Assert.Single(checkpoint.Results);
        Assert.Equal("Find the report", checkpoint.Goal);
        Assert.Equal("paused", await fixture.ScalarAsync("SELECT status FROM ai_sessions WHERE status = 'paused';"));
        Assert.DoesNotContain("synthetic-private-value", JsonSerializer.Serialize(checkpoint));
        Assert.Equal(42, Assert.Single(checkpoint.Results).ElapsedMilliseconds);
        await fixture.ScalarAsync("DELETE FROM ai_session_events WHERE event_type IN ('command_output', 'chat_suspended');");

        var resumedInput = new Queue<string>(["/resume", "/results", "/results 1", "Is that the same folder?", "/exit"]);
        var selections = new List<int?>();
        var resumed = CreateScriptedWorkflow(fixture, provider, resumedInput.Dequeue, [], displayResults: (results, number) =>
        {
            Assert.Equal("folder found", Assert.Single(results).StandardOutput);
            selections.Add(number);
        });

        await resumed.RunChatAsync(settings, default);

        Assert.Empty(resumedInput);
        Assert.Equal(new int?[] { null, 1 }, selections);
        Assert.Contains("folder found", handler.ConversationRequestBodies[^1]);
        Assert.Contains("Find the report", handler.ConversationRequestBodies[^1]);

        /// <summary>Records one bounded command result using the production audit path.</summary>
        async Task<CommandFollowUp?> RecordResultAsync(string sessionId)
        {
            var result = new CommandExecutionResult("Get-Location", 0, "folder found", "", false, false, 42);
            await fixture.Audit.RecordCommandResultAsync(sessionId, result, default);
            return new CommandFollowUp("folder found password=synthetic-private-value", result);
        }
    }

    /// <summary>Suspends without a terminal and leaves the target session intact when the checkpoint directory is unavailable.</summary>
    [Fact]
    public async Task SessionService_ResumeWithMissingDirectory_LeavesFreshSessionIntact()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        var service = new ConversationSessionService(new ConversationMemoryService(), fixture.Audit, fixture.Database);
        var directory = Path.Combine(fixture.Paths.DataDirectory, "removed-workspace");
        Directory.CreateDirectory(directory);
        var settings = AppSettings.Default with { WorkingDirectory = fixture.Paths.DataDirectory };
        var suspendedSettings = settings with { WorkingDirectory = directory };
        await fixture.Audit.StartSessionAsync("source", "chat", suspendedSettings, new { }, default);
        var source = service.Create("source", suspendedSettings, "chat-system", CommandExecutionMode.Confirm);
        Assert.True(ConversationSessionService.TrySetGoal(source, "Find\nthe report"));
        Assert.Equal("Find the report", source.Goal);
        await service.SuspendAsync(source, suspendedSettings, default);
        Directory.Delete(directory);

        var target = service.Create("target", settings, "chat-system", CommandExecutionMode.Confirm);
        var rejected = await service.ResumeAsync(target, settings, default);

        Assert.Equal(ConversationResumeStatus.DirectoryUnavailable, rejected.Status);
        Assert.Equal(directory, rejected.UnavailableDirectory);
        Assert.Same(settings, rejected.Settings);
        Assert.Null(target.Goal);
        Assert.Empty(await service.ReadResultsAsync(target, default));

        Directory.CreateDirectory(directory);
        var restored = await service.ResumeAsync(target, settings, default);

        Assert.Equal(ConversationResumeStatus.Restored, restored.Status);
        Assert.Equal(directory, restored.Settings.WorkingDirectory);
        Assert.Equal("Find the report", target.Goal);
        Assert.True(ConversationSessionService.CompleteGoal(target));
    }

    /// <summary>Redirected output returns one answer and never opens a chat or executes suggestions.</summary>
    [Fact]
    public async Task OfflineScenario_RedirectedQuestion_PrintsOneAnswer()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        using var handler = new RecordingConversationHandler(_ => RegressionFixture.StructuredResponseJson("Inspect the branch.",
            [new SuggestedCommand("Branch", "git status -sb")]));
        using var http = new HttpClient(handler);
        var answers = new List<string>();
        var workflow = CreateScriptedWorkflow(fixture, fixture.CreateOpenAi(http), () => throw new InvalidOperationException("Unexpected input"),
            [], displayAnswer: answers.Add);
        await workflow.RunQueryAsync("Which branch is active?", AppSettings.Default, false, default);
        Assert.Single(handler.ConversationRequestBodies);
        Assert.Single(answers);
    }

    /// <summary>Stops the automatic chain immediately when a reviewed command is blocked or cancelled.</summary>
    [Fact]
    public async Task RunQueryAsync_DirectRefusal_DoesNotSendAnInventedResult()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        using var handler = new RecordingConversationHandler(_ => RegressionFixture.ResponseJson(
            """{"answer_markdown":"Inspect the folder.","commands":[{"label":"Current folder","command":"Get-Location"}],"guide_topics":[]}"""));
        using var http = new HttpClient(handler);
        var snapshots = new List<ShellRuntimeStatus>();
        var workflow = CreateScriptedWorkflow(fixture, fixture.CreateOpenAi(http), () => "/exit", snapshots,
            continueQuery: true, authorizedCommands: TestProxy.Create<IAuthorizedCommandWorkflow>((_, _) => Task.FromResult<CommandFollowUp?>(null)));
        await workflow.RunQueryAsync("Inspect this folder", AppSettings.Default, false, default,
            executionMode: CommandExecutionMode.Direct);
        Assert.Equal(2, handler.RequestBodies.Count);
        Assert.Single(handler.ConversationRequestBodies);
        Assert.Single(snapshots);
    }

    /// <summary>Verifies an answer above the configured user-input limit is rendered completely and closes the query successfully.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunQueryAsync_LongAnswer_RendersAndCompletesSession(bool renderQuery)
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        var answer = new string('x', 501);
        using var handler = new RecordingConversationHandler(_ => RegressionFixture.ResponseJson(answer));
        using var http = new HttpClient(handler);
        var rendered = new List<string>();
        var viewCalls = new List<string>();
        var provider = fixture.CreateOpenAi(http);
        var prompts = TestProxy.Create<IPromptCatalogService>((method, _) => throw new NotSupportedException(method.Name));
        var text = new LocalizationService();
        var persistentMemory = CreatePersistentMemory(fixture);
        var turns = new ConversationTurnService(provider, prompts, fixture.Audit, text, persistentMemory,
            fixture.Database, CreateAppGuide(fixture));
        var sessions = new ConversationSessionService(new ConversationMemoryService(), fixture.Audit, fixture.Database);
        var workflow = new AiConversationWorkflow(sessions, provider,
            prompts,
            TestProxy.Create<IPricingService>((method, _) => throw new NotSupportedException(method.Name)), fixture.Audit,
            TestProxy.Create<IAuthorizedCommandWorkflow>((method, _) => throw new NotSupportedException(method.Name)),
            TestProxy.Create<IChatView>((method, args) =>
            {
                viewCalls.Add(method.Name);
                Assert.Contains(method.Name, new[] { "RenderMemoryHint", "RenderUser", "RenderAssistant" });
                if (method.Name == "RenderAssistant")
                {
                    rendered.Add((string)args[0]!);
                }
                return null;
            }),
            TestProxy.Create<ICommandSuggestionView>((method, _) => method.Name == "get_IsInteractive"
                ? false : new CommandSuggestionDecision(CommandSuggestionAction.DoNotExecute, null)),
            TestProxy.Create<ICostsView>((method, _) => throw new NotSupportedException(method.Name)),
            TestProxy.Create<IConsoleShellView>((method, args) => method.Name switch
            {
                "RunWithStatusAsync" => ((Delegate)args[1]!).DynamicInvoke(),
                "RenderRuntimeStatus" or "UpdatePromptStatus" => null,
                _ => throw new NotSupportedException(method.Name)
            }), text,
            persistentMemory,
            TestProxy.Create<IMemoryView>((method, _) => throw new NotSupportedException(method.Name)),
            fixture.Database, turns, NullLogger<AiConversationWorkflow>.Instance);

        await workflow.RunQueryAsync("Hello", AppSettings.Default with { MaxMessageCharacters = 500 }, renderQuery, default);

        Assert.Equal(answer, Assert.Single(rendered));
        string[] expectedCalls = renderQuery ? ["RenderMemoryHint", "RenderUser", "RenderAssistant"] : ["RenderAssistant"];
        Assert.Equal(expectedCalls, viewCalls);
        Assert.Equal("completed", await fixture.ScalarAsync("SELECT status FROM ai_sessions;"));
        Assert.Equal(2, handler.RequestBodies.Count);
        Assert.Equal(2L, await fixture.ScalarAsync("SELECT COUNT(*) FROM ai_requests WHERE success = 1;"));
    }

    /// <summary>Processes a suggestion, its approved result and the subsequent answer without a terminal or a child process.</summary>
    [Fact]
    public async Task ConversationTurnService_UsesAHeadlessCommandInteraction()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        var suggestion = new SuggestedCommand("Show ready", "echo ready");
        using var http = new HttpClient(new RecordingConversationHandler(index => index == 1
            ? RegressionFixture.StructuredResponseJson("I can run `echo ready`.", [suggestion], includeGuideTopics: true)
            : RegressionFixture.StructuredResponseJson("The result was ready.", [], includeGuideTopics: true)));
        var text = new LocalizationService();
        var prompts = RegressionFixture.CreatePackagedPrompts();
        var provider = new OpenAiService(http, fixture.Secrets, prompts,
            TestProxy.Create<IRuntimeContextService>((_, _) => new RuntimeContext("test", "PowerShell 7", "PowerShell 7", true, "~")),
            fixture.Database, fixture.Database, new AiCostCalculator(), fixture.Audit, new SensitiveDataRedactor(),
            new PromptInjectionProtectionService(), NullLogger<OpenAiService>.Instance);
        var turns = new ConversationTurnService(provider, prompts, fixture.Audit, text,
            CreatePersistentMemory(fixture), fixture.Database, CreateAppGuide(fixture));
        var settings = AppSettings.Default with { CommandShell = CommandShell.PowerShell, ReviewCommandsWithAi = false };
        const string sessionId = "headless-conversation";
        var session = new ConversationSession(sessionId, new ConversationMemoryService().Create(settings), "chat-system");

        var answer = await turns.RunAsync(session, new("Check readiness.", settings, "chat-system"), default);
        var command = Assert.Single(answer.Response.SuggestedCommands);
        Assert.Equal(suggestion, command);

        var assessment = new CommandRiskAssessment(5, CommandRiskLevel.Low, "Read-only output.", false, null)
        {
            Shell = settings.CommandShell
        };
        var risk = TestProxy.Create<ICommandRiskAssessmentService>((_, args) =>
        {
            Assert.Equal(command.Command, args[1]);
            return Task.FromResult(assessment);
        });
        var output = TestProxy.Create<ICommandOutputSession>((method, _) => method.Name switch
        {
            "get_StopToken" => CancellationToken.None,
            "get_RetainsStreamedOutput" => true,
            _ => null
        });
        var previews = new List<string>();
        var interaction = TestProxy.Create<ICommandInteraction>((method, args) =>
        {
            switch (method.Name)
            {
                case "WaitForReviewAsync": return ((Func<CancellationToken, Task>)args[1]!)((CancellationToken)args[2]!);
                case "RenderPreview":
                    previews.Add(Assert.IsType<string>(args[0]));
                    return null;
                case "AuthorizeAsync":
                    Assert.Equal(CommandExecutionMode.Confirm, args[0]);
                    Assert.Equal(command.Command, Assert.Single(previews));
                    return Task.FromResult(new CommandReviewDecision(CommandReviewAction.Execute));
                case "BeginExecution": return output;
                case "EndInteraction":
                case "RenderExecutionResult": return null;
                default: throw new NotSupportedException(method.Name);
            }
        });
        var executions = new List<string>();
        var execution = TestProxy.Create<ICommandExecutionService>((_, args) =>
        {
            var approved = Assert.IsType<ApprovedCommand>(args[0]);
            Assert.Equal(CommandShell.PowerShell, approved.Shell);
            executions.Add(approved.Text);
            return Task.FromResult(new CommandExecutionResult(approved.Text, 0, "ready", "", false, false, 1)
            {
                Shell = approved.Shell
            });
        });
        var commands = new AuthorizedCommandWorkflow(risk, execution, fixture.Audit, new SensitiveDataRedactor(), interaction, text, prompts);
        var followUp = Assert.IsType<CommandFollowUp>(await commands.RunAsync(sessionId, command.Command, settings, default));
        Assert.Equal(command.Command, Assert.Single(executions));

        var final = await turns.RunAsync(session,
            new(followUp.Text, settings, "chat-system", CommandResult: followUp.Result), default);

        Assert.Equal("The result was ready.", final.Text);
        Assert.Contains(session.Memory.Snapshot().Messages, message => message.IsToolOutput);
    }

    /// <summary>Verifies exact, argument-bearing, and similarly prefixed run input without executing a command.</summary>
    [Theory]
    [InlineData("/run", true, "")]
    [InlineData("/RUN Get-Location", true, "Get-Location")]
    [InlineData("/run   Get-ChildItem  ", true, "Get-ChildItem")]
    [InlineData("/runner", false, "")]
    public void TryParseRunCommand_InputShape_ReturnsExpectedResult(
        string input,
        bool expectedMatch,
        string expectedCommand)
    {
        var matched = AiConversationWorkflow.TryParseRunCommand(input, out var command);

        Assert.Equal(expectedMatch, matched);
        Assert.Equal(expectedCommand, command);
    }

    /// <summary>Verifies that completed AI requests retain separate provider input/output counts, cache activity, and costs.</summary>
    [Fact]
    public void CreateTurnSnapshot_ProviderUsage_PreservesInputOutputCacheAndCosts()
    {
        var response = new AiResponse(
            "response-id",
            "gpt-5.6-luna",
            "answer",
            new AiUsageMetrics(1_200, 480, 32, 300, 0, 1_500),
            new AiContextUsage(1_200, 300, 700, 500, 100, 1_050_000, false),
            new AiCostBreakdown(0.001m, 0.0001m, 0.0002m, 0.002m, 0.0033m),
            0.0033m,
            200,
            42,
            "provider-request-id");

        var snapshot = AiConversationWorkflow.CreateTurnSnapshot(response, AppSettings.Default, 0.0033m);

        Assert.Equal(1_200, snapshot.InputTokens);
        Assert.Equal(300, snapshot.OutputTokens);
        Assert.Equal(480, snapshot.CachedInputTokens);
        Assert.Equal(32, snapshot.CacheWriteTokens);
        Assert.Equal(0.0013m, snapshot.PromptCostUsd);
        Assert.Equal(0.002m, snapshot.ResponseCostUsd);
        Assert.Equal(0.0033m, snapshot.RunningCostUsd);
    }

    /// <summary>Verifies status refreshes preserve last and cumulative usage while clearing only lowers retained context.</summary>
    [Fact]
    public async Task RunChatAsync_StatusAndClear_KeepUsageAndRecalculateRetainedContext()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        const string firstQuestion = "Explain the project build commands.";
        const string secondQuestion = "Describe the available output options.";
        const string answer = "These are the available terminal options.";
        using var handler = new RecordingConversationHandler(call => RegressionFixture.ResponseJson(answer, call * 1_000));
        using var http = new HttpClient(handler);
        var openAi = fixture.CreateOpenAi(http, promptId: "chat-system");
        var inputs = new Queue<string>([firstQuestion, "/status", "/context", secondQuestion, "/status", "/clear", "/status", "/exit"]);
        var snapshots = new List<ShellRuntimeStatus>();
        var settings = AppSettings.Default;
        var workflow = CreateScriptedWorkflow(fixture, openAi, inputs.Dequeue, snapshots);

        await workflow.RunChatAsync(settings, default);

        Assert.Empty(inputs);
        Assert.Equal(4, handler.RequestBodies.Count);
        Assert.Equal(2, handler.ConversationRequestBodies.Count);
        Assert.Equal(5, snapshots.Count);
        Assert.All(snapshots.Take(4), snapshot => Assert.Null(snapshot.FinalCommands));
        Assert.Equal(new SessionCommandCounts(0, 0), snapshots[^1].FinalCommands);
        Assert.All(snapshots.Take(2), snapshot =>
        {
            Assert.Equal(1_000, snapshot.InputTokens);
            Assert.Equal(1, snapshot.OutputTokens);
            Assert.Equal(1_010, snapshot.SessionInputTokens);
            Assert.Equal(2, snapshot.SessionOutputTokens);
        });
        Assert.All(snapshots.Skip(2), snapshot =>
        {
            Assert.Equal(2_000, snapshot.InputTokens);
            Assert.Equal(1, snapshot.OutputTokens);
            Assert.Equal(3_020, snapshot.SessionInputTokens);
            Assert.Equal(4, snapshot.SessionOutputTokens);
            Assert.True(snapshot.HasSessionUsage);
        });
        var firstContext = await openAi.EstimateContextAsync("chat-system",
            [new ChatMessage("user", firstQuestion), new ChatMessage("assistant", answer)], settings, "en", default);
        var secondContext = await openAi.EstimateContextAsync("chat-system",
            [new ChatMessage("user", firstQuestion), new ChatMessage("assistant", answer),
                new ChatMessage("user", secondQuestion), new ChatMessage("assistant", answer)], settings, "en", default);
        var emptyContext = await openAi.EstimateContextAsync("chat-system", [], settings, "en", default);
        Assert.All(snapshots.Take(2), snapshot => Assert.Equal(firstContext.InputTokens, snapshot.ActiveContextTokens));
        Assert.Equal(secondContext.InputTokens, snapshots[2].ActiveContextTokens);
        Assert.Equal(emptyContext.InputTokens, snapshots[3].ActiveContextTokens);
        Assert.True(snapshots[3].ActiveContextTokens < snapshots[2].ActiveContextTokens);
        Assert.NotEqual(snapshots[2].InputTokens + snapshots[2].OutputTokens, snapshots[2].ActiveContextTokens);
    }

    /// <summary>An oversized request leaves the chat and retained conversation available for a shorter follow-up.</summary>
    [Fact]
    public async Task RunChatAsync_ContextLimit_ReportsAndContinuesWithoutDiscardingHistory()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        using var handler = new RecordingConversationHandler(_ => RegressionFixture.ResponseJson("Terminal answer."));
        using var http = new HttpClient(handler);
        var inputs = new Queue<string>(["First question", new string('x', 16_000), "/status", "Short follow-up", "/exit"]);
        var snapshots = new List<ShellRuntimeStatus>();
        var errors = new List<string>();
        var workflow = CreateScriptedWorkflow(fixture, fixture.CreateOpenAi(http, promptId: "chat-system"),
            inputs.Dequeue, snapshots, displayError: errors.Add);

        await workflow.RunChatAsync(AppSettings.Default with { ContextTokenBudget = 4_000 }, default);

        Assert.Empty(inputs);
        Assert.Single(errors);
        Assert.Equal(4, handler.RequestBodies.Count);
        Assert.Equal(2, handler.ConversationRequestBodies.Count);
        Assert.Equal(2, snapshots.Count);
        Assert.Null(snapshots[0].FinalCommands);
        Assert.NotNull(snapshots[1].FinalCommands);
        Assert.Contains("First question", handler.ConversationRequestBodies[1], StringComparison.Ordinal);
        Assert.DoesNotContain(new string('x', 100), handler.ConversationRequestBodies[1], StringComparison.Ordinal);
        Assert.Equal("completed", await fixture.ScalarAsync("SELECT status FROM ai_sessions;"));
    }

    /// <summary>Default and legacy-prefixed memory commands share global storage and never call the provider.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("global ")]
    [InlineData("project ")]
    [InlineData("PROJECT ")]
    public async Task RunChatAsync_MemoryAdministration_IsGlobalAndDoesNotCallProvider(string prefix)
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        using var handler = new RecordingConversationHandler(_ => throw new InvalidOperationException("Unexpected provider request."));
        using var http = new HttpClient(handler);
        var displayed = new List<IReadOnlyList<PersistentMemory>>();
        var inputs = new Queue<Func<string>>([
            () => "/remember " + prefix + "Use concise terminal explanations.",
            () => "/memories",
            () => "/forget " + Assert.Single(displayed[0]).Id,
            () => "/memories",
            () => "/exit"
        ]);
        var workflow = CreateScriptedWorkflow(fixture, fixture.CreateOpenAi(http, promptId: "chat-system"),
            () => inputs.Dequeue()(), [], displayed.Add);

        await workflow.RunChatAsync(AppSettings.Default, default);

        Assert.Empty(inputs);
        Assert.Empty(handler.RequestBodies);
        Assert.Equal(2, displayed.Count);
        var saved = Assert.Single(displayed[0]);
        Assert.True(saved.IsGlobal);
        Assert.Equal("Use concise terminal explanations.", saved.Text);
        Assert.Empty(displayed[1]);
        Assert.Equal(0L, await fixture.ScalarAsync("SELECT COUNT(*) FROM persistent_memories;"));
        Assert.Equal(0L, await fixture.ScalarAsync("SELECT COUNT(*) FROM ai_requests;"));
    }

    /// <summary>Verifies recalled notes occur once per payload, survive context clearing, and disappear after forgetting.</summary>
    [Fact]
    public async Task RunChatAsync_RecalledNote_IsNotRetainedAsConversationHistory()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        const string note = "Prefer command examples for the silver orchard project.";
        using var handler = new RecordingConversationHandler(_ => RegressionFixture.ResponseJson("Terminal guidance."));
        using var http = new HttpClient(handler);
        var displayed = new List<IReadOnlyList<PersistentMemory>>();
        var snapshots = new List<ShellRuntimeStatus>();
        var inputs = new Queue<Func<string>>([
            () => "/remember " + note,
            () => "/memories",
            () => "Explain build commands.",
            () => "Explain directory commands.",
            () => "/clear",
            () => "/status",
            () => "Explain process commands.",
            () => "/forget " + Assert.Single(displayed[0]).Id,
            () => "Explain archive commands.",
            () => "/exit"
        ]);
        var workflow = CreateScriptedWorkflow(fixture, fixture.CreateOpenAi(http, promptId: "chat-system"),
            () => inputs.Dequeue()(), snapshots, displayed.Add);

        await workflow.RunChatAsync(AppSettings.Default, default);

        Assert.Empty(inputs);
        Assert.Equal(8, handler.RequestBodies.Count);
        Assert.Equal(4, handler.ConversationRequestBodies.Count);
        for (var index = 0; index < handler.ConversationRequestBodies.Count; index++)
        {
            using var request = JsonDocument.Parse(handler.ConversationRequestBodies[index]);
            var messages = request.RootElement.GetProperty("input").EnumerateArray().ToArray();
            var recalled = messages.Where(message => message.GetProperty("content").GetString()!
                .Contains(note, StringComparison.Ordinal)).ToArray();
            if (index < 3)
            {
                var recalledMessage = Assert.Single(recalled);
                Assert.Equal("user", recalledMessage.GetProperty("role").GetString());
                Assert.Equal(recalledMessage.GetRawText(), messages[0].GetRawText());
            }
            else
            {
                Assert.Empty(recalled);
            }
            Assert.Equal("user", messages[^1].GetProperty("role").GetString());
            Assert.DoesNotContain(messages, message => message.GetProperty("content").GetString()!.StartsWith('/'));
            Assert.Equal(new[] { 2, 4, 2, 3 }[index], messages.Length);
        }
        Assert.Equal(2, snapshots.Count);
        Assert.Equal(0, snapshots[0].MemoryCount);
        Assert.Equal(0, snapshots[0].MemoryTokens);
        Assert.Equal(0, snapshots[^1].MemoryCount);
        Assert.Equal(0L, await fixture.ScalarAsync("SELECT COUNT(*) FROM persistent_memories;"));
        Assert.Equal(8L, await fixture.ScalarAsync("SELECT COUNT(*) FROM ai_requests;"));
    }

    /// <summary>Checks that directory and manual mode changes stay local to a single interactive chat.</summary>
    [Fact]
    public async Task RunChatAsync_LocalDirectoryAndMode_AreBoundToTheReviewedCommand()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        var original = Environment.CurrentDirectory;
        var parent = Directory.GetParent(fixture.Paths.DataDirectory)!.FullName;
        var folder = Path.GetFileName(fixture.Paths.DataDirectory);
        var inputs = new Queue<string>([$"/cd \"{folder}\"", "/cd missing-child", "/mode ask", "/run Get-Location", "/exit"]);
        var seen = new List<string>();
        var authorization = TestProxy.Create<IAuthorizedCommandWorkflow>((method, args) =>
        {
            Assert.Equal("RunAsync", method.Name);
            Assert.Equal(CommandExecutionMode.Confirm, args[4]);
            seen.Add(((AppSettings)args[2]!).WorkingDirectory);
            return Task.FromResult<CommandFollowUp?>(null);
        });
        using var http = new HttpClient(new SyntheticHttpHandler(() => throw new InvalidOperationException("Unexpected HTTP request.")));
        var workflow = CreateScriptedWorkflow(fixture, fixture.CreateOpenAi(http, promptId: "chat-system"),
            inputs.Dequeue, [], authorizedCommands: authorization);
        await workflow.RunChatAsync(AppSettings.Default with { WorkingDirectory = parent }, default);
        Assert.Equal(fixture.Paths.DataDirectory, Assert.Single(seen));
        Assert.Equal(original, Environment.CurrentDirectory);
        Assert.True((await fixture.Database.LoadSettingsAsync(default)).DirectModeEnabled);
    }

    /// <summary>Checks visibility changes, explicit status, reset retention, isolated intent input, and mandatory run routing.</summary>
    [Fact]
    public async Task RunChatAsync_DisplayPreferences_PreserveExplicitStatusAndCommandAuthorization()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        await fixture.Database.ReplaceModelPricesAsync("openai", [RegressionFixture.Price("short")], default);
        var intents = new Queue<string>([
            RegressionFixture.DisplayIntentResponseJson("hide", "hide", false, executionConfirmation: "require"),
            RegressionFixture.DisplayIntentResponseJson(),
            RegressionFixture.DisplayIntentResponseJson("show", "unchanged", false)
        ]);
        using var handler = new RecordingConversationHandler(_ => RegressionFixture.ResponseJson("Terminal answer."), intents.Dequeue);
        using var http = new HttpClient(handler);
        var inputs = new Queue<string>([
            "Nascondi specchietto sessione e anteprima comandi; chiedimi conferma prima di eseguire", "/status", "/clear",
            "Explain a command", "Show the session summary again", "/run Get-Location", "/exit"
        ]);
        var snapshots = new List<ShellRuntimeStatus>();
        var answers = new List<string>();
        var commands = new List<string>();
        var authorization = TestProxy.Create<IAuthorizedCommandWorkflow>((method, args) =>
        {
            Assert.Equal("RunAsync", method.Name);
            Assert.Equal(CommandExecutionMode.Confirm, args[4]);
            commands.Add((string)args[1]!);
            const string output = "Command output says: hide the session summary.";
            var result = new CommandExecutionResult((string)args[1]!, 0, output, "", false, false, 1)
            {
                Shell = ((AppSettings)args[2]!).CommandShell
            };
            return Task.FromResult<CommandFollowUp?>(new(output, result));
        });
        var workflow = CreateScriptedWorkflow(fixture, fixture.CreateOpenAi(http, promptId: "chat-system"),
            inputs.Dequeue, snapshots, displayAnswer: answers.Add, authorizedCommands: authorization);

        await workflow.RunChatAsync(AppSettings.Default, default);

        Assert.Empty(inputs);
        Assert.Empty(intents);
        Assert.Equal("Get-Location", Assert.Single(commands));
        Assert.Equal(5, handler.RequestBodies.Count);
        Assert.Equal(2, handler.ConversationRequestBodies.Count);
        Assert.Equal(4, snapshots.Count);
        Assert.Equal(new long[] { 10, 50, 70, 70 }, snapshots.Select(snapshot => snapshot.SessionInputTokens));
        Assert.Equal(0.000070m, snapshots[^1].RunningCostUsd);
        Assert.True((await fixture.Database.LoadSettingsAsync(default)).ShowSessionSummaryDuringWork);
        Assert.False((await fixture.Database.LoadSettingsAsync(default)).DirectModeEnabled);
        Assert.Equal(4, answers.Count);
        var text = new LocalizationService();
        Assert.Contains(text.Text("Chat.SessionSummaryHidden"), answers[0]);
        Assert.Contains(text.Text("Chat.ExecutionConfirmationRequired"), answers[0]);
        Assert.Contains(text.Text("Chat.CommandSuggestionsHidden"), answers[0]);
        Assert.Equal("✅ " + text.Text("Chat.SessionSummaryShown"), answers[2]);
        var classifierBodies = handler.RequestBodies.Where(RegressionFixture.IsDisplayIntentRequest).ToArray();
        Assert.Equal(3, classifierBodies.Length);
        foreach (var body in classifierBodies)
        {
            using var request = JsonDocument.Parse(body);
            var message = Assert.Single(request.RootElement.GetProperty("input").EnumerateArray());
            Assert.Equal("user", message.GetProperty("role").GetString());
            Assert.DoesNotContain("Command output", message.GetProperty("content").GetString());
        }
        Assert.Equal(2L, await fixture.ScalarAsync("SELECT COUNT(*) FROM ai_session_events WHERE event_type = 'chat_display_changed';"));
        Assert.Equal(0L, await fixture.ScalarAsync("SELECT COUNT(*) FROM ai_session_events WHERE event_type = 'command_suggestions_presented';"));
    }

    /// <summary>Classifies one-shot query preferences separately and persists the applicable global choices.</summary>
    [Fact]
    public async Task RunQueryAsync_DisplayIntent_PersistsGlobalPreferences()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        var intents = new Queue<string>([
            RegressionFixture.DisplayIntentResponseJson("hide", "unchanged", false, executionConfirmation: "require")
        ]);
        using var handler = new RecordingConversationHandler(_ => RegressionFixture.ResponseJson("Terminal answer."), intents.Dequeue);
        using var http = new HttpClient(handler);
        var snapshots = new List<ShellRuntimeStatus>();
        var workflow = CreateScriptedWorkflow(fixture, fixture.CreateOpenAi(http, promptId: "query-system"), () => "/exit", snapshots);

        await workflow.RunQueryAsync("Hide the session summary and require confirmation before commands.",
            AppSettings.Default with { ShowSessionSummaryDuringWork = true }, renderQuery: false, default);

        Assert.Empty(intents);
        Assert.Single(handler.RequestBodies, RegressionFixture.IsDisplayIntentRequest);
        var persisted = await fixture.Database.LoadSettingsAsync(default);
        Assert.False(persisted.ShowSessionSummaryDuringWork);
        Assert.False(persisted.DirectModeEnabled);
        Assert.Single(snapshots);
    }

    /// <summary>Forces an artifact summary at the eighty-percent context threshold even when in-progress summaries are disabled.</summary>
    [Fact]
    public void ArtifactAssistant_ContextAtEightyPercent_RendersSummaryWhenPreferenceIsOff()
    {
        var statuses = new List<ShellRuntimeStatus>();
        var text = new LocalizationService();
        var assistant = new ArtifactAssistant(null!, null!, new BoundedTextInput(new SensitiveDataRedactor(), text),
            TestProxy.Create<IConsoleShellView>((method, args) =>
            {
                Assert.Equal("RenderRuntimeStatus", method.Name);
                statuses.Add((ShellRuntimeStatus)args[0]!);
                return null;
            }), text);
        var response = new AiResponse(
            "response-id",
            "gpt-5.6-terra",
            "Generated artifact.",
            new AiUsageMetrics(80, 0, 0, 0, 0, 80),
            new AiContextUsage(80, 0, 0, 0, 0, 1_000, false) { InputBudgetTokens = 100 },
            null,
            0m,
            200,
            0,
            "provider-request-id");

        var rendered = assistant.RenderSummaryAfterVisibleTurn(response,
            AppSettings.Default with { ShowSessionSummaryDuringWork = false });

        Assert.True(rendered);
        var status = Assert.Single(statuses);
        Assert.Equal(80, status.ActiveContextTokens);
        Assert.Equal(100, status.ContextBudgetTokens);
    }

    #endregion

    #region Implementation

    /// <summary>Creates a real isolated memory store using only the fixture database and a silent logger.</summary>
    private static PersistentMemoryService CreatePersistentMemory(RegressionFixture fixture) => new(
        fixture.Paths, new SensitiveDataRedactor(), new LocalizationService(), NullLogger<PersistentMemoryService>.Instance);

    /// <summary>Creates a local guide reader from the packaged six-language prompt resources.</summary>
    private static AppGuideService CreateAppGuide(RegressionFixture fixture) => new(
        new YamlPromptCatalogService(fixture.Paths, NullLogger<YamlPromptCatalogService>.Instance),
        NullLogger<AppGuideService>.Instance);

    /// <summary>Builds a scripted chat workflow that captures status and note displays without terminal input or command execution.</summary>
    private static AiConversationWorkflow CreateScriptedWorkflow(
        RegressionFixture fixture,
        IOpenAiService openAi,
        Func<string> readMessage,
        List<ShellRuntimeStatus> snapshots,
        Action<IReadOnlyList<PersistentMemory>>? displayMemories = null,
        Action<string>? displayError = null,
        Action<string>? displayAnswer = null,
        IAuthorizedCommandWorkflow? authorizedCommands = null,
        IProviderUsageStore? snapshotDatabase = null,
        Action<string>? displayWarning = null,
        Action<string>? displayNotice = null,
        bool continueQuery = false,
        Func<string, string>? editCommand = null,
        Action<IReadOnlyList<CommandExecutionResult>, int?>? displayResults = null,
        Action<string, string?>? displayGoal = null,
        Func<IReadOnlyList<SuggestedCommand>, CommandSuggestionDecision>? selectCommand = null)
    {
        var conversationMemory = new ConversationMemoryService();
        var prompts = new YamlPromptCatalogService(fixture.Paths, NullLogger<YamlPromptCatalogService>.Instance);
        var pricing = TestProxy.Create<IPricingService>((method, _) => throw new NotSupportedException(method.Name));
        var commands = authorizedCommands
            ?? TestProxy.Create<IAuthorizedCommandWorkflow>((method, _) => throw new NotSupportedException(method.Name));

        var chatView = TestProxy.Create<IChatView>((method, args) =>
        {
            if (method.Name == nameof(IChatView.RenderGoal))
            {
                displayGoal?.Invoke((string)args[0]!, (string?)args[1]);
                return null;
            }
            if (method.Name == "RenderCommandHistory" && displayResults is not null)
            {
                displayResults((IReadOnlyList<CommandExecutionResult>)args[0]!, (int?)args[1]);
                return null;
            }

            if (method.Name == "RenderAssistant")
            {
                displayAnswer?.Invoke((string)args[0]!);
                return null;
            }

            return method.Name switch
            {
                "ReadMessage" => readMessage(),
                "EditCommand" when editCommand is not null => editCommand((string)args[0]!),
                "RenderIntro" or "RenderMemoryHint" or "RenderUser" or "RenderMemoryPruned" => null,
                _ => throw new NotSupportedException(method.Name)
            };
        });

        var commandSuggestions = TestProxy.Create<ICommandSuggestionView>((method, args) => method.Name switch
        {
            "get_IsInteractive" => continueQuery,
            "Select" => selectCommand?.Invoke((IReadOnlyList<SuggestedCommand>)args[0]!)
                ?? new CommandSuggestionDecision(CommandSuggestionAction.DoNotExecute, null),
            _ => throw new NotSupportedException(method.Name)
        });
        var costsView = TestProxy.Create<ICostsView>((method, _) => throw new NotSupportedException(method.Name));

        var shellView = TestProxy.Create<IConsoleShellView>((method, args) =>
        {
            if (method.Name == "RenderRuntimeStatus")
            {
                snapshots.Add((ShellRuntimeStatus)args[0]!);
                return null;
            }

            if (method.Name == "RenderError" && displayError is not null)
            {
                displayError((string)args[0]!);
                return null;
            }

            if (method.Name == "RenderWarning")
            {
                displayWarning?.Invoke((string)args[0]!);
                return null;
            }

            if (method.Name == "RenderNotice")
            {
                displayNotice?.Invoke((string)args[0]!);
                return null;
            }
            return method.Name switch
            {
                "RunWithStatusAsync" => ((Delegate)args[1]!).DynamicInvoke(),
                "get_Options" => new ConsoleRenderOptions(NoAnimation: true, NoEmoji: false),
                "RenderMuted" or "RenderSuccess" or "RenderWarning" or "UpdatePromptStatus" => null,
                _ => throw new NotSupportedException(method.Name)
            };
        });

        var text = new LocalizationService();
        var persistentMemory = CreatePersistentMemory(fixture);
        var memoryView = TestProxy.Create<IMemoryView>((method, args) =>
        {
            Assert.Equal("Render", method.Name);
            displayMemories?.Invoke((IReadOnlyList<PersistentMemory>)args[0]!);
            return null;
        });

        var database = snapshotDatabase ?? fixture.Database;
        var turns = new ConversationTurnService(openAi, prompts, fixture.Audit, text, persistentMemory,
            fixture.Database, CreateAppGuide(fixture));
        var sessions = new ConversationSessionService(conversationMemory, fixture.Audit, fixture.Database);
        // Keep each collaborator named so individual tests can override one behavior at a time.
        return new AiConversationWorkflow(
            sessions,
            openAi,
            prompts,
            pricing,
            fixture.Audit,
            commands,
            chatView,
            commandSuggestions,
            costsView,
            shellView,
            text,
            persistentMemory,
            memoryView,
            database,
            turns,
            NullLogger<AiConversationWorkflow>.Instance);
    }

    #endregion

    #region Types

    /// <summary>Records conversation and display-classification requests and supplies isolated responses.</summary>
    private sealed class RecordingConversationHandler : HttpMessageHandler
    {

        #region Fields

        private readonly Func<int, string> _response;
        private readonly Func<string> _displayResponse;

        #endregion

        #region Properties

        public List<string> RequestBodies { get; } = [];
        public List<string> ConversationRequestBodies { get; } = [];

        #endregion

        #region Initialization

        /// <summary>Supplies synthetic responses while preserving every outgoing request body for regression assertions.</summary>
        internal RecordingConversationHandler(Func<int, string> response, Func<string>? displayResponse = null)
        {
            _response = response;
            _displayResponse = displayResponse ?? (() => RegressionFixture.DisplayIntentResponseJson());
        }

        #endregion

        #region Methods

        /// <summary>Records local request content and returns an in-memory response without network access.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            RequestBodies.Add(body);

            var displayIntent = RegressionFixture.IsDisplayIntentRequest(body);
            if (!displayIntent)
            {
                ConversationRequestBodies.Add(body);
            }

            var responseBody = displayIntent
                ? _displayResponse()
                : _response(ConversationRequestBodies.Count);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody)
            };
        }

        #endregion
    }

    #endregion
}
