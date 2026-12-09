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

namespace HelpMe.Application;

/// <summary>Runs AI conversations, artifacts, and diagnostics after their prerequisites are checked.</summary>
internal sealed class AiCommandHandler(
    IAiConversationWorkflow conversationWorkflow,
    DiagnosticWorkflow diagnostics,
    ScriptWorkflow scripts,
    PlanWorkflow plans,
    FilePreviewWorkflow filePreview,
    IEnvironmentSecretService secrets,
    ILocalizationService text)
{

    #region Methods

    /// <summary>Runs one AI-related command with the same interaction and credential rules as the CLI.</summary>
    internal async Task<int> RunAsync(CommandLineOptions options, AppSettings settings, CancellationToken cancellationToken)
    {
        switch (options.Command)
        {
            case AppCommand.Preview:
                return await filePreview.RunAsync(options, settings, cancellationToken).ConfigureAwait(false);
            case AppCommand.Plan:
                CommandPreconditions.RequireInteractive(text);
                if (options.ResumeId is null)
                {
                    CommandPreconditions.RequireAiReady(settings, secrets, text);
                }
                return await plans.RunAsync(options, settings, cancellationToken).ConfigureAwait(false);
            case AppCommand.Script:
                CommandPreconditions.RequireInteractive(text);
                CommandPreconditions.RequireAiReady(settings, secrets, text);
                await scripts.RunAsync(options, settings, cancellationToken).ConfigureAwait(false);
                return 0;
            case AppCommand.Diagnose:
                CommandPreconditions.RequireAiReady(settings, secrets, text);
                await diagnostics.RunAsync(options, settings, cancellationToken).ConfigureAwait(false);
                return 0;
            case AppCommand.Query:
            case AppCommand.Direct:
                if (options.Command == AppCommand.Direct)
                {
                    CommandPreconditions.RequireInteractive(text);
                }
                CommandPreconditions.RequireAiReady(settings, secrets, text);
                await conversationWorkflow.RunQueryAsync(
                    options.Query!,
                    settings,
                    renderQuery: true,
                    cancellationToken,
                    executionMode: options.Command == AppCommand.Direct || (CommandPreconditions.IsInteractive && settings.DirectModeEnabled)
                        ? CommandExecutionMode.Direct : CommandExecutionMode.Confirm,
                    directModeOverride: options.Command == AppCommand.Direct).ConfigureAwait(false);
                return 0;
            case AppCommand.Chat:
                CommandPreconditions.RequireInteractive(text);
                CommandPreconditions.RequireAiReady(settings, secrets, text);
                await conversationWorkflow.RunChatAsync(settings, cancellationToken, options.PracticeFirstCommand).ConfigureAwait(false);
                return 0;
            case AppCommand.TestAi:
                CommandPreconditions.RequireAiReady(settings, secrets, text);
                await conversationWorkflow.RunConnectionTestAsync(settings, cancellationToken).ConfigureAwait(false);
                return 0;
            default:
                throw new ArgumentOutOfRangeException(nameof(options), "Unsupported AI command.");
        }
    }

    #endregion

}
