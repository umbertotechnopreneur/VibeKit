/* VBWR B
 *
 * Project: MarkVibe
 * Repository: https://github.com/umbertotechnopreneur/MarkVibe
 * Creator: Umberto Giacobbi | https://umbertogiacobbi.biz
 *
 * VibeWare: Human intent, AI execution, and plenty of tokens
 * Manifesto: https://umbertogiacobbi.biz/vibeware/manifesto
 *
 * Created with AI: OpenAI Codex; selectable native AI connections; 2026-10-16
 * Human guidance: Umberto Giacobbi; API-key and Codex CLI providers with explicit connection tests
 * Evidence: AI-DEVELOPMENT-DISCLOSURE.md; .github/tasks/archive.md
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT (see LICENSE)
 *
 * VBWR E */
using MarkVibe.Core;

namespace MarkVibe.Windows;

/// <summary>Routes explicit AI requests while keeping API credentials and CLI authentication inside Windows.</summary>
internal sealed class AiConnectionService(OpenAiKeySettings openAiKeys, MarkdownAiClient openAi,
    OpenRouterAiClient openRouter, CodexCliClient codex)
{
    /// <summary>Reports local configuration without performing a remote connection test.</summary>
    public Task<AiConnectionStatus> StatusAsync(string provider, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (provider == AiProviders.CodexCli)
        {
            return codex.StatusAsync(cancellationToken);
        }

        return Task.FromResult(ApiKeyStatus(provider));
    }

    /// <summary>Reports native key storage without constructing a connection or making a request.</summary>
    public AiConnectionStatus ApiKeyStatus(string provider)
    {
        var status = provider switch
        {
            AiProviders.ApiKey => openAiKeys.Status(),
            AiProviders.OpenRouter => openRouter.Status(),
            _ => throw UnknownProvider()
        };
        string message;
        if (!status.StorageAvailable)
        {
            message = "The Windows user environment is unavailable.";
        }
        else if (status.Configured)
        {
            message = "An API key is saved locally. Use Test to verify its connection.";
        }
        else
        {
            message = "Enter an API key and use Test to validate and save it.";
        }

        return new(provider, status.Configured, status.StorageAvailable, message);
    }

    /// <summary>Tests the provider; a candidate API key replaces the saved key only after successful validation.</summary>
    public async Task<AiConnectionTestResult> TestAsync(string provider, string? apiKey, CancellationToken cancellationToken)
    {
        try
        {
            switch (provider)
            {
                case AiProviders.ApiKey:
                    var prompt = UiStrings.T(OpenAiKeyRules.DiagnosticPrompt);
                    var reply = await openAiKeys.ProbeAsync(apiKey, prompt, cancellationToken);
                    return new(true, "OpenAI returned a test reply.") { DiagnosticPrompt = prompt, DiagnosticReply = reply };
                case AiProviders.OpenRouter:
                    await openRouter.VerifyAsync(apiKey, cancellationToken);
                    return new(true, "Connection succeeded") { DiagnosticReply = UiStrings.T("OpenRouter accepted the API key.") };
                case AiProviders.CodexCli:
                    return await codex.TestAsync(cancellationToken);
                default:
                    throw UnknownProvider();
            }
        }
        catch (WorkspaceException error)
        {
            // Only fixed application messages reach Settings, never credentials or process output.
            return new(false, error.Message);
        }
    }

    /// <summary>Returns API account models or the explicitly labelled static CLI model catalog.</summary>
    public Task<string[]> ModelsAsync(string provider, CancellationToken cancellationToken) => provider switch
    {
        AiProviders.ApiKey => openAi.ModelsAsync(cancellationToken),
        AiProviders.OpenRouter => openRouter.ModelsAsync(cancellationToken),
        AiProviders.CodexCli => codex.ModelsAsync(cancellationToken),
        _ => throw UnknownProvider()
    };

    /// <summary>Uses exact input counting for OpenAI and local estimation where provider counts are unavailable.</summary>
    public Task<int[]> PrepareAsync(string provider, MarkdownAiRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return provider switch
        {
            AiProviders.ApiKey => openAi.PrepareAsync(request, cancellationToken),
            AiProviders.OpenRouter => Task.FromResult(Array.Empty<int>()),
            AiProviders.CodexCli => codex.PrepareAsync(request, cancellationToken),
            _ => throw UnknownProvider()
        };
    }

    /// <summary>Runs one provider-specific edit with the shared bounded Markdown response contract.</summary>
    public Task<MarkdownAiExchange> EditAsync(string provider, MarkdownAiRequest request, int[]? prefixTokens,
        CancellationToken cancellationToken) => provider switch
    {
        AiProviders.ApiKey => openAi.EditAsync(request, prefixTokens, cancellationToken),
        AiProviders.OpenRouter => openRouter.EditAsync(request, cancellationToken),
        AiProviders.CodexCli => codex.EditAsync(request, cancellationToken),
        _ => throw UnknownProvider()
    };

    /// <summary>Rejects unknown providers instead of silently changing the authentication or billing path.</summary>
    private static WorkspaceException UnknownProvider() => new("ai-provider-invalid",
        "Choose OpenAI, OpenRouter or Codex CLI in Settings.");
}
