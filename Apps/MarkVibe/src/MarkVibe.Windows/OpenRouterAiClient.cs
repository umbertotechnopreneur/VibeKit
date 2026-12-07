/* VBWR B
 *
 * Project: MarkVibe
 * Repository: https://github.com/umbertotechnopreneur/MarkVibe
 * Creator: Umberto Giacobbi | https://umbertogiacobbi.biz
 *
 * VibeWare: Human intent, AI execution, and plenty of tokens
 * Manifesto: https://umbertogiacobbi.biz/vibeware/manifesto
 *
 * Created with AI: OpenAI Codex; native OpenRouter authentication and Markdown conversation; 2026-12-04
 * Human guidance: Umberto Giacobbi; offer OpenRouter as an alternative credential provider
 * Evidence: AI-DEVELOPMENT-DISCLOSURE.md; .github/tasks/archive.md
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT (see LICENSE)
 *
 * VBWR E */
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security;
using System.Text;
using System.Text.Json;
using MarkVibe.Core;

namespace MarkVibe.Windows;

/// <summary>Owns bounded OpenRouter requests and keeps the OpenRouter credential inside the native process.</summary>
internal sealed class OpenRouterAiClient(HttpClient transport)
{
    private const string EnvironmentVariableName = "OPENROUTER_API_KEY";
    private const string BaseAddress = "https://openrouter.ai/api/v1/";
    private const string RequestFailed = "OpenRouter could not complete the request. Check your connection, credits and model access.";
    private const string KeyRejected = "OpenRouter rejected the API key. Check it and try again.";
    /// <summary>Reports local key availability without accessing the network or returning the key.</summary>
    public OpenAiKeyStatus Status()
    {
        try
        {
            return new(!string.IsNullOrWhiteSpace(ReadKey()), true, "environment");
        }
        catch (Exception error) when (error is SecurityException or UnauthorizedAccessException)
        {
            return new(false, false, "environment");
        }
    }

