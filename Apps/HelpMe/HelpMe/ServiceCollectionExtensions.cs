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

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using HelpMe.Application;
using HelpMe.Infrastructure;
using HelpMe.Models;
using HelpMe.Services;
using HelpMe.Views;
using Serilog;
using Spectre.Console;

namespace HelpMe;

/// <summary>Registers the HelpMe runtime with the console host service collection.</summary>
internal static class ServiceCollectionExtensions
{

    #region Methods

    /// <summary>Adds the model, service, view, and workflow layers used by the lightweight console host.</summary>
    public static IServiceCollection AddHelpMeRuntime(
        this IServiceCollection services,
        AppPaths paths,
        CancellationToken shutdownToken)
    {
        services.AddSingleton(paths);
        services.AddSingleton(_ => BuildInformationReader.Read());
        services.AddSingleton<IAnsiConsole>(provider =>
        {
            var console = new EscapeAwareAnsiConsole(AnsiConsole.Console, shutdownToken);
            TerminalSession.For(console).License = () => provider.GetRequiredService<IAppLicenseService>().Current;

            return console;
        });
        services.AddLogging(builder =>
        {
            builder.ClearProviders();
            builder.AddSerilog(Log.Logger, dispose: false);
        });

        services.AddSingleton<ICommandLineParser, CommandLineParser>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IAppLicenseService, AppLicenseService>();
        services.AddSingleton<AppLicenseGuard>();
        services.AddTransient<LicenseGuardHandler>();
        services.AddSingleton<ILocalizationService, LocalizationService>();
        services.AddSingleton(provider => ArtifactLimitConfiguration.Load(
            Environment.GetEnvironmentVariable, provider.GetRequiredService<ILocalizationService>()));
        services.AddSingleton(provider => ContextBudgetConfiguration.Load(
            Environment.GetEnvironmentVariable, provider.GetRequiredService<ILocalizationService>()));
        services.AddSingleton<SqliteDatabaseService>();
        services.AddSingleton<IDatabaseLifecycle>(provider => provider.GetRequiredService<SqliteDatabaseService>());
        services.AddSingleton<ISettingsStore>(provider => provider.GetRequiredService<SqliteDatabaseService>());
        services.AddSingleton<IProviderUsageStore>(provider => provider.GetRequiredService<SqliteDatabaseService>());
        services.AddSingleton<IPricingStore>(provider => provider.GetRequiredService<SqliteDatabaseService>());
        services.AddSingleton<IActivityAuditStore>(provider => provider.GetRequiredService<SqliteDatabaseService>());
        services.AddSingleton<IConversationHistoryStore>(provider => provider.GetRequiredService<SqliteDatabaseService>());
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IProjectBannerSchedule>(provider => new ProjectBannerSchedule(
            Path.Combine(paths.DataDirectory, "project-banner-date.txt"),
            Path.Combine(paths.DataDirectory, "opening-tip-date.txt"),
            TimeProvider.System,
            provider.GetRequiredService<ILogger<ProjectBannerSchedule>>()));
        services.AddSingleton<ICommandClipboard, CommandClipboard>();
        services.AddSingleton<IThemeCatalogService>(_ => new ThemeCatalogService(Path.Combine(AppContext.BaseDirectory, "themes")));
        services.AddSingleton<IEnvironmentSecretService, EnvironmentSecretService>();
        services.AddSingleton<ISensitiveDataRedactor, SensitiveDataRedactor>();
        services.AddSingleton<IPromptInjectionProtectionService, PromptInjectionProtectionService>();
        services.AddSingleton<IRuntimeContextService, RuntimeContextService>();
        services.AddSingleton<IPromptCatalogService, YamlPromptCatalogService>();
        services.AddSingleton<IAppGuideService, AppGuideService>();
        services.AddSingleton<IAiCostCalculator, AiCostCalculator>();
        services.AddSingleton<IActivityAuditService, ActivityAuditService>();
        services.AddSingleton<IConversationMemoryService, ConversationMemoryService>();
        services.AddSingleton<PersistentMemoryService>();
        services.AddSingleton<SkillsAndMemoryStore>();
        services.AddSingleton<MemoryReflectionService>();
        services.AddSingleton<ReminderService>();
        services.AddSingleton<SkillCatalogService>();
        services.AddSingleton<SettingsFeatureOverviewService>();
        services.AddSingleton<SetupSettingsService>();
        services.AddSingleton<SkillActionService>();
        services.AddSingleton<SkillsAndMemoryView>();
        services.AddSingleton<SkillsAndMemoryWorkflow>();
        services.AddSingleton<ICommandRiskAssessmentService, CommandRiskAssessmentService>();
        services.AddSingleton<CommandExecutionService>();
        services.AddSingleton<ICommandExecutionService, LicensedCommandExecutionService>();
        services.AddSingleton<IScriptLanguageCatalog, ScriptLanguageCatalog>();
        services.AddSingleton<IPortablePathService, PortablePathService>();
        services.AddSingleton<IExecutableLocationService, ExecutableLocationService>();
        services.AddSingleton<INerdFontInstallerService, NerdFontInstallerService>();

        services.AddHttpClient<IOpenAiService, OpenAiService>(client =>
        {
            client.Timeout = TimeSpan.FromMinutes(3);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("HelpMe/0.1");
        }).AddHttpMessageHandler<LicenseGuardHandler>();
        services.AddHttpClient<IPricingService, OpenAiPricingService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("HelpMe/0.1");
        }).AddHttpMessageHandler<LicenseGuardHandler>();

        services.AddSingleton<IConsoleShellView, ConsoleShellView>();
        services.AddSingleton<IPoorMarkdownRenderer, PoorMarkdownRenderer>();
        services.AddSingleton<IThemeView, ThemeView>();
        services.AddSingleton<ISetupView, FullscreenSetupView>();
        services.AddSingleton<IStatusView, StatusView>();
        services.AddSingleton<ICostsView, CostsView>();
        services.AddSingleton<IChatView, ChatView>();
        services.AddSingleton<IMemoryView, MemoryView>();
        services.AddSingleton<IMemoryManagerView, MemoryManagerView>();
        services.AddSingleton<IMemoryForgetView, MemoryForgetView>();
        services.AddSingleton<ICommandSuggestionView, CommandSuggestionView>();
        services.AddSingleton<IHelpView, HelpView>();
        services.AddSingleton<IAboutView, AboutView>();
        services.AddSingleton<ICommandInteraction, CommandAuthorizationView>();
        services.AddSingleton<IThirdPartyView, ThirdPartyView>();
        services.AddSingleton<IFirstRunView, FirstRunView>();
        services.AddSingleton<IHomeView, HomeView>();
        services.AddSingleton<IDesktopLauncherService, DesktopLauncherService>();
        services.AddSingleton<CommandGuideService>();
        services.AddSingleton<CommandGuideWorkflow>();
        services.AddSingleton<DiagnosticBundleService>();
        services.AddSingleton<IPortablePathView, PortablePathView>();
        services.AddSingleton<IExecutableLocationView, ExecutableLocationView>();
        services.AddSingleton<INerdFontView, NerdFontView>();

        services.AddSingleton<IAuthorizedCommandWorkflow, AuthorizedCommandWorkflow>();
        services.AddSingleton<ConversationTurnService>();
        services.AddSingleton<ConversationSessionService>();
        services.AddSingleton<IAiConversationWorkflow, AiConversationWorkflow>();
        services.AddSingleton<BoundedTextInput>();
        services.AddSingleton<DiagnosticWorkflow>();
        services.AddSingleton<ArtifactAssistant>();
        services.AddSingleton<ScriptArtifactService>();
        services.AddSingleton<IScriptView, ScriptView>();
        services.AddSingleton<ScriptWorkflow>();
        services.AddSingleton<PlanStore>();
        services.AddSingleton<IPlanView, PlanView>();
        services.AddSingleton<PlanWorkflow>();
        services.AddSingleton<FilePreviewService>();
        services.AddSingleton<IFilePreviewView, FilePreviewView>();
        services.AddSingleton<FilePreviewWorkflow>();
        services.AddSingleton<ApplicationActivityRecorder>();
        services.AddSingleton<SetupWorkflow>();
        services.AddSingleton<FirstRunWorkflow>();
        services.AddSingleton<MemoryManagerWorkflow>();
        services.AddSingleton<MemoryCommandWorkflow>();
        services.AddSingleton<InstallationWorkflow>();
        services.AddSingleton<HelpWorkflow>();
        services.AddSingleton<AboutWorkflow>();
        services.AddSingleton<AiCommandHandler>();
        services.AddSingleton<MemoryCommandHandler>();
        services.AddSingleton<InformationCommandHandler>();
        services.AddSingleton<SetupCommandHandler>();
        services.AddSingleton<IApplicationCommandRouter, ApplicationCommandRouter>();
        services.AddSingleton<IHelpMeApplication, HelpMeApplication>();

        return services;
    }

    #endregion

}
