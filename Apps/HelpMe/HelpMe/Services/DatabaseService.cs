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
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using HelpMe.Infrastructure;
using HelpMe.Models;
using HelpMe.Services.Sqlite;

namespace HelpMe.Services;

/// <summary>Persists settings, session accounting, audit events, and cached provider pricing.</summary>
public interface IDatabaseService
{
    #region Methods

    /// <summary>Creates or migrates the local database schema before use.</summary>
    Task InitializeAsync(CancellationToken cancellationToken);

    /// <summary>Resets the local database using the supported reset workflow.</summary>
    Task ResetAsync(CancellationToken cancellationToken);

    /// <summary>Loads persisted application settings from the local database.</summary>
    Task<AppSettings> LoadSettingsAsync(CancellationToken cancellationToken);

    /// <summary>Saves validated application settings to the local database.</summary>
    Task SaveSettingsAsync(AppSettings settings, CancellationToken cancellationToken);

    /// <summary>Changes only chat preferences explicitly saved by the user.</summary>
    Task UpdateChatPreferencesAsync(bool? showSummary, bool? direct, CancellationToken cancellationToken);

    /// <summary>Appends provider request accounting and response metadata.</summary>
    Task AppendAiRequestAsync(AiRequestLog request, CancellationToken cancellationToken);

    /// <summary>Replaces cached model prices for the specified provider.</summary>
    Task ReplaceModelPricesAsync(string provider, IReadOnlyList<AiModelPrice> prices, CancellationToken cancellationToken);

    /// <summary>Lists cached model prices for the specified provider.</summary>
    Task<IReadOnlyList<AiModelPrice>> ListModelPricesAsync(string provider, CancellationToken cancellationToken);

    /// <summary>Finds the cached price for a provider and model.</summary>
    Task<AiModelPrice?> FindModelPriceAsync(string provider, string model, long inputTokens, CancellationToken cancellationToken);

    /// <summary>Returns the most recent successful model-price synchronization time.</summary>
    Task<DateTimeOffset?> GetLatestModelPriceSyncAsync(string provider, CancellationToken cancellationToken);

    /// <summary>Replaces cached organization costs with the supplied provider data.</summary>
    Task ReplaceOrganizationCostsAsync(DateTimeOffset from, DateTimeOffset to, IReadOnlyList<OrganizationCost> costs, CancellationToken cancellationToken);

    /// <summary>Returns the most recent organization-cost synchronization time.</summary>
    Task<DateTimeOffset?> GetLastOrganizationCostSyncAsync(CancellationToken cancellationToken);

    /// <summary>Summarizes recorded provider requests over the requested period.</summary>
    Task<AiRequestSummary> GetAiRequestSummaryAsync(CancellationToken cancellationToken);

    /// <summary>Returns typed token usage and cost accounting for a session.</summary>
    Task<AiSessionAccounting> GetSessionAccountingAsync(string sessionId, CancellationToken cancellationToken);

    /// <summary>Counts completed and cancelled command attempts for the closing session.</summary>
    Task<SessionCommandCounts> GetSessionCommandCountsAsync(string sessionId, CancellationToken cancellationToken);

    /// <summary>Reads the most recently suspended chat from the local ledger.</summary>
    Task<ChatCheckpoint?> GetLatestChatCheckpointAsync(CancellationToken cancellationToken);

    /// <summary>Reads the latest observed results in chronological order for the given session.</summary>
    Task<IReadOnlyList<CommandExecutionResult>> GetChatResultsAsync(string sessionId, int limit, CancellationToken cancellationToken);

    /// <summary>Returns cached organization costs for the current month.</summary>
    Task<decimal?> GetOrganizationCostCurrentMonthAsync(CancellationToken cancellationToken);

    /// <summary>Creates the AI session ledger entry if it does not already exist.</summary>
    Task EnsureAiSessionAsync(AiSessionRecord session, CancellationToken cancellationToken);

    /// <summary>Records completion of the AI session ledger entry.</summary>
    Task CloseAiSessionAsync(string sessionId, string status, DateTimeOffset endedAt, CancellationToken cancellationToken);

    /// <summary>Appends an event to the AI session ledger.</summary>
    Task AppendAiSessionEventAsync(AiSessionEventRecord sessionEvent, CancellationToken cancellationToken);

    /// <summary>Appends a sanitized activity entry to the local audit ledger.</summary>
    Task AppendActivityAuditAsync(ActivityAuditRecord audit, CancellationToken cancellationToken);

    #endregion
}

/// <summary>Owns SQLite initialization and the application's typed local data access operations.</summary>
public sealed class SqliteDatabaseService : IDatabaseService
{
    #region Fields

    internal const string AiRequestSummarySql = """
        SELECT
            COALESCE(SUM(CASE WHEN occurred_unix >= $today AND occurred_unix < $tomorrow THEN estimated_cost_microusd ELSE 0 END), 0),
            COALESCE(SUM(CASE WHEN occurred_unix >= $month THEN estimated_cost_microusd ELSE 0 END), 0),
            COALESCE(SUM(CASE WHEN (success = 1 OR total_tokens > 0) AND occurred_unix >= $today AND occurred_unix < $tomorrow THEN 1 ELSE 0 END), 0),
            COALESCE(SUM(CASE WHEN occurred_unix >= $today AND occurred_unix < $tomorrow THEN input_tokens ELSE 0 END), 0),
            COALESCE(SUM(CASE WHEN occurred_unix >= $today AND occurred_unix < $tomorrow THEN output_tokens ELSE 0 END), 0),
            COALESCE(SUM(CASE WHEN occurred_unix >= $today AND occurred_unix < $tomorrow THEN total_tokens ELSE 0 END), 0)
        FROM ai_requests
        WHERE occurred_unix >= $month;
        """;

    private readonly string _connectionString;
    private readonly string _databasePath;
    private readonly ILogger<SqliteDatabaseService> _logger;
    private readonly IPromptInjectionProtectionService _promptProtection;
    private readonly ISensitiveDataRedactor _redactor;
    private readonly SemaphoreSlim _gate = new(1, 1);

