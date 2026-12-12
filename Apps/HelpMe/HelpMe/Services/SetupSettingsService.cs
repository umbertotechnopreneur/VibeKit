// SPDX-License-Identifier: MIT

using System.ComponentModel;
using HelpMe.Models;
using Microsoft.Extensions.Logging;

namespace HelpMe.Services;

/// <summary>Reports the outcome of independent credential writes after the settings transaction commits.</summary>
public sealed record SetupSaveResult(IReadOnlyList<string> CredentialGuidance, IReadOnlyList<string> FailedCredentials);

/// <summary>Commits a reviewed settings draft and applies explicit credential changes.</summary>
public sealed class SetupSettingsService(ISettingsStore settingsStore, SettingsFeatureOverviewService featureOverview,
    IEnvironmentSecretService secrets, ILogger<SetupSettingsService> logger)
{
    /// <summary>Validates the full draft, commits SQLite once, then attempts each requested credential write.</summary>
    public async Task<SetupSaveResult> SaveAsync(AppSettings settings, CancellationToken cancellationToken,
        SettingsFeatureChanges? features = null, string? apiKey = null, string? adminKey = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidateCredential(apiKey, settings.ApiKeyVariable, AppSettings.DefaultApiKeyVariable);
        ValidateCredential(adminKey, settings.AdminKeyVariable, AppSettings.DefaultAdminKeyVariable);
        if (features is not null)
        {
            features = await featureOverview.PrepareSaveAsync(features, settings.Language, cancellationToken).ConfigureAwait(false);
        }

        await settingsStore.SaveSetupAsync(settings, features, cancellationToken).ConfigureAwait(false);
        var guidance = new List<string>();
        var failed = new List<string>();
        StoreCredential(settings.ApiKeyVariable, apiKey, guidance, failed);
        StoreCredential(settings.AdminKeyVariable, adminKey, guidance, failed);
        return new(guidance, failed);
    }

    /// <summary>Rejects malformed changes before applying any part of the settings draft.</summary>
    private void ValidateCredential(string? value, string variable, string expectedVariable)
    {
        if (value is not null && (variable != expectedVariable || !secrets.LooksLikeOpenAiKey(value)))
        {
            throw new ArgumentException("The credential does not match its supported settings field.", nameof(value));
        }
    }

    /// <summary>Reports a storage error without including a secret or rolling back unrelated settings.</summary>
    private void StoreCredential(string variable, string? value, List<string> guidance, List<string> failed)
    {
        if (value is null) return;
        try
        {
            guidance.Add(secrets.StoreForCurrentUser(variable, value).Guidance);
        }
        catch (Exception error) when (error is Win32Exception or UnauthorizedAccessException or IOException or InvalidOperationException)
        {
            logger.LogWarning("Unable to store setup credential {Variable}. ErrorType={ErrorType}", variable, error.GetType().Name);
            failed.Add(variable);
        }
    }
}
