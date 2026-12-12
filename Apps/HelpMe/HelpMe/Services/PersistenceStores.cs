// SPDX-License-Identifier: MIT

using HelpMe.Models;

namespace HelpMe.Services;

/// <summary>Initializes or resets the application data store.</summary>
public interface IDatabaseLifecycle
{
    /// <summary>Creates an empty database or opens one with the current schema.</summary>
    Task InitializeAsync(CancellationToken cancellationToken);

    /// <summary>Resets the local database using the supported reset workflow.</summary>
    Task ResetAsync(CancellationToken cancellationToken);
}

/// <summary>Identifies a local database that the running application cannot open.</summary>
public sealed class UnsupportedDatabaseSchemaException(int foundVersion, int expectedVersion)
    : InvalidOperationException($"Unsupported HelpMe database schema version '{foundVersion}'. This build requires version '{expectedVersion}'.")
{
    public int FoundVersion { get; } = foundVersion;
    public int ExpectedVersion { get; } = expectedVersion;
}

/// <summary>Persists application preferences independently of audit and provider usage.</summary>
public interface ISettingsStore
{
    /// <summary>Loads persisted application settings from the local database.</summary>
    Task<AppSettings> LoadSettingsAsync(CancellationToken cancellationToken);

    /// <summary>Saves validated application settings to the local database.</summary>
    Task SaveSettingsAsync(AppSettings settings, CancellationToken cancellationToken);

    /// <summary>Saves application and reviewed feature settings in the same transaction.</summary>
    Task SaveSetupAsync(AppSettings settings, SettingsFeatureChanges? features, CancellationToken cancellationToken);

    /// <summary>Changes only chat preferences explicitly saved by the user.</summary>
    Task UpdateChatPreferencesAsync(bool? showSummary, bool? direct, CancellationToken cancellationToken);
}

/// <summary>Stores normalized AI request usage and session accounting.</summary>
public interface IProviderUsageStore
{
    /// <summary>Appends provider request accounting and response metadata.</summary>
    Task AppendAiRequestAsync(AiRequestLog request, CancellationToken cancellationToken);

    /// <summary>Summarizes recorded provider requests over the requested period.</summary>
    Task<AiRequestSummary> GetAiRequestSummaryAsync(CancellationToken cancellationToken);

    /// <summary>Returns typed token usage and cost accounting for a session.</summary>
    Task<AiSessionAccounting> GetSessionAccountingAsync(string sessionId, CancellationToken cancellationToken);

    /// <summary>Counts completed and cancelled command attempts for the closing session.</summary>
    Task<SessionCommandCounts> GetSessionCommandCountsAsync(string sessionId, CancellationToken cancellationToken);
}

/// <summary>Stores model prices and provider cost aggregates.</summary>
public interface IPricingStore
{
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

    /// <summary>Returns cached organization costs for the current month.</summary>
    Task<decimal?> GetOrganizationCostCurrentMonthAsync(CancellationToken cancellationToken);
}

/// <summary>Writes local audit events and their associated operational records.</summary>
public interface IActivityAuditStore
{
    /// <summary>Creates the AI session ledger entry if it does not already exist.</summary>
    Task EnsureAiSessionAsync(AiSessionRecord session, CancellationToken cancellationToken);

    /// <summary>Records completion of the AI session ledger entry.</summary>
    Task CloseAiSessionAsync(string sessionId, string status, DateTimeOffset endedAt, CancellationToken cancellationToken);

    /// <summary>Appends an event to the AI session ledger.</summary>
    Task AppendAiSessionEventAsync(AiSessionEventRecord sessionEvent, CancellationToken cancellationToken);

    /// <summary>Stores a safe checkpoint and its audit event in one transaction.</summary>
    Task AppendChatCheckpointAsync(AiSessionEventRecord sessionEvent, ChatCheckpoint checkpoint, CancellationToken cancellationToken);

    /// <summary>Stores a safe command result and its audit event in one transaction.</summary>
    Task AppendChatCommandResultAsync(AiSessionEventRecord sessionEvent, CommandExecutionResult result, CancellationToken cancellationToken);

    /// <summary>Appends a sanitized activity entry to the local audit ledger.</summary>
    Task AppendActivityAuditAsync(ActivityAuditRecord audit, CancellationToken cancellationToken);
}
