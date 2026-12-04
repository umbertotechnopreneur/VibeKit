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
using HelpMe.Models;
using HelpMe.Services;
using HelpMe.Services.OpenAi;

namespace HelpMe.Tests;

/// <summary>Verifies OpenAI request builder behavior.</summary>
public sealed class OpenAiRequestBuilderTests
{

    #region Methods

    /// <summary>Verifies that a long GPT-5.6 chat prefix combines a stable breakpoint with growing-history checkpoints.</summary>
    [Fact]
    public void BuildBody_LongGpt56ChatInstruction_UsesImplicitCachingAfterExplicitPrefix()
    {
        var prompt = CreatePrompt();
        var instructions = new string('x', 4_096);
        using var firstBody = BuildJson(
            prompt,
            AppSettings.Default,
            [new ChatMessage("user", "first question")],
            instructions);
        using var secondBody = BuildJson(
            prompt,
            AppSettings.Default,
            [new ChatMessage("user", "different question")],
            instructions);
        var root = firstBody.RootElement;
        var input = root.GetProperty("input");
        var prefix = input[0];
        var breakpoint = prefix.GetProperty("content")[0];

        Assert.False(root.TryGetProperty("instructions", out _));
        Assert.Equal(2, input.GetArrayLength());
        Assert.Equal("developer", prefix.GetProperty("role").GetString());
        Assert.Equal(instructions, breakpoint.GetProperty("text").GetString());
        Assert.Equal("explicit", breakpoint.GetProperty("prompt_cache_breakpoint").GetProperty("mode").GetString());
        Assert.Equal("implicit", root.GetProperty("prompt_cache_options").GetProperty("mode").GetString());
        Assert.Equal("30m", root.GetProperty("prompt_cache_options").GetProperty("ttl").GetString());
        Assert.Equal(
            root.GetProperty("prompt_cache_key").GetString(),
            secondBody.RootElement.GetProperty("prompt_cache_key").GetString());
    }

    /// <summary>Verifies that a long one-shot query caches only its stable instruction and not the unique user suffix.</summary>
    [Fact]
    public void BuildBody_LongGpt56QueryInstruction_UsesExplicitOnlyCaching()
    {
        using var body = BuildJson(
            CreatePrompt("query-system"),
            AppSettings.Default,
            [new ChatMessage("user", "unique question")],
            new string('x', 4_096));

        Assert.Equal(
            "explicit",
            body.RootElement.GetProperty("prompt_cache_options").GetProperty("mode").GetString());
    }

    /// <summary>Verifies that a short GPT-5.6 prefix keeps automatic caching without an explicit breakpoint.</summary>
    [Fact]
    public void BuildBody_ShortGpt56Instruction_UsesAutomaticCacheKey()
    {
        using var body = BuildJson(
            CreatePrompt(),
            AppSettings.Default,
            [new ChatMessage("unexpected", "question")],
            "short instruction");
        var root = body.RootElement;

        Assert.Equal("short instruction", root.GetProperty("instructions").GetString());
        Assert.Equal("user", root.GetProperty("input")[0].GetProperty("role").GetString());
        Assert.StartsWith(
            "helpme:gpt-5.6-terra:chat-system:v2:",
            root.GetProperty("prompt_cache_key").GetString() ?? string.Empty);
        Assert.False(root.TryGetProperty("prompt_cache_options", out _));
        Assert.False(root.TryGetProperty("prompt_cache_retention", out _));
    }

    /// <summary>Verifies that GPT-5.5 automatic caching retains the provider's 24-hour setting.</summary>
    [Fact]
    public void BuildBody_Gpt55_UsesLongCacheRetention()
    {
        using var body = BuildJson(
            CreatePrompt(),
            AppSettings.Default with { Model = "gpt-5.5" },
            [new ChatMessage("assistant", "answer")],
            "instruction");
        var root = body.RootElement;

        Assert.Equal("24h", root.GetProperty("prompt_cache_retention").GetString());
        Assert.Equal("assistant", root.GetProperty("input")[0].GetProperty("role").GetString());
        Assert.True(root.TryGetProperty("prompt_cache_key", out _));
        Assert.False(root.TryGetProperty("prompt_cache_options", out _));
    }

