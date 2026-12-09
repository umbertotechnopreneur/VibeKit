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

namespace HelpMe.Tests;

/// <summary>Verifies session cost behavior.</summary>
public sealed class SessionCostTests
{

    #region Methods

    /// <summary>Counts results, declined approvals, and interrupted processes once in the selected session.</summary>
    [Fact]
    public async Task SessionCommandCounts_SeparatesFinishedAndCancelledCommands()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        foreach (var session in new[] { "chat", "other" })
        {
            await fixture.Audit.StartSessionAsync(session, "chat", AppSettings.Default, null, default);
            await fixture.Audit.RecordAsync("command_authorization", "approved", session, new { }, default);
            await fixture.Audit.AppendSessionEventAsync(session, "command_output", new { Cancelled = false }, default);
        }
        await fixture.Audit.RecordAsync("command_authorization", "blocked", "chat", new { }, default);
        await fixture.Audit.RecordAsync("command_authorization", "denied", "chat", new { }, default);
        await fixture.Audit.AppendSessionEventAsync("chat", "command_output", new { Cancelled = true }, default);
        await fixture.Audit.AppendSessionEventAsync("chat", "command_interrupted", new { }, default);
        await fixture.Audit.AppendSessionEventAsync("chat", "command_completed", new { Cancelled = false }, default);
        await fixture.Audit.AppendSessionEventAsync("chat", "command_completed", new { Cancelled = true }, default);
        await fixture.Audit.AppendSessionEventAsync("chat", "command_suggestion_declined", new { count = 3 }, default);

        Assert.Equal(new SessionCommandCounts(2, 4), await fixture.Database.GetSessionCommandCountsAsync("chat", default));
        Assert.Equal(new SessionCommandCounts(1, 0), await fixture.Database.GetSessionCommandCountsAsync("other", default));
    }

    /// <summary>Verifies all priced calls, including a billed failure, contribute once and other sessions remain separate.</summary>
    [Fact]
    public async Task GetSessionAccountingAsync_PricedCalls_SumsOnlyRequestedSession()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        await fixture.Database.AppendAiRequestAsync(CreateRequest("guide-session", 0.012345m), default);
        await fixture.Database.AppendAiRequestAsync(CreateRequest("guide-session", 0.006789m), default);
        await fixture.Database.AppendAiRequestAsync(CreateRequest("guide-session", 0.004321m, succeeded: false), default);
        await fixture.Database.AppendAiRequestAsync(CreateRequest("other-session", 50m), default);
        await fixture.Database.AppendAiRequestAsync(CreateRequest("other-session", null), default);

        var accounting = await fixture.Database.GetSessionAccountingAsync("guide-session", default);

        Assert.Equal(0.023455m, accounting.EstimatedCostUsd);
        Assert.Equal(36, accounting.Usage.InputTokens);
        Assert.Equal(36, accounting.Usage.TotalTokens);
    }

    /// <summary>Verifies any unpriced successful or billed failed call makes the session total unavailable.</summary>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 12)]
    [InlineData(false, 12)]
    public async Task GetSessionAccountingAsync_UnpricedChargedCall_ReturnsUnknown(bool succeeded, long totalTokens)
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        await fixture.Database.AppendAiRequestAsync(CreateRequest("guide-session", 0.01m), default);
        await fixture.Database.AppendAiRequestAsync(CreateRequest("guide-session", null, succeeded, totalTokens), default);

        var accounting = await fixture.Database.GetSessionAccountingAsync("guide-session", default);

        Assert.Null(accounting.EstimatedCostUsd);
        Assert.Equal(12 + totalTokens, accounting.Usage.TotalTokens);
    }

    /// <summary>Verifies a failure without usage cannot obscure a known session total or invent a charge.</summary>
    [Fact]
    public async Task GetSessionAccountingAsync_NonbillableFailure_PreservesKnownCost()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        await fixture.Database.AppendAiRequestAsync(CreateRequest("guide-session", null, succeeded: false, totalTokens: 0), default);

        Assert.Equal(0m, (await fixture.Database.GetSessionAccountingAsync("guide-session", default)).EstimatedCostUsd);

        await fixture.Database.AppendAiRequestAsync(CreateRequest("guide-session", 0.012345m), default);

        Assert.Equal(0.012345m, (await fixture.Database.GetSessionAccountingAsync("guide-session", default)).EstimatedCostUsd);
    }

    /// <summary>Verifies an empty session has zero cost even when another session has unpriced requests.</summary>
    [Fact]
    public async Task GetSessionAccountingAsync_NoCalls_ReturnsZero()
    {
        using var fixture = new RegressionFixture();
        await fixture.Database.InitializeAsync(default);
        await fixture.Database.AppendAiRequestAsync(CreateRequest("other-session", null), default);

        var accounting = await fixture.Database.GetSessionAccountingAsync("empty-session", default);
        Assert.Equal(0m, accounting.EstimatedCostUsd);
        Assert.Equal(0, accounting.Usage.TotalTokens);
    }

    #endregion

    #region Implementation

    /// <summary>Builds a synthetic request ledger row with explicit charge, outcome, and usage for session aggregation.</summary>
    private static AiRequestLog CreateRequest(string sessionId, decimal? cost, bool succeeded = true, long totalTokens = 12)
    {
        var occurredAt = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        return new AiRequestLog(
            Guid.NewGuid().ToString("N"), sessionId, "query-system", occurredAt, occurredAt,
            "example.invalid", "gpt-5.6-terra", "gpt-5.6-terra", "Synthetic question", succeeded ? "Synthetic answer" : null,
            new AiUsageMetrics(totalTokens, 0, 0, 0, 0, totalTokens), cost,
            succeeded || totalTokens > 0 ? 200 : 503, 1, null, null, succeeded, succeeded ? null : "synthetic_error");
    }

    #endregion
}
