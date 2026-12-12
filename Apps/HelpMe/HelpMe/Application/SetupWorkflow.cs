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
using HelpMe.Services;
using HelpMe.Views;

namespace HelpMe.Application;

/// <summary>Coordinates settings forms, explicit credential updates, and setup activity records.</summary>
public sealed class SetupWorkflow(
    SetupSettingsService settings,
    IEnvironmentSecretService secrets,
    IAiConversationWorkflow conversationWorkflow,
    ApplicationActivityRecorder activity,
    ISetupView setupView,
    IConsoleShellView shell,
    ILocalizationService text,
    IThemeCatalogService? themes = null,
    IPricingService? pricing = null,
    MemoryManagerWorkflow? memories = null,
    SettingsFeatureOverviewService? featureOverview = null)
{

    #region Methods

    /// <summary>Collects all settings from the requested section, saves the submitted draft, and optionally tests OpenAI.</summary>
    public async Task<int> RunAsync(
        AppSettings current,
        CancellationToken cancellationToken,
        SettingsSection initialSection = SettingsSection.General)
    {
        ArgumentNullException.ThrowIfNull(current);

        if (!Enum.IsDefined(initialSection))
        {
            throw new ArgumentOutOfRangeException(nameof(initialSection));
        }

        var saved = false;
        while (true)
        {
            var submission = setupView.Collect(new SetupViewState(
                current,
                secrets.IsConfigured(current.ApiKeyVariable),
                secrets.IsConfigured(current.AdminKeyVariable))
            {
                InitialSection = initialSection,
                LoadCosts = pricing is null ? null : () => pricing.GetOverviewAsync(cancellationToken).GetAwaiter().GetResult(),
                OpenMemories = () => OpenMemories(cancellationToken),
                LoadSavedMemories = memories is null ? null
                    : () => memories.ListAsync(cancellationToken).GetAwaiter().GetResult(),
                FeatureOverview = featureOverview is null ? null : await featureOverview.ReadAsync(cancellationToken).ConfigureAwait(false),
                ContextBudgetOverridden = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HELPME_CONTEXT_TOKENS")),
                SaveSucceeded = saved
            });

            if (submission is null)
            {
                if (!saved)
                {
                    shell.RenderNotice(text.Text("Setup.Cancelled"));
                    await activity.TryRecordAsync("setup", "cancelled", null, new { }).ConfigureAwait(false);
                }

                return 0;
            }

            var selectedTheme = themes?.Resolve(submission.Settings.Theme);
            var result = await settings.SaveAsync(submission.Settings, cancellationToken, submission.Features,
                submission.ApiKey, submission.AdminKey).ConfigureAwait(false);
            shell.ApplyNerdFontPreference(submission.Settings.UseNerdFontIcons);

            if (selectedTheme is not null)
            {
                TerminalTheme.Apply(selectedTheme);
            }

            if (submission.Settings.Language != current.Language)
            {
                text.SetLanguage(submission.Settings.Language);
            }

            foreach (var guidance in result.CredentialGuidance)
            {
                shell.RenderMuted(guidance);
            }
            var credentialsSaved = result.FailedCredentials.Count == 0;
            if (credentialsSaved)
            {
                shell.RenderSuccess(text.Text("Setup.Saved"));
            }
            else
            {
                shell.RenderWarning(text.Text("Settings.CredentialsNotSaved", string.Join(", ", result.FailedCredentials)));
            }

            await activity.TryRecordAsync(
                "setup",
                credentialsSaved ? "completed" : "credential_save_failed",
                null,
                new
                {
                    submission.Settings.Language,
                    submission.Settings.Theme,
                    submission.Settings.Model,
                    submission.Settings.ReasoningEffort,
                    submission.Settings.OutputDetail,
                    submission.Settings.PromptCachingEnabled,
                    submission.Settings.MaxConversationTurns,
                    submission.Settings.MaxContextPercent,
                    FeaturePreferencesChanged = submission.Features is not null
                }).ConfigureAwait(false);

            if (!credentialsSaved)
            {
                return 1;
            }

            if (submission.TestConnection)
            {
                await conversationWorkflow.RunConnectionTestAsync(
                    CommandShellResolver.ForInvocation(submission.Settings, current.CommandShellOverride), cancellationToken).ConfigureAwait(false);
            }

            if (!submission.KeepOpen)
            {
                return 0;
            }

            current = CommandShellResolver.ForInvocation(submission.Settings, current.CommandShellOverride);
            initialSection = submission.SelectedSection;
            saved = true;
        }
    }

    #endregion

    #region Implementation

    /// <summary>Handles the memory navigation event while the passive settings draft remains open.</summary>
    private void OpenMemories(CancellationToken cancellationToken)
    {
        var workflow = memories ?? throw new InvalidOperationException("The memory manager is unavailable.");
        workflow.RunAsync(cancellationToken).GetAwaiter().GetResult();
    }

    #endregion

}