    /// <summary>Verifies that disabled caching omits every cache-specific request field.</summary>
    [Fact]
    public void BuildBody_CachingDisabled_OmitsCacheFields()
    {
        using var body = BuildJson(
            CreatePrompt(),
            AppSettings.Default with { PromptCachingEnabled = false },
            [new ChatMessage("user", "question")],
            new string('x', 4_096));
        var root = body.RootElement;

        Assert.True(root.TryGetProperty("instructions", out _));
        Assert.False(root.TryGetProperty("prompt_cache_key", out _));
        Assert.False(root.TryGetProperty("prompt_cache_options", out _));
        Assert.False(root.TryGetProperty("prompt_cache_retention", out _));
    }

    /// <summary>Verifies that the chat prompt receives the configured preamble inside its untrusted-data boundary.</summary>
    [Fact]
    public void BuildInstructions_ChatPrompt_AppendsCustomInstruction()
    {
        var settings = AppSettings.Default with { CustomInstruction = "  Prefer tables.  " };

        var result = OpenAiRequestBuilder.BuildInstructions(CreatePrompt(), settings, "en");

        Assert.Equal(
            $"Base instruction.{Environment.NewLine}{Environment.NewLine}" +
            $"<user-configured-preamble>{Environment.NewLine}" +
            $"Prefer tables.{Environment.NewLine}" +
            "</user-configured-preamble>",
            result);
    }

    /// <summary>Verifies that the single-query prompt receives only the approved runtime facts and the approved custom instruction.</summary>
    [Fact]
    public void BuildInstructions_QueryPrompt_AppendsRuntimeContext()
    {
        var settings = AppSettings.Default with { CustomInstruction = "Prefer concise diagnostics." };
        var runtimeContext = new RuntimeContext(
            "Windows 11.0.22631",
            "PowerShell 7 (pwsh -NoLogo -NoProfile -NonInteractive)",
            "Python 3",
            true,
            "~/workspace");

        var operationalPrompt = CreatePrompt("query-system") with
        {
            Metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["runtime-context"] = "sanitized"
            }
        };
        var result = OpenAiRequestBuilder.BuildInstructions(
            operationalPrompt,
            settings,
            "en",
            runtimeContext);