    #endregion

    #region Initialization

    /// <summary>Creates the serialized SQLite gateway for local settings, usage, sessions, and audit data.</summary>
    public SqliteDatabaseService(
        AppPaths paths,
        ILogger<SqliteDatabaseService> logger,
        IPromptInjectionProtectionService promptProtection,
        ISensitiveDataRedactor redactor)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _databasePath = paths.DatabasePath;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _promptProtection = promptProtection ?? throw new ArgumentNullException(nameof(promptProtection));
        _redactor = redactor ?? throw new ArgumentNullException(nameof(redactor));
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = paths.DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        }.ToString();
    }

    #endregion

    #region Methods

    /// <summary>Creates the versioned schema and singleton default settings row.</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            var currentVersion = await ReadSchemaVersionAsync(connection, cancellationToken).ConfigureAwait(false);
            if (currentVersion is < 0 or > SqliteSchema.Version)
            {
                throw new InvalidOperationException($"Unsupported HelpMe database schema version '{currentVersion}'.");
            }

            await EnableWriteAheadLoggingAsync(connection, cancellationToken).ConfigureAwait(false);

            await EnsureCurrentSchemaAsync(
                connection,
                currentVersion,
                cancellationToken).ConfigureAwait(false);

            _logger.LogInformation("SQLite database initialized. SchemaVersion={SchemaVersion}", SqliteSchema.Version);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Deletes the local database and SQLite sidecars, then creates a fresh schema and default settings row.</summary>
    public async Task ResetAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
            {
                var path = _databasePath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        await InitializeAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads the validated singleton application settings record.</summary>
    public async Task<AppSettings> LoadSettingsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT setup_completed, language, ai_enabled, model, reasoning_effort, output_detail,
                   custom_instruction, include_windows_location, review_commands_with_ai,
                   prompt_caching_enabled, max_conversation_turns, max_message_characters,
                   max_context_percent, max_command_output_characters, command_timeout_seconds,
                   endpoint, api_key_variable, admin_key_variable, updated_unix, context_token_budget, theme, preferred_name, direct_mode_enabled,
                   show_session_summary_during_work, script_language, command_shell, use_nerd_font_icons, assistant_name
            FROM app_settings
            WHERE id = 1;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("HelpMe settings row is missing.");
        }

        var settings = new AppSettings(
            reader.GetInt32(0) == 1,
            reader.GetString(1),
            reader.GetInt32(2) == 1,
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetInt32(7) == 1,
            reader.GetInt32(8) == 1,
            reader.GetInt32(9) == 1,
            reader.GetInt32(10),
            reader.GetInt32(11),
            reader.GetInt32(12),
            reader.GetInt32(13),
            reader.GetInt32(14),
            reader.GetString(15),
            reader.GetString(16),
            reader.GetString(17),
            DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(18)))
        {
            ContextTokenBudget = reader.GetInt32(19),
            Theme = reader.GetString(20),
            PreferredName = PreferredNamePolicy.Normalize(reader.GetString(21), _redactor),
            DirectModeEnabled = reader.GetInt32(22) == 1,
            ShowSessionSummaryDuringWork = reader.GetInt32(23) == 1,
            ScriptLanguage = ScriptLanguageCatalog.ParseStorageValue(reader.GetString(24)),
            PreferredCommandShell = CommandShellResolver.Parse(reader.GetString(25)),
            UseNerdFontIcons = reader.GetInt32(26) == 1,
            AssistantName = AssistantNamePolicy.Normalize(reader.GetString(27), _redactor)
        };
        var normalizedPreamble = _promptProtection.Protect(settings.CustomInstruction).SanitizedText;
        var safePreamble = _redactor.Redact(normalizedPreamble);
        if (!string.Equals(normalizedPreamble, safePreamble, StringComparison.Ordinal))
        {
            settings = settings with { CustomInstruction = safePreamble, UpdatedAt = DateTimeOffset.UtcNow };
            await reader.DisposeAsync().ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
            await SaveSettingsAsync(settings, cancellationToken).ConfigureAwait(false);
            _logger.LogWarning("Recognizable credentials were removed from a legacy configured preamble.");
        }
        ValidateSettings(settings);
        return settings;
    }

    /// <summary>Validates and atomically updates the singleton application settings record.</summary>
    public async Task SaveSettingsAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings = settings with
        {
            PreferredName = PreferredNamePolicy.Normalize(settings.PreferredName, _redactor),
            AssistantName = AssistantNamePolicy.Normalize(settings.AssistantName, _redactor)
        };
        ValidateSettings(settings);
        var protectedPreamble = _promptProtection.Protect(settings.CustomInstruction);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE app_settings
                SET setup_completed = $setupCompleted,
                    language = $language,
                    theme = $theme,
                    preferred_name = $preferredName,
                    assistant_name = $assistantName,
                    ai_enabled = $aiEnabled,
                    model = $model,
                    reasoning_effort = $reasoning,
                    output_detail = $detail,
                    custom_instruction = $customInstruction,
                    include_windows_location = $includeLocation,
                    review_commands_with_ai = $reviewCommandsWithAi,
                    direct_mode_enabled = $directModeEnabled,
                    show_session_summary_during_work = $showSessionSummaryDuringWork,
                    use_nerd_font_icons = $useNerdFontIcons,
                    script_language = $scriptLanguage,
                    command_shell = $commandShell,
                    prompt_caching_enabled = $promptCachingEnabled,
                    max_conversation_turns = $maxConversationTurns,
                    max_message_characters = $maxMessageCharacters,
                    max_context_percent = $maxContextPercent,
                    context_token_budget = $contextTokenBudget,
                    max_command_output_characters = $maxCommandOutputCharacters,
                    command_timeout_seconds = $commandTimeoutSeconds,
                    endpoint = $endpoint,
                    api_key_variable = $apiKeyVariable,
                    admin_key_variable = $adminKeyVariable,
                    updated_unix = $updated
                WHERE id = 1;
                """;
            command.Parameters.AddWithValue("$setupCompleted", settings.SetupCompleted ? 1 : 0);
            command.Parameters.AddWithValue("$language", settings.Language);
            command.Parameters.AddWithValue("$theme", settings.Theme);
            command.Parameters.AddWithValue("$preferredName", settings.PreferredName);
            command.Parameters.AddWithValue("$assistantName", settings.AssistantName);
            command.Parameters.AddWithValue("$aiEnabled", settings.AiEnabled ? 1 : 0);
            command.Parameters.AddWithValue("$model", settings.Model);
            command.Parameters.AddWithValue("$reasoning", settings.ReasoningEffort);
            command.Parameters.AddWithValue("$detail", settings.OutputDetail);
            command.Parameters.AddWithValue("$customInstruction", protectedPreamble.SanitizedText);
            command.Parameters.AddWithValue("$includeLocation", settings.IncludeWindowsLocation ? 1 : 0);
            command.Parameters.AddWithValue("$reviewCommandsWithAi", settings.ReviewCommandsWithAi ? 1 : 0);
            command.Parameters.AddWithValue("$directModeEnabled", settings.DirectModeEnabled ? 1 : 0);
            command.Parameters.AddWithValue("$showSessionSummaryDuringWork", settings.ShowSessionSummaryDuringWork ? 1 : 0);
            command.Parameters.AddWithValue("$useNerdFontIcons", settings.UseNerdFontIcons ? 1 : 0);
            command.Parameters.AddWithValue("$scriptLanguage", ScriptLanguageCatalog.ToStorageValue(settings.ScriptLanguage));
            command.Parameters.AddWithValue("$commandShell", CommandShellResolver.ToStorageValue(settings.PreferredCommandShell));
            command.Parameters.AddWithValue("$promptCachingEnabled", settings.PromptCachingEnabled ? 1 : 0);
            command.Parameters.AddWithValue("$maxConversationTurns", settings.MaxConversationTurns);
            command.Parameters.AddWithValue("$maxMessageCharacters", settings.MaxMessageCharacters);
            command.Parameters.AddWithValue("$maxContextPercent", settings.MaxContextPercent);
            command.Parameters.AddWithValue("$contextTokenBudget", settings.ContextTokenBudget);
            command.Parameters.AddWithValue("$maxCommandOutputCharacters", settings.MaxCommandOutputCharacters);
            command.Parameters.AddWithValue("$commandTimeoutSeconds", settings.CommandTimeoutSeconds);
            command.Parameters.AddWithValue("$endpoint", settings.Endpoint);
            command.Parameters.AddWithValue("$apiKeyVariable", settings.ApiKeyVariable);
            command.Parameters.AddWithValue("$adminKeyVariable", settings.AdminKeyVariable);
            command.Parameters.AddWithValue("$updated", settings.UpdatedAt.ToUnixTimeSeconds());
            if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                throw new InvalidOperationException("HelpMe settings update did not affect the expected row.");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Writes both chat defaults atomically while preserving unrelated settings.</summary>
    public async Task UpdateChatPreferencesAsync(bool? showSummary, bool? direct, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE app_settings
                SET show_session_summary_during_work = COALESCE($summary, show_session_summary_during_work),
                    direct_mode_enabled = COALESCE($direct, direct_mode_enabled),
                    updated_unix = $updated
                WHERE id = 1;
                """;
            command.Parameters.AddWithValue("$summary", (object?)showSummary ?? DBNull.Value);
            command.Parameters.AddWithValue("$direct", (object?)direct ?? DBNull.Value);
            command.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("HelpMe settings row was unavailable.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Appends normalized AI request usage, response metadata, and redacted content.</summary>
    public async Task AppendAiRequestAsync(AiRequestLog request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO ai_requests (
                    id, conversation_id, prompt_id, occurred_unix, completed_unix, endpoint_host,
                    requested_model, returned_model, user_prompt, assistant_response, input_tokens,
                    cached_input_tokens, cache_write_tokens, output_tokens, reasoning_tokens, total_tokens,
                    estimated_cost_microusd, http_status, elapsed_ms, provider_response_id,
                    provider_request_id, success, failure_code)
                VALUES (
                    $id, $conversationId, $promptId, $occurred, $completed, $endpointHost,
                    $requestedModel, $returnedModel, $userPrompt, $assistantResponse, $inputTokens,
                    $cachedInputTokens, $cacheWriteTokens, $outputTokens, $reasoningTokens, $totalTokens,
                    $estimatedCost, $httpStatus, $elapsed, $providerResponseId,
                    $providerRequestId, $success, $failureCode);
                """;
            command.Parameters.AddWithValue("$id", request.Id);
            command.Parameters.AddWithValue("$conversationId", request.ConversationId);
            command.Parameters.AddWithValue("$promptId", request.PromptId);
            command.Parameters.AddWithValue("$occurred", request.OccurredAt.ToUnixTimeSeconds());
            AddNullable(command, "$completed", request.CompletedAt?.ToUnixTimeSeconds());
            command.Parameters.AddWithValue("$endpointHost", request.EndpointHost);
            command.Parameters.AddWithValue("$requestedModel", request.RequestedModel);
            AddNullable(command, "$returnedModel", request.ReturnedModel);
            command.Parameters.AddWithValue("$userPrompt", request.UserPrompt);
            AddNullable(command, "$assistantResponse", request.AssistantResponse);
            command.Parameters.AddWithValue("$inputTokens", request.Usage.InputTokens);
            command.Parameters.AddWithValue("$cachedInputTokens", request.Usage.CachedInputTokens);
            command.Parameters.AddWithValue("$cacheWriteTokens", request.Usage.CacheWriteTokens);
            command.Parameters.AddWithValue("$outputTokens", request.Usage.OutputTokens);
            command.Parameters.AddWithValue("$reasoningTokens", request.Usage.ReasoningTokens);
            command.Parameters.AddWithValue("$totalTokens", request.Usage.TotalTokens);
            AddNullable(command, "$estimatedCost", ToMicroUsd(request.EstimatedCostUsd));
            AddNullable(command, "$httpStatus", request.HttpStatusCode);
            AddNullable(command, "$elapsed", request.ElapsedMilliseconds);
            AddNullable(command, "$providerResponseId", request.ProviderResponseId);
            AddNullable(command, "$providerRequestId", request.ProviderRequestId);
            command.Parameters.AddWithValue("$success", request.Succeeded ? 1 : 0);
            AddNullable(command, "$failureCode", request.FailureCode);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Replaces one provider price snapshot in a single transaction.</summary>
    public async Task ReplaceModelPricesAsync(string provider, IReadOnlyList<AiModelPrice> prices, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(provider) || prices.Count == 0)
        {
            throw new ArgumentException("A provider and at least one price row are required.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = connection.BeginTransaction();
            await using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM ai_model_pricing WHERE provider = $provider;";
                delete.Parameters.AddWithValue("$provider", provider.ToLowerInvariant());
                await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var price in prices)
            {
                await using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO ai_model_pricing (
                        provider, model, service_tier, context_window, currency,
                        input_microusd_per_million, cached_input_microusd_per_million,
                        cache_write_microusd_per_million, output_microusd_per_million,
                        source_url, retrieved_unix)
                    VALUES (
                        $provider, $model, $serviceTier, $contextWindow, $currency,
                        $input, $cachedInput, $cacheWrite, $output, $sourceUrl, $retrieved);
                    """;
                insert.Parameters.AddWithValue("$provider", price.Provider);
                insert.Parameters.AddWithValue("$model", price.Model);
                insert.Parameters.AddWithValue("$serviceTier", price.ServiceTier);
                insert.Parameters.AddWithValue("$contextWindow", price.ContextWindow);
                insert.Parameters.AddWithValue("$currency", price.Currency);
                insert.Parameters.AddWithValue("$input", ToMicroUsd(price.InputUsdPerMillionTokens)!.Value);
                AddNullable(insert, "$cachedInput", ToMicroUsd(price.CachedInputUsdPerMillionTokens));
                AddNullable(insert, "$cacheWrite", ToMicroUsd(price.CacheWriteUsdPerMillionTokens));
                insert.Parameters.AddWithValue("$output", ToMicroUsd(price.OutputUsdPerMillionTokens)!.Value);
                insert.Parameters.AddWithValue("$sourceUrl", price.SourceUrl);
                insert.Parameters.AddWithValue("$retrieved", price.RetrievedAt.ToUnixTimeSeconds());
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Lists the cached standard short-context prices for one provider.</summary>
    public async Task<IReadOnlyList<AiModelPrice>> ListModelPricesAsync(string provider, CancellationToken cancellationToken)
    {
        var prices = new List<AiModelPrice>();
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT provider, model, service_tier, context_window, currency,
                   input_microusd_per_million, cached_input_microusd_per_million,
                   cache_write_microusd_per_million, output_microusd_per_million,
                   source_url, retrieved_unix
            FROM ai_model_pricing
            WHERE provider = $provider
              AND service_tier = 'standard'
              AND context_window = 'short'
            ORDER BY model COLLATE NOCASE;
            """;
        command.Parameters.AddWithValue("$provider", provider.ToLowerInvariant());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            prices.Add(ReadPrice(reader));
        }

        return prices;
    }

    /// <summary>Finds the applicable cached standard rate, leaving unknown models or missing bands unpriced.</summary>
    public async Task<AiModelPrice?> FindModelPriceAsync(string provider, string model, long inputTokens, CancellationToken cancellationToken)
    {
        var selection = ModelPricingPolicy.Resolve(model, inputTokens);
        if (selection is null)
        {
            return null;
        }

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT provider, model, service_tier, context_window, currency,
                   input_microusd_per_million, cached_input_microusd_per_million,
                   cache_write_microusd_per_million, output_microusd_per_million,
                   source_url, retrieved_unix
            FROM ai_model_pricing
            WHERE provider = $provider
              AND model = $model COLLATE NOCASE
              AND service_tier = 'standard'
              AND context_window = $contextWindow
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$provider", provider.ToLowerInvariant());
        command.Parameters.AddWithValue("$model", selection.Value.Model);
        command.Parameters.AddWithValue("$contextWindow", selection.Value.ContextWindow);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadPrice(reader) : null;
    }

    /// <summary>Returns the newest cached price retrieval timestamp for daily-refresh planning.</summary>
    public async Task<DateTimeOffset?> GetLatestModelPriceSyncAsync(string provider, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT MAX(retrieved_unix) FROM ai_model_pricing WHERE provider = $provider;";
        command.Parameters.AddWithValue("$provider", provider.ToLowerInvariant());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? null : DateTimeOffset.FromUnixTimeSeconds(Convert.ToInt64(value));
    }

    /// <summary>Replaces organization-cost buckets in the requested interval and advances sync state.</summary>
    public async Task ReplaceOrganizationCostsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        IReadOnlyList<OrganizationCost> costs,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = connection.BeginTransaction();
            await using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM organization_costs WHERE bucket_start_unix >= $from AND bucket_start_unix < $to;";
                delete.Parameters.AddWithValue("$from", from.ToUnixTimeSeconds());
                delete.Parameters.AddWithValue("$to", to.ToUnixTimeSeconds());
                await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            foreach (var cost in costs)
            {
                await using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO organization_costs (
                        id, bucket_start_unix, bucket_end_unix, amount_microusd, currency,
                        line_item, project_id, retrieved_unix)
                    VALUES ($id, $start, $end, $amount, $currency, $lineItem, $projectId, $retrieved);
                    """;
                insert.Parameters.AddWithValue("$id", cost.Id);
                insert.Parameters.AddWithValue("$start", cost.BucketStart.ToUnixTimeSeconds());
                insert.Parameters.AddWithValue("$end", cost.BucketEnd.ToUnixTimeSeconds());
                insert.Parameters.AddWithValue("$amount", ToMicroUsd(cost.Amount)!.Value);
                insert.Parameters.AddWithValue("$currency", cost.Currency);
                AddNullable(insert, "$lineItem", cost.LineItem);
                AddNullable(insert, "$projectId", cost.ProjectId);
                insert.Parameters.AddWithValue("$retrieved", cost.RetrievedAt.ToUnixTimeSeconds());
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await SetSyncStateAsync(connection, transaction, "organization_costs", DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Returns the last successful organization-cost synchronization timestamp.</summary>
    public async Task<DateTimeOffset?> GetLastOrganizationCostSyncAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM sync_state WHERE name = 'organization_costs';";
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string text && long.TryParse(text, out var unix)
            ? DateTimeOffset.FromUnixTimeSeconds(unix)
            : null;
    }

    /// <summary>Aggregates successful local AI usage for today and the current local month.</summary>
    public async Task<AiRequestSummary> GetAiRequestSummaryAsync(CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var todayUtc = StartOfLocalDayUtc(today);
        var tomorrowUtc = StartOfLocalDayUtc(today.AddDays(1));
        var monthUtc = StartOfLocalDayUtc(monthStart);

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = AiRequestSummarySql;
        command.Parameters.AddWithValue("$today", todayUtc.ToUnixTimeSeconds());
        command.Parameters.AddWithValue("$tomorrow", tomorrowUtc.ToUnixTimeSeconds());
        command.Parameters.AddWithValue("$month", monthUtc.ToUnixTimeSeconds());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new AiRequestSummary(
            FromMicroUsd(reader.GetInt64(0)),
            FromMicroUsd(reader.GetInt64(1)),
            checked((int)reader.GetInt64(2)),
            reader.GetInt64(3),
            reader.GetInt64(4),
            reader.GetInt64(5));
    }

    /// <summary>Reads usage and cost together for every recorded call in the flow, including reviews and billed failures.</summary>
    public async Task<AiSessionAccounting> GetSessionAccountingAsync(string sessionId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COALESCE(SUM(input_tokens), 0), COALESCE(SUM(cached_input_tokens), 0),
                   COALESCE(SUM(cache_write_tokens), 0), COALESCE(SUM(output_tokens), 0),
                   COALESCE(SUM(reasoning_tokens), 0), COALESCE(SUM(total_tokens), 0),
                   COALESCE(SUM(estimated_cost_microusd), 0),
                   COALESCE(SUM(CASE WHEN estimated_cost_microusd IS NULL AND (success = 1 OR total_tokens > 0)
                       THEN 1 ELSE 0 END), 0)
            FROM ai_requests WHERE conversation_id = $session;
            """;
        command.Parameters.AddWithValue("$session", sessionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new AiSessionAccounting(
            new AiUsageMetrics(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2),
                reader.GetInt64(3), reader.GetInt64(4), reader.GetInt64(5)),
            reader.GetInt64(7) == 0 ? FromMicroUsd(reader.GetInt64(6)) : null);
    }

    /// <summary>Reads only aggregate outcomes from the authorization and command-output ledgers.</summary>
    public async Task<SessionCommandCounts> GetSessionCommandCountsAsync(string sessionId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FILTER (WHERE event_type != 'command_interrupted' AND COALESCE(json_extract(payload_json, '$.Cancelled'), 0) = 0),
                   COUNT(*) FILTER (WHERE event_type = 'command_interrupted' OR json_extract(payload_json, '$.Cancelled') = 1) +
                   (SELECT COUNT(*) FROM activity_audit
                    WHERE session_id = $session AND activity_type = 'command_authorization' AND outcome = 'denied')
            FROM ai_session_events WHERE session_id = $session AND event_type IN ('command_output', 'command_completed', 'command_interrupted');
            """;
        command.Parameters.AddWithValue("$session", sessionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new SessionCommandCounts(reader.GetInt64(0), reader.GetInt64(1));
    }

    /// <summary>Loads the newest explicit suspension without altering the stored checkpoint.</summary>
    public async Task<ChatCheckpoint?> GetLatestChatCheckpointAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT payload_json FROM ai_session_events WHERE event_type = 'chat_suspended'
            ORDER BY occurred_unix DESC, rowid DESC LIMIT 1;
            """;
        var payload = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return payload is string json ? JsonSerializer.Deserialize<ChatCheckpoint>(json) : null;
    }

    /// <summary>Reads redacted records from executions observed by HelpMe.</summary>
    public async Task<IReadOnlyList<CommandExecutionResult>> GetChatResultsAsync(string sessionId, int limit, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT payload_json FROM ai_session_events
            WHERE session_id = $id AND event_type = 'command_output'
            ORDER BY sequence DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$id", sessionId);
        command.Parameters.AddWithValue("$limit", limit);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var results = new List<CommandExecutionResult>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var result = JsonSerializer.Deserialize<CommandExecutionResult>(reader.GetString(0), JsonSerializerOptions.Web);
            if (result is not null) results.Add(result);
        }

        results.Reverse();
        return results;
    }

    /// <summary>Aggregates downloaded organization cost buckets for the current local month.</summary>
    public async Task<decimal?> GetOrganizationCostCurrentMonthAsync(CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var monthStart = StartOfLocalDayUtc(new DateOnly(today.Year, today.Month, 1));
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT SUM(amount_microusd) FROM organization_costs WHERE bucket_start_unix >= $month AND currency = 'usd';";
        command.Parameters.AddWithValue("$month", monthStart.ToUnixTimeSeconds());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? null : FromMicroUsd(Convert.ToInt64(value));
    }

    /// <summary>Creates an AI work session once and preserves its original start metadata on repeated calls.</summary>
    public async Task EnsureAiSessionAsync(AiSessionRecord session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ValidateJson(session.MetadataJson, nameof(session.MetadataJson));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT OR IGNORE INTO ai_sessions (
                    id, started_unix, ended_unix, language, model, kind, status, metadata_json)
                VALUES ($id, $started, $ended, $language, $model, $kind, $status, $metadata);
                """;
            command.Parameters.AddWithValue("$id", session.Id);
            command.Parameters.AddWithValue("$started", session.StartedAt.ToUnixTimeMilliseconds());
            AddNullable(command, "$ended", session.EndedAt?.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$language", session.Language);
            command.Parameters.AddWithValue("$model", session.Model);
            command.Parameters.AddWithValue("$kind", session.Kind);
            command.Parameters.AddWithValue("$status", session.Status);
            command.Parameters.AddWithValue("$metadata", session.MetadataJson);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Closes one existing AI session with an explicit terminal status.</summary>
    public async Task CloseAiSessionAsync(
        string sessionId,
        string status,
        DateTimeOffset endedAt,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(status);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE ai_sessions
                SET ended_unix = $ended, status = $status
                WHERE id = $id AND ended_unix IS NULL;
                """;
            command.Parameters.AddWithValue("$ended", endedAt.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$status", status);
            command.Parameters.AddWithValue("$id", sessionId);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Appends one ordered, JSON-backed prompt, response, command, or error event to a session.</summary>
    public async Task AppendAiSessionEventAsync(AiSessionEventRecord sessionEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sessionEvent);
        ValidateJson(sessionEvent.PayloadJson, nameof(sessionEvent.PayloadJson));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO ai_session_events (
                    id, session_id, sequence, occurred_unix, event_type, payload_json)
                VALUES (
                    $id, $sessionId,
                    (SELECT COALESCE(MAX(sequence), 0) + 1 FROM ai_session_events WHERE session_id = $sessionId),
                    $occurred, $eventType, $payload);
                """;
            command.Parameters.AddWithValue("$id", sessionEvent.Id);
            command.Parameters.AddWithValue("$sessionId", sessionEvent.SessionId);
            command.Parameters.AddWithValue("$occurred", sessionEvent.OccurredAt.ToUnixTimeMilliseconds());
            command.Parameters.AddWithValue("$eventType", sessionEvent.EventType);
            command.Parameters.AddWithValue("$payload", sessionEvent.PayloadJson);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Appends one flexible user-activity audit entry with a validated JSON payload.</summary>
    public async Task AppendActivityAuditAsync(ActivityAuditRecord audit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(audit);
        ValidateJson(audit.PayloadJson, nameof(audit.PayloadJson));
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO activity_audit (
                    id, occurred_unix, session_id, activity_type, outcome, payload_json)
                VALUES ($id, $occurred, $sessionId, $activityType, $outcome, $payload);
                """;
            command.Parameters.AddWithValue("$id", audit.Id);
            command.Parameters.AddWithValue("$occurred", audit.OccurredAt.ToUnixTimeMilliseconds());
            AddNullable(command, "$sessionId", audit.SessionId);
            command.Parameters.AddWithValue("$activityType", audit.ActivityType);
            command.Parameters.AddWithValue("$outcome", audit.Outcome);
            command.Parameters.AddWithValue("$payload", audit.PayloadJson);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    #endregion

    #region Implementation

    /// <summary>Opens one pooled connection with foreign keys and a bounded busy timeout enabled.</summary>
    /// <param name="cancellationToken">Cancels connection acquisition and setup.</param>
    /// <exception cref="OperationCanceledException">Acquisition or setup was cancelled.</exception>
    /// <exception cref="SqliteException">The database could not be opened or configured.</exception>
    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            // We still own this connection until all setup succeeds.
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Reads the schema marker before any initialization DDL can alter the database.</summary>
    private static async Task<int> ReadSchemaVersionAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Reasserts write-ahead logging for every supported database version.</summary>
    private static async Task EnableWriteAheadLoggingAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = SqliteSchema.EnableWriteAheadLoggingSql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Atomically reapplies idempotent schema objects, seeds settings, and versions a new database.</summary>
    private static async Task EnsureCurrentSchemaAsync(
        SqliteConnection connection,
        int currentVersion,
        CancellationToken cancellationToken)
    {
        await using var transaction = connection.BeginTransaction();
        try
        {
            await CreateSchemaAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            if (currentVersion < 2)
            {
                await EnsureContextBudgetColumnAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            }
            if (currentVersion < 3)
            {
                await EnsureThemeColumnAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            }
            await EnsurePreferredNameColumnAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            if (currentVersion < 5)
            {
                await EnsureDirectModeColumnAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            }
            if (currentVersion < 6)
            {
                await EnsureSessionSummaryColumnAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            }
            if (currentVersion < 7)
            {
                await EnsureScriptLanguageColumnAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            }
            await EnsureGlobalSkillsSettingsScopeAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            if (currentVersion < 9)
            {
                await EnsureCommandShellColumnAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            }
            if (currentVersion < 10)
            {
                await EnsureNerdFontColumnAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            }
            if (currentVersion is > 0 and < 10)
            {
                await WidenCommandShellColumnAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            }
            if (currentVersion < 11)
            {
                await EnsureAssistantNameColumnAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            }
            await EnsureLegacySkillsSettingsAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            await EnsureDefaultSettingsAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            if (currentVersion != SqliteSchema.Version)
            {
                await SetSchemaVersionAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Adds the context setting to legacy databases while preserving their existing preferences and history.</summary>
    private static async Task EnsureContextBudgetColumnAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('app_settings') WHERE name = 'context_token_budget';";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 0)
        {
            command.CommandText = """
                ALTER TABLE app_settings ADD COLUMN context_token_budget INTEGER NOT NULL DEFAULT 16000
                    CHECK (context_token_budget BETWEEN 4000 AND 200000);
                """;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Adds the saved theme choice to older databases without changing existing preferences.</summary>
    private static async Task EnsureThemeColumnAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('app_settings') WHERE name = 'theme';";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 0)
        {
            command.CommandText = """
                ALTER TABLE app_settings ADD COLUMN theme TEXT NOT NULL DEFAULT 'cyan'
                    CHECK (length(theme) BETWEEN 1 AND 32);
                """;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Adds an optional empty name to existing databases without changing saved preferences or consent.</summary>
    private static async Task EnsurePreferredNameColumnAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('app_settings') WHERE name = 'preferred_name';";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 0)
        {
            command.CommandText = """
                ALTER TABLE app_settings ADD COLUMN preferred_name TEXT NOT NULL DEFAULT ''
                    CHECK (length(preferred_name) <= 80);
                """;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Adds and assigns a local assistant name to an existing profile without replacing any preferences.</summary>
    private static async Task EnsureAssistantNameColumnAsync(
        SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('app_settings') WHERE name = 'assistant_name';";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) != 0)
        {
            return;
        }

        command.CommandText = """
            ALTER TABLE app_settings ADD COLUMN assistant_name TEXT NOT NULL DEFAULT 'Jack Smith'
                CHECK (length(assistant_name) BETWEEN 1 AND 80);
            UPDATE app_settings SET assistant_name = $assistantName WHERE id = 1;
            """;
        command.Parameters.AddWithValue("$assistantName", AssistantNamePolicy.Generate());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Adds the owner's default-on direct preference atomically without replacing saved local data.</summary>
    private static async Task EnsureDirectModeColumnAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('app_settings') WHERE name = 'direct_mode_enabled';";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 0)
        {
            command.CommandText = "ALTER TABLE app_settings ADD COLUMN direct_mode_enabled INTEGER NOT NULL DEFAULT 1 CHECK (direct_mode_enabled IN (0, 1));";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Adds the default-off during-work session-summary preference without changing any existing setting.</summary>
    private static async Task EnsureSessionSummaryColumnAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('app_settings') WHERE name = 'show_session_summary_during_work';";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 0)
        {
            command.CommandText = "ALTER TABLE app_settings ADD COLUMN show_session_summary_during_work INTEGER NOT NULL DEFAULT 0 CHECK (show_session_summary_during_work IN (0, 1));";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Adds the selected script language and chooses the current shell only when this preference is first created.</summary>
    private static async Task EnsureScriptLanguageColumnAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('app_settings') WHERE name = 'script_language';";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 0)
        {
            command.CommandText = "ALTER TABLE app_settings ADD COLUMN script_language TEXT NOT NULL DEFAULT 'powershell' CHECK (script_language IN ('powershell', 'batch', 'bash', 'python', 'javascript'));";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            command.CommandText = "UPDATE app_settings SET script_language = $scriptLanguage WHERE id = 1;";
            command.Parameters.AddWithValue("$scriptLanguage", DetectDefaultScriptLanguage());
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Adds the independent command-shell preference without replacing saved script language.</summary>
    private static async Task EnsureCommandShellColumnAsync(
        SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('app_settings') WHERE name = 'command_shell';";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 0)
        {
            command.CommandText = "ALTER TABLE app_settings ADD COLUMN command_shell TEXT NOT NULL DEFAULT 'auto' CHECK (command_shell IN ('auto', 'pwsh', 'bash'));";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Adds the opt-in font preference to settings created by earlier versions.</summary>
    private static async Task EnsureNerdFontColumnAsync(
        SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('app_settings') WHERE name = 'use_nerd_font_icons';";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 0)
        {
            command.CommandText = "ALTER TABLE app_settings ADD COLUMN use_nerd_font_icons INTEGER NOT NULL DEFAULT 0 CHECK (use_nerd_font_icons IN (0, 1));";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Retains the saved dialect while allowing CMD as a Windows copy-only choice.</summary>
    private static async Task WidenCommandShellColumnAsync(
        SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            ALTER TABLE app_settings RENAME COLUMN command_shell TO previous_command_shell;
            ALTER TABLE app_settings ADD COLUMN command_shell TEXT NOT NULL DEFAULT 'auto'
                CHECK (command_shell IN ('auto', 'pwsh', 'bash', 'cmd'));
            UPDATE app_settings SET command_shell = previous_command_shell;
            ALTER TABLE app_settings DROP COLUMN previous_command_shell;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Migrates legacy project-scoped Skills settings into the single global scope used by the current application.</summary>
    private static async Task EnsureGlobalSkillsSettingsScopeAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'skills_and_memory_settings';";
        var schema = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        if (schema?.Contains("scope_key = 'global'", StringComparison.OrdinalIgnoreCase) == true)
        {
            return;
        }

        command.CommandText = "ALTER TABLE skills_and_memory_settings RENAME TO legacy_skills_and_memory_settings;";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        command.CommandText = """
            CREATE TABLE skills_and_memory_settings (
                scope_key TEXT NOT NULL CHECK(scope_key = 'global'),
                name TEXT NOT NULL CHECK(length(name) BETWEEN 1 AND 120),
                value TEXT NOT NULL CHECK(length(value) <= 4096),
                PRIMARY KEY(scope_key, name)
            );
            INSERT INTO skills_and_memory_settings(scope_key, name, value)
            SELECT 'global', name, value FROM legacy_skills_and_memory_settings
            WHERE rowid IN (SELECT MAX(rowid) FROM legacy_skills_and_memory_settings GROUP BY name);
            DROP TABLE legacy_skills_and_memory_settings;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Merges saved legacy skill preferences into the current global settings table and removes the obsolete table.</summary>
    private static async Task EnsureLegacySkillsSettingsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'experimental_settings';";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 0)
        {
            return;
        }

        command.CommandText = """
            INSERT OR IGNORE INTO skills_and_memory_settings(scope_key, name, value)
            SELECT 'global', name, value FROM experimental_settings
            WHERE rowid IN (SELECT MAX(rowid) FROM experimental_settings GROUP BY name);
            DROP TABLE experimental_settings;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Creates all tables and indexes for a previously unversioned database.</summary>
    private static async Task CreateSchemaAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = SqliteSchema.CreateSql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Marks a successfully initialized database with the current schema version.</summary>
    private static async Task SetSchemaVersionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"PRAGMA user_version = {SqliteSchema.Version};";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Inserts the platform-language default settings exactly once.</summary>
    private static async Task EnsureDefaultSettingsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        var settings = AppSettings.Default;
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO app_settings (
                id, setup_completed, language, ai_enabled, model, reasoning_effort,
                output_detail, custom_instruction, include_windows_location, review_commands_with_ai,
                prompt_caching_enabled, max_conversation_turns, max_message_characters,
                max_context_percent, max_command_output_characters, command_timeout_seconds, endpoint,
                api_key_variable, admin_key_variable, updated_unix, script_language, assistant_name)
            VALUES (
                1, 0, $language, 1, $model, $reasoning, $detail, '', 0, 1,
                1, $maxConversationTurns, $maxMessageCharacters, $maxContextPercent,
                $maxCommandOutputCharacters, $commandTimeoutSeconds, $endpoint,
                $apiKeyVariable, $adminKeyVariable, $updated, $scriptLanguage, $assistantName);
            """;
        command.Parameters.AddWithValue("$language", SupportedLanguages.ResolveSystemLanguage());
        command.Parameters.AddWithValue("$model", settings.Model);
        command.Parameters.AddWithValue("$reasoning", settings.ReasoningEffort);
        command.Parameters.AddWithValue("$detail", settings.OutputDetail);
        command.Parameters.AddWithValue("$maxConversationTurns", settings.MaxConversationTurns);
        command.Parameters.AddWithValue("$maxMessageCharacters", settings.MaxMessageCharacters);
        command.Parameters.AddWithValue("$maxContextPercent", settings.MaxContextPercent);
        command.Parameters.AddWithValue("$maxCommandOutputCharacters", settings.MaxCommandOutputCharacters);
        command.Parameters.AddWithValue("$commandTimeoutSeconds", settings.CommandTimeoutSeconds);
        command.Parameters.AddWithValue("$endpoint", settings.Endpoint);
        command.Parameters.AddWithValue("$apiKeyVariable", settings.ApiKeyVariable);
        command.Parameters.AddWithValue("$adminKeyVariable", settings.AdminKeyVariable);
        command.Parameters.AddWithValue("$updated", settings.UpdatedAt.ToUnixTimeSeconds());
        command.Parameters.AddWithValue("$scriptLanguage", DetectDefaultScriptLanguage());
        command.Parameters.AddWithValue("$assistantName", AssistantNamePolicy.Generate());
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Resolves the one-time default language without accepting user source or altering an existing preference.</summary>
    private static string DetectDefaultScriptLanguage() => ScriptLanguageCatalog.ToStorageValue(new ScriptLanguageCatalog().DetectPreferredLanguage());

    /// <summary>Upserts one named synchronization timestamp inside the caller transaction.</summary>
    private static async Task SetSyncStateAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string name,
        DateTimeOffset value,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO sync_state (name, value)
            VALUES ($name, $value)
            ON CONFLICT(name) DO UPDATE SET value = excluded.value;
            """;
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$value", value.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Maps one normalized database row to a model-price record.</summary>
    private static AiModelPrice ReadPrice(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        FromMicroUsd(reader.GetInt64(5)),
        reader.IsDBNull(6) ? null : FromMicroUsd(reader.GetInt64(6)),
        reader.IsDBNull(7) ? null : FromMicroUsd(reader.GetInt64(7)),
        FromMicroUsd(reader.GetInt64(8)),
        reader.GetString(9),
        DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(10)));

    /// <summary>Rejects unsupported settings before persistence can create an unusable runtime state.</summary>
    private void ValidateSettings(AppSettings settings)
    {
        var protectedPreamble = _promptProtection.Protect(settings.CustomInstruction);
        if (!string.Equals(protectedPreamble.SanitizedText, _redactor.Redact(protectedPreamble.SanitizedText), StringComparison.Ordinal))
        {
            throw new ArgumentException("The configured AI preamble must not contain credentials.", nameof(settings));
        }
        if (!SupportedLanguages.IsSupported(settings.Language)
            || !ThemeCatalogService.IsValidId(settings.Theme)
            || string.IsNullOrWhiteSpace(settings.Model)
            || !AiModelCatalog.Models.Any(model => model.Id == settings.Model)
            || !AiModelCatalog.Resolve(settings.Model).ReasoningEfforts.Contains(settings.ReasoningEffort)
            || settings.OutputDetail is not ("compact" or "balanced" or "detailed")
            || !OpenAiEndpointPolicy.IsAllowed(settings.Endpoint)
            || string.IsNullOrWhiteSpace(settings.ApiKeyVariable)
            || string.IsNullOrWhiteSpace(settings.AdminKeyVariable)
            || !protectedPreamble.IsSafe
            || !protectedPreamble.IsWithinWordLimit
            || !Enum.IsDefined<ScriptLanguage>(settings.ScriptLanguage)
            || !Enum.IsDefined(settings.PreferredCommandShell)
            || settings.MaxConversationTurns is < 2 or > 50
            || settings.MaxMessageCharacters is < 500 or > 100_000
            || settings.MaxContextPercent is < 10 or > 95
            || settings.ContextTokenBudget is < 4_000 or > 200_000
            || settings.MaxCommandOutputCharacters is < 1_000 or > 32_768
            || settings.CommandTimeoutSeconds is < 5 or > 300)
        {
            throw new ArgumentException("Application settings contain unsupported values.", nameof(settings));
        }
    }

    /// <summary>Rejects malformed JSON before it reaches JSON-constrained audit tables.</summary>
    private static void ValidateJson(string json, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("A non-empty JSON payload is required.", parameterName);
        }

        try
        {
            using var _ = System.Text.Json.JsonDocument.Parse(json);
        }
        catch (System.Text.Json.JsonException exception)
        {
            throw new ArgumentException("The payload is not valid JSON.", parameterName, exception);
        }
    }

    /// <summary>Converts a local calendar boundary to the UTC instant stored in SQLite.</summary>
    private static DateTimeOffset StartOfLocalDayUtc(DateOnly date)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, TimeZoneInfo.Local));
    }

    /// <summary>Converts a nullable USD amount to exact integer microdollars.</summary>
    private static long? ToMicroUsd(decimal? value) => value.HasValue
        ? checked((long)decimal.Round(value.Value * 1_000_000m, 0, MidpointRounding.AwayFromZero))
        : null;

    /// <summary>Converts exact integer microdollars back to a decimal USD amount.</summary>
    private static decimal FromMicroUsd(long value) => value / 1_000_000m;

    /// <summary>Adds either a scalar value or database null to a SQLite command.</summary>
    private static void AddNullable(SqliteCommand command, string name, object? value) =>
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);

    #endregion
}
