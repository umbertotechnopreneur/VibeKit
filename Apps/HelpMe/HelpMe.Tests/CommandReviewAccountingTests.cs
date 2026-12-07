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


using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using HelpMe.Models;
using HelpMe.Services;

namespace HelpMe.Tests;

/// <summary>Verifies command review accounting behavior.</summary>
public sealed class CommandReviewAccountingTests
{

    #region Methods

    /// <summary>Counts successful and rejected AI review contracts in the parent flow without closing or relabeling it.</summary>
    [Theory]
    [InlineData(15, true)]
    [InlineData(-1, false)]
    public async Task Review_RecordsCostAndUsageInOwningFlow(int score, bool accepted)
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        await fixture.Database.ReplaceModelPricesAsync("openai", [RegressionFixture.Price("short")], default);
        await fixture.Audit.StartSessionAsync("owner-flow", "chat", AppSettings.Default, null, default);
        var statusBefore = await fixture.ScalarAsync("SELECT status FROM ai_sessions WHERE id = 'owner-flow';");
        var body = JsonNode.Parse(RegressionFixture.ResponseJson(inputTokens: 25))!;
        body["output"]![0]!["content"]![0]!["text"] =
            $$"""{"score":{{score}},"level":"low","description_markdown":"Read-only review.","explanation_markdown":"Reports the local time."}""";
        using var http = new HttpClient(new SyntheticHttpHandler(() => new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(body.ToJsonString())
        }));
        var reviewer = new CommandRiskAssessmentService(fixture.CreateOpenAi(http, promptId: "command-risk"),
            fixture.Secrets, new SensitiveDataRedactor(), NullLogger<CommandRiskAssessmentService>.Instance);

        var assessment = await reviewer.AssessAsync("owner-flow", "Get-Location", true, AppSettings.Default, "en", default);

        Assert.Equal(accepted, assessment.UsedAi);
        Assert.Equal(accepted, assessment.CanRunDirect);
        Assert.Equal(1L, await fixture.ScalarAsync("SELECT COUNT(*) FROM ai_sessions;"));
        Assert.Equal(statusBefore, await fixture.ScalarAsync("SELECT status FROM ai_sessions WHERE id = 'owner-flow';"));
        Assert.Equal("chat", await fixture.ScalarAsync("SELECT kind FROM ai_sessions WHERE id = 'owner-flow';"));
        Assert.Equal("owner-flow", await fixture.ScalarAsync("SELECT conversation_id FROM ai_requests WHERE prompt_id = 'command-risk';"));
        var accounting = await fixture.Database.GetSessionAccountingAsync("owner-flow", default);
        Assert.Equal(25, accounting.Usage.InputTokens);
        Assert.Equal(1, accounting.Usage.OutputTokens);
        Assert.Equal(0.000025m, accounting.EstimatedCostUsd);
    }

    #endregion
}