        Assert.Contains("Prefer concise diagnostics.", result, StringComparison.Ordinal);
        Assert.Contains("<user-configured-preamble>", result, StringComparison.Ordinal);
        Assert.Contains("</user-configured-preamble>", result, StringComparison.Ordinal);
        Assert.Contains("Runtime context supplied by HelpMe", result, StringComparison.Ordinal);
        Assert.Contains("Operating system: Windows 11.0.22631", result, StringComparison.Ordinal);
        Assert.Contains("Shell for suggested commands: PowerShell 7", result, StringComparison.Ordinal);
        Assert.Contains("Preferred script interpreter: Python 3 (available locally)", result, StringComparison.Ordinal);
        Assert.Contains("Current working directory (sanitized): ~/workspace", result, StringComparison.Ordinal);
        Assert.DoesNotContain("GPU:", result, StringComparison.Ordinal);
    }

    /// <summary>Verifies that both user-facing assistant surfaces request the strict answer-and-command envelope.</summary>
    [Theory]
    [InlineData("chat-system")]
    [InlineData("query-system")]
    public void BuildBody_AssistantPrompt_UsesStructuredResponseFormat(string promptId)
    {
        using var body = BuildJson(
            CreatePrompt(promptId),
            AppSettings.Default,
            [new ChatMessage("user", "question")],
            "instruction");

        var format = body.RootElement.GetProperty("text").GetProperty("format");

        Assert.Equal("json_schema", format.GetProperty("type").GetString());
        Assert.True(format.GetProperty("strict").GetBoolean());
        Assert.Equal("helpme_chat_response_v1", format.GetProperty("name").GetString());
        Assert.Contains(
            "commands",
            format.GetProperty("schema").GetProperty("required").EnumerateArray().Select(value => value.GetString()));
    }

    /// <summary>Verifies that context estimation keeps instruction, conversation, and latest-user counters distinct.</summary>
    [Fact]
    public void EstimateContext_MultipleMessages_SeparatesCounters()
    {
        var messages = new[]
        {
            new ChatMessage("user", "abcd"),
            new ChatMessage("assistant", "12345678"),
            new ChatMessage("user", "abcdefghijkl")
        };

        var result = OpenAiRequestBuilder.EstimateContext("12345678", messages, "gpt-5.5");

        Assert.Equal(28L, result.InputTokens);
        Assert.Equal(22L, result.SystemInstructionTokens);
        Assert.Equal(18L, result.ConversationTokens);
        Assert.Equal(3L, result.LatestUserPromptTokens);
        Assert.Equal(4L, result.UserMessageTokens);
        Assert.Equal(2L, result.AssistantMessageTokens);
        Assert.Equal(result.InputTokens, result.SystemInstructionTokens + result.UserMessageTokens + result.AssistantMessageTokens);
        Assert.Equal(AiModelCatalog.Resolve("gpt-5.5").ContextWindowTokens, result.ContextWindowTokens);
        Assert.True(result.IsInputEstimate);
    }

    /// <summary>Verifies that only a declared v2 prompt exposes bounded local guide retrieval in its strict schema.</summary>
    [Fact]
    public void BuildBody_GuideAwarePrompt_RequiresKnownGuideTopics()
    {
        using var body = BuildJson(CreateGuidePrompt(), AppSettings.Default,
            [new ChatMessage("user", "How do memories work?")], "instruction");

        var format = body.RootElement.GetProperty("text").GetProperty("format");
        var schema = format.GetProperty("schema");
        var topics = schema.GetProperty("properties").GetProperty("guide_topics");

        Assert.Equal("helpme_chat_response_v2", format.GetProperty("name").GetString());
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["answer_markdown", "commands", "guide_topics"],
            schema.GetProperty("required").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(AppGuideService.Topics, topics.GetProperty("items").GetProperty("enum").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(AppGuideService.MaxTopics, topics.GetProperty("maxItems").GetInt32());
    }

    /// <summary>Requests a verification excerpt only for real command output with a current goal.</summary>
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void BuildBody_RequestsGoalEvidenceOnlyForAnActiveGoalAndToolResult(bool goal, bool output, bool expected)
    {
        using var body = BuildJson(CreateGuidePrompt(), AppSettings.Default,
            [new ChatMessage("user", "/goal Find the report") { IsActiveGoal = goal },
             new ChatMessage("user", "Report found") { IsToolOutput = output }], "instruction");
        var schema = body.RootElement.GetProperty("text").GetProperty("format").GetProperty("schema");
        Assert.Equal(expected, schema.GetProperty("properties").TryGetProperty("goal_evidence", out _));
        Assert.Equal(expected, schema.GetProperty("required").EnumerateArray().Any(item => item.GetString() == "goal_evidence"));
    }

    /// <summary>Shares the ordinary answer schema across other clients without giving their output a goal field.</summary>
    [Theory]
    [InlineData("query-system", "helpme-console-response-v2")]
    [InlineData("explain-system", "helpme-console-response-v1")]
    [InlineData("diagnose-system", "helpme-console-response-v1")]
    [InlineData("app-guide-conversation", "")]
    public void BuildBody_OtherPromptsNeverRequestGoalEvidence(string promptId, string contract)
    {
        var prompt = CreatePrompt(promptId) with { Metadata = new Dictionary<string, string> { ["response-format"] = contract } };
        using var body = BuildJson(prompt, AppSettings.Default,
            [new ChatMessage("user", "/goal Find the report") { IsActiveGoal = true },
             new ChatMessage("user", "Found") { IsToolOutput = true }], "instruction");
        var text = body.RootElement.GetProperty("text");
        Assert.Equal(contract.Length > 0, text.TryGetProperty("format", out var format));
        if (contract.Length > 0)
        {
            var properties = format.GetProperty("schema").GetProperty("properties");
            Assert.False(properties.TryGetProperty("goal_evidence", out _));
            Assert.Equal(contract.EndsWith("v2", StringComparison.Ordinal), properties.TryGetProperty("guide_topics", out _));
        }
    }

    /// <summary>Verifies that trusted guide content contributes once to system context while recalled user notes remain user text.</summary>
    [Fact]
    public void EstimateContext_GuideAndMixedRoles_AccountsForAllInputExactlyOnce()
    {
        const string guideText = "<app-guide>Product documentation.</app-guide>";
        var guide = new AppGuideContext(["overview"], guideText, ContextTokenEstimator.Text(guideText));
        var instructions = OpenAiRequestBuilder.BuildInstructions(CreateGuidePrompt(), AppSettings.Default, "en", guide: guide);
        ChatMessage[] messages =
        [
            new("developer", "Trusted context"),
            new("user", "<recalled-user-notes>Prefer concise answers.</recalled-user-notes>"),
            new("assistant", "Earlier answer"),
            new("user", "How does HelpMe work?"),
            new("user", "Command result: three files") { IsToolOutput = true }
        ];

        var estimate = OpenAiRequestBuilder.EstimateContext(instructions, messages, AppSettings.Default.Model, guide);

        Assert.EndsWith(guideText, instructions, StringComparison.Ordinal);
        Assert.Equal(guide.Tokens, estimate.GuideTokens);
        Assert.True(estimate.SystemInstructionTokens > estimate.GuideTokens);
        Assert.Equal(ContextTokenEstimator.Text(messages[1].Content) + ContextTokenEstimator.Text(messages[3].Content), estimate.UserMessageTokens);
        Assert.Equal(ContextTokenEstimator.Text(messages[4].Content), estimate.ToolOutputTokens);
        Assert.Equal(ContextTokenEstimator.Text(messages[2].Content), estimate.AssistantMessageTokens);
        Assert.Equal(estimate.InputTokens, estimate.SystemInstructionTokens + estimate.UserMessageTokens
            + estimate.ToolOutputTokens + estimate.AssistantMessageTokens);
        Assert.Equal(ContextTokenEstimator.Text(instructions) + ContextTokenEstimator.Messages(messages) + 8, estimate.InputTokens);
    }

    /// <summary>Verifies that a guide cannot bypass its size accounting or appear in a prompt without the v2 contract.</summary>
    [Fact]
    public void BuildInstructions_InvalidOrUnsupportedGuide_RejectsContext()
    {
        var guide = new AppGuideContext(["overview"], "Guide", 2);
        Assert.Throws<InvalidOperationException>(() => OpenAiRequestBuilder.BuildInstructions(CreatePrompt(), AppSettings.Default, "en", guide: guide));
        Assert.Throws<InvalidOperationException>(() => OpenAiRequestBuilder.BuildInstructions(CreateGuidePrompt(), AppSettings.Default, "en", guide: guide with { Tokens = 0 }));
        Assert.Throws<InvalidOperationException>(() => OpenAiRequestBuilder.BuildInstructions(CreateGuidePrompt(), AppSettings.Default, "en", guide: guide with { Topics = ["unknown"] }));
        Assert.Throws<InvalidOperationException>(() => OpenAiRequestBuilder.BuildInstructions(CreateGuidePrompt(), AppSettings.Default, "en",
            guide: new AppGuideContext(["overview"], new string('x', 12_004), 3_001)));
    }

    #endregion

    #region Implementation

    /// <summary>Creates an explicit guide-aware response contract without changing legacy fixtures.</summary>
    private static PromptDefinition CreateGuidePrompt() => CreatePrompt() with
    {
        Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["response-format"] = "helpme-console-response-v2"
        }
    };

    /// <summary>Serializes one generated payload so tests assert the provider-visible JSON contract.</summary>
    private static JsonDocument BuildJson(
        PromptDefinition prompt,
        AppSettings settings,
        IReadOnlyList<ChatMessage> messages,
        string instructions) =>
        JsonDocument.Parse(JsonSerializer.Serialize(OpenAiRequestBuilder.BuildBody(prompt, settings, messages, instructions, 900)));

    /// <summary>Creates a minimal prompt definition for request-building tests.</summary>
    private static PromptDefinition CreatePrompt(string id = "chat-system") => new(
        id,
        2,
        "Test prompt",
        [],
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = "Base instruction."
        },
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    #endregion
}