    /// <summary>Checks the candidate or saved inference key with the authenticated key endpoint and saves only a valid candidate.</summary>
    public async Task VerifyAsync(string? candidate, CancellationToken cancellationToken)
    {
        var key = candidate == null ? SavedKey() : ValidateKey(candidate);
        var reply = await SendAsync("key", null, key, cancellationToken);
        if (!reply.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("label", out var label) || label.ValueKind != JsonValueKind.String)
        {
            throw InvalidResponse();
        }
        if (IsTrue(data, "is_management_key") || IsTrue(data, "is_provisioning_key"))
        {
            throw new WorkspaceException("openrouter-key-rejected", KeyRejected);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (candidate != null)
        {
            try
            {
                Environment.SetEnvironmentVariable(EnvironmentVariableName, key, EnvironmentVariableTarget.User);
            }
            catch (Exception error) when (error is SecurityException or UnauthorizedAccessException or ArgumentException)
            {
                throw new WorkspaceException("openrouter-storage", "OpenRouter accepted the key, but it could not be saved on this device.");
            }
        }
    }

    /// <summary>Lists only authorized Responses models whose text support and advertised capacity cover MarkVibe's contract.</summary>
    public async Task<string[]> ModelsAsync(CancellationToken cancellationToken)
    {
        var reply = await SendAsync("models/user", null, SavedKey(), cancellationToken);
        if (!reply.TryGetProperty("data", out var catalog) || catalog.ValueKind != JsonValueKind.Array)
        {
            throw InvalidResponse();
        }

        var available = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in catalog.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("id", out var id)
                || id.ValueKind != JsonValueKind.String || id.GetString() is not { } name || !name.StartsWith("openai/", StringComparison.Ordinal))
            {
                continue;
            }
            var model = MarkdownAi.Models.FirstOrDefault(choice => choice.Id == name["openai/".Length..]);
            if (model != null && SupportsMarkdown(entry, model))
            {
                available.Add(model.Id);
            }
        }
        return MarkdownAi.Models.Where(model => available.Contains(model.Id)).Select(model => model.Id).ToArray();
    }

    /// <summary>Enforces the shared context bound and sends one text-only generation with no server conversation identifier.</summary>
    public async Task<MarkdownAiExchange> EditAsync(MarkdownAiRequest request, CancellationToken cancellationToken)
    {
        MarkdownAi.EnsureFits(request, null);
        var reply = await SendAsync("responses", MarkdownAi.OpenRouterPayload(request), SavedKey(), cancellationToken);
        if (!reply.TryGetProperty("object", out var kind) || kind.ValueKind != JsonValueKind.String || !kind.ValueEquals("response")
            || !reply.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String)
        {
            throw InvalidResponse();
        }
        return new(reply, null);
    }

    /// <summary>Requires current Responses support and caps choices to the documented MarkVibe budgets.</summary>
    private static bool SupportsMarkdown(JsonElement entry, MarkdownAiModel model)
    {
        return entry.TryGetProperty("architecture", out var architecture) && architecture.ValueKind == JsonValueKind.Object
            && Contains(architecture, "input_modalities", "text") && Contains(architecture, "output_modalities", "text")
            && Contains(entry, "endpoints", "/api/v1/responses")
            && Contains(entry, "supported_parameters", "structured_outputs") && Contains(entry, "supported_parameters", "reasoning")
            && Integer(entry, "context_length") >= model.ContextWindow
            && entry.TryGetProperty("top_provider", out var provider) && provider.ValueKind == JsonValueKind.Object
            && Integer(provider, "context_length") >= model.ContextWindow
            && Integer(provider, "max_completion_tokens") >= model.MaxOutputTokens;
    }

    /// <summary>Finds one literal option in a structured catalog array.</summary>
    private static bool Contains(JsonElement entry, string property, string option) =>
        entry.TryGetProperty(property, out var values) && values.ValueKind == JsonValueKind.Array
        && values.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.String && value.ValueEquals(option));

    /// <summary>Reads a provider-declared integer without accepting missing or malformed capacity data.</summary>
    private static int Integer(JsonElement entry, string property) =>
        entry.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count)
            ? count : 0;

    /// <summary>Recognizes only a literal true for service-side credential-type flags.</summary>
    private static bool IsTrue(JsonElement entry, string property) =>
        entry.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>Reads the current Windows user credential without copying it to the process environment.</summary>
    private static string? ReadKey() => Environment.GetEnvironmentVariable(EnvironmentVariableName, EnvironmentVariableTarget.User);

    /// <summary>Loads and validates the saved key immediately before an authenticated request.</summary>
    private static string SavedKey()
    {
        try
        {
            return ValidateKey(ReadKey());
        }
        catch (Exception error) when (error is SecurityException or UnauthorizedAccessException)
        {
            throw new WorkspaceException("openrouter-storage", "Enter an OpenRouter API key first.");
        }
    }

    /// <summary>Requires a key and reuses the shared bearer-header validation rules.</summary>
    private static string ValidateKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new WorkspaceException("openrouter-key-required", "Enter an OpenRouter API key first.");
        }
        return OpenAiKeyRules.Normalize(key);
    }

    /// <summary>Sends data only to fixed OpenRouter paths and never surfaces raw provider errors or credentials.</summary>
    private async Task<JsonElement> SendAsync(string endpoint, object? payload, string key, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post, BaseAddress + endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (payload != null)
        {
            request.Content = new StringContent(Wire.Encode(payload), Encoding.UTF8, "application/json");
        }

        try
        {
            using var response = await transport.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw response.StatusCode == HttpStatusCode.Unauthorized
                    ? new WorkspaceException("openrouter-key-rejected", KeyRejected)
                    : new WorkspaceException("openrouter-request-failed", RequestFailed);
            }
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(json, new() { MaxDepth = 32 });
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : throw InvalidResponse();
        }
        catch (Exception error) when ((error is HttpRequestException or OperationCanceledException) && !cancellationToken.IsCancellationRequested)
        {
            throw new WorkspaceException("openrouter-request-failed", RequestFailed);
        }
        catch (JsonException)
        {
            throw InvalidResponse();
        }
    }

    /// <summary>Produces a fixed error for an unexpected OpenRouter response envelope.</summary>
    private static WorkspaceException InvalidResponse() => new("openrouter-response-invalid", "OpenRouter returned an unexpected response. Try again.");
}
