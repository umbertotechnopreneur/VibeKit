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

using Microsoft.Extensions.Logging;
using HelpMe.Models;
using HelpMe.Services;
using HelpMe.Views;

namespace HelpMe.Application;

/// <summary>Starts the application with parsed arguments and shared session settings.</summary>
public interface IHelpMeApplication
{

    #region Methods

    /// <summary>Parses invocation arguments, initializes the session, and returns the selected workflow's exit code.</summary>
    Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken);

    #endregion

}

/// <summary>Initializes the application and routes a parsed command through the appropriate workflow.</summary>
public sealed class HelpMeApplication : IHelpMeApplication
{

    #region Fields

    private readonly ICommandLineParser _parser;
    private readonly IDatabaseLifecycle _database;
    private readonly ISettingsService _settings;
    private readonly IEnvironmentSecretService _secrets;
    private readonly IPromptCatalogService _prompts;
    private readonly IPricingService _pricing;
    private readonly IApplicationCommandRouter _commands;
    private readonly ApplicationActivityRecorder _activity;
    private readonly ILocalizationService _text;
    private readonly IConsoleShellView _shell;
    private readonly IHelpView _helpView;
    private readonly IFirstRunView _firstRunView;
    private readonly FirstRunWorkflow _firstRun;
    private readonly IHomeView _home;
    private readonly DiagnosticBundleService _diagnosticBundles;
    private readonly ILogger<HelpMeApplication> _logger;
    private readonly IThemeCatalogService _themes;
    private readonly AppLicenseGuard _license;
    private readonly AboutWorkflow _about;

    #endregion

    #region Initialization

    /// <summary>Creates the application orchestrator while keeping business services independent from Spectre views.</summary>
    public HelpMeApplication(
        ICommandLineParser parser,
        IDatabaseLifecycle database,
        ISettingsService settings,
        IEnvironmentSecretService secrets,
        IPromptCatalogService prompts,
        IPricingService pricing,
        IApplicationCommandRouter commands,
        ApplicationActivityRecorder activity,
        ILocalizationService text,
        IConsoleShellView shell,
        IHelpView helpView,
        ILogger<HelpMeApplication> logger,
        IThemeCatalogService themes,
        IFirstRunView firstRunView,
        FirstRunWorkflow firstRun,
        IHomeView home,
        DiagnosticBundleService diagnosticBundles,
        AppLicenseGuard license,
        AboutWorkflow about)
    {
        _parser = parser;
        _database = database;
        _settings = settings;
        _secrets = secrets;
        _prompts = prompts;
        _pricing = pricing;
        _commands = commands;
        _activity = activity;
        _text = text;
        _shell = shell;
        _helpView = helpView;
        _logger = logger;
        _themes = themes;
        _firstRunView = firstRunView;
        _firstRun = firstRun;
        _home = home;
        _diagnosticBundles = diagnosticBundles;
        _license = license;
        _about = about;
    }

    #endregion

    #region Methods

    /// <summary>Parses one invocation, initializes local state, and dispatches the selected CLI or interactive flow.</summary>
    /// <param name="args">The command-line arguments for the invocation.</param>
    /// <param name="cancellationToken">The token used to cancel application work.</param>
    /// <exception cref="ArgumentNullException">The argument collection is null.</exception>
    public async Task<int> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        _text.SetLanguage(SupportedLanguages.ResolveSystemLanguage());
        var parse = _parser.Parse(args);

        if (!parse.Succeeded)
        {
            _shell.RenderError(parse.Error ?? _text.Text("Cli.Invalid"));
            _helpView.RenderStatic();

            return 2;
        }

        var options = parse.Options!;
        _shell.Configure(new ConsoleRenderOptions(options.NoAnimation, options.NoEmoji));
        _text.SetLanguage(options.Language ?? SupportedLanguages.ResolveSystemLanguage());

        if (!await CheckLicenseAsync(options.Command, cancellationToken).ConfigureAwait(false)) return 3;

        if (options.Command == AppCommand.About) return _about.Run(options, cancellationToken);

        var utility = await RunUtilityAsync(options.Command, cancellationToken).ConfigureAwait(false);
        if (utility.HasValue) return utility.Value;

        if (options.Command == AppCommand.Reset && options.ResetAll)
        {
            await ResetAllAsync(cancellationToken).ConfigureAwait(false);
            return 0;
        }

        if (options.Command == AppCommand.Help && !_license.AllowsCommands)
        {
            // Static help cannot open the memory manager or other operational workflows.
            _helpView.RenderStatic();

            return 0;
        }


        try
        {
            await _database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (UnsupportedDatabaseSchemaException exception)
        {
            _shell.RenderError(_text.Text("Error.UnsupportedDatabaseSchema", exception.FoundVersion, exception.ExpectedVersion));
            return 1;
        }

        var promptCount = (await _prompts.ListAsync(cancellationToken).ConfigureAwait(false)).Count;
        var settings = await _settings.LoadAsync(cancellationToken).ConfigureAwait(false);
        settings = CommandShellResolver.ForInvocation(settings, options.Shell);
        _shell.ApplyNerdFontPreference(settings.UseNerdFontIcons);

        if (_themes is not null)
        {
            TerminalTheme.Apply(_themes.Resolve(settings.Theme));
        }

        _text.SetLanguage(options.Language ?? settings.Language);

        if (options.Command is not (AppCommand.Setup or AppCommand.AiSettings or AppCommand.Theme))
        {
            settings = settings with { Language = _text.Language };
        }

        if (settings.IsFirstRun && options.Command == AppCommand.Help)
        {
            _helpView.RenderStatic();

            return 0;
        }

        var hasApiKey = _secrets.IsConfigured(settings.ApiKeyVariable);
        var commandName = ToCommandName(options.Command);
        _logger.LogInformation("Startup route selected. Command={Command}, FirstRun={FirstRun}, Interactive={Interactive}, Language={Language}",
            commandName, settings.IsFirstRun, IsInteractive, _text.Language);

        if (!settings.IsFirstRun && options.Command != AppCommand.Main)
        {
            _shell.RenderHeader(commandName, settings, hasApiKey);
        }

        try
        {
            if (options.Command == AppCommand.Reset)
            {
                await RestartSetupAsync(settings, cancellationToken).ConfigureAwait(false);

                return 0;
            }

            if (settings.IsFirstRun)
            {
                if (!IsInteractive)
                {
                    _firstRunView.RenderSetupRequired();

                    return 0;
                }

                CommandPreconditions.RequireInteractive(_text);

                var openHome = options.Command == AppCommand.Main;
                var destination = await _firstRun.RunAsync(settings, openHome, cancellationToken).ConfigureAwait(false);
                if (destination == FirstRunDestination.Practice)
                {
                    var saved = await _settings.LoadAsync(cancellationToken).ConfigureAwait(false);
                    var chatSettings = CommandShellResolver.ForInvocation(saved, options.Shell);
                    await _commands.DispatchAsync(options with { Command = AppCommand.Chat, PracticeFirstCommand = true },
                        chatSettings, promptCount, cancellationToken).ConfigureAwait(false);
                }

                return openHome && destination is FirstRunDestination.Home or FirstRunDestination.Practice
                    ? await RunHomeAsync(options, promptCount, cancellationToken).ConfigureAwait(false)
                    : 0;
            }

            if (ShouldRefreshPricing(options.Command, settings))
            {
                await TryRefreshPricingAsync(settings, force: options.Command == AppCommand.Costs, cancellationToken).ConfigureAwait(false);
            }

            var exitCode = options.Command == AppCommand.Main
                ? await RunHomeAsync(options, promptCount, cancellationToken).ConfigureAwait(false)
                : await _commands.DispatchAsync(options, settings, promptCount, cancellationToken).ConfigureAwait(false);

            return exitCode;
        }
        catch (ApplicationExitRequestedException)
        {
            return 0;
        }
        catch (InteractiveFlowCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _shell.RenderNotice(_text.Text("Common.Cancelled"));
            await _activity.TryRecordAsync(commandName, "cancelled", null, new { reason = "escape" }).ConfigureAwait(false);

            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _shell.RenderNotice(_text.Text("Common.Cancelled"));

            return 130;
        }
        catch (AppLicenseDeniedException exception)
        {
            _shell.RenderLicenseDenied(exception.License);
            await _activity.TryRecordAsync(commandName, "failed", null, new { error = exception.GetType().Name }).ConfigureAwait(false);
            return 1;
        }
        catch (Exception exception) when (exception is OpenAiRequestException
                                          or HttpRequestException
                                          or TaskCanceledException
                                          or System.Text.Json.JsonException
                                          or InvalidOperationException
                                          or ConversationLimitException)
        {
            _logger.LogWarning("HelpMe command failed. Command={Command}, ErrorType={ErrorType}, StackTrace={StackTrace}",
                commandName, exception.GetType().Name, new System.Diagnostics.StackTrace(exception, fNeedFileInfo: false).ToString());
            _shell.RenderError(FormatErrorMessage(exception, _text, OperatingSystem.IsWindows()));
            await _activity.TryRecordAsync(commandName, "failed", null, new { error = exception.GetType().Name }).ConfigureAwait(false);

            return 1;
        }
    }

    #endregion

    #region Implementation

    /// <summary>Routes numbered home choices to the existing workflows and returns here when each one ends.</summary>
    private async Task<int> RunHomeAsync(CommandLineOptions options, int promptCount, CancellationToken cancellationToken)
    {
        if (!IsInteractive)
        {
            _home.RenderNonInteractive();

            return 0;
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!await CheckLicenseAsync(AppCommand.Main, cancellationToken).ConfigureAwait(false)) return 3;

            var current = await _settings.LoadAsync(cancellationToken).ConfigureAwait(false);
            _shell.ApplyNerdFontPreference(current.UseNerdFontIcons);
            _text.SetLanguage(options.Language ?? current.Language);
            current = CommandShellResolver.ForInvocation(current with { Language = _text.Language }, options.Shell);

            if (_themes is not null)
            {
                TerminalTheme.Apply(_themes.Resolve(current.Theme));
            }

            _logger.LogInformation("Home menu opened.");
            var action = await _home.ChooseAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Home menu choice. Action={Action}", action);

            if (action == HomeAction.Exit)
            {
                return 0;
            }

            try
            {
                CommandLineOptions invocation;
                if (action == HomeAction.Catalog)
                {
                    var arguments = await _home.ChooseCommandAsync(current.MaxMessageCharacters, cancellationToken).ConfigureAwait(false);
                    if (arguments is null) continue;
                    var parsed = _parser.Parse(arguments);
                    if (!parsed.Succeeded)
                    {
                        _shell.RenderWarning(parsed.Error ?? _text.Text("Cli.Invalid"));
                        await _home.WaitForReturnAsync(cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                    invocation = parsed.Options! with
                    {
                        Language = options.Language,
                        Shell = options.Shell,
                        NoEmoji = options.NoEmoji,
                        NoAnimation = options.NoAnimation
                    };
                }
                else
                {
                    string? query = null;
                    if (action is HomeAction.Script or HomeAction.Diagnose)
                    {
                        query = await _home.ReadRequestAsync(action, current.MaxMessageCharacters, cancellationToken).ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(query)) continue;
                    }
                    var command = action switch
                    {
                        HomeAction.Chat => AppCommand.Chat,
                        HomeAction.Script => AppCommand.Script,
                        HomeAction.Diagnose => AppCommand.Diagnose,
                        HomeAction.Memories => AppCommand.Memories,
                        HomeAction.Skills => AppCommand.Skills,
                        HomeAction.Settings => AppCommand.Setup,
                        HomeAction.Help => AppCommand.Help,
                        HomeAction.About => AppCommand.About,
                        _ => throw new InvalidOperationException("Unsupported home action.")
                    };
                    invocation = options with { Command = command, Query = query };
                }

                if (invocation.Command is AppCommand.Reset or AppCommand.PrepareLogs or AppCommand.Lenna)
                {
                    if (!await CheckLicenseAsync(invocation.Command, cancellationToken).ConfigureAwait(false)) continue;
                    if (invocation.Command == AppCommand.Reset)
                    {
                        if (invocation.ResetAll) await ResetAllAsync(cancellationToken).ConfigureAwait(false);
                        else await RestartSetupAsync(current, cancellationToken).ConfigureAwait(false);
                        return 0;
                    }
                    await RunUtilityAsync(invocation.Command, cancellationToken).ConfigureAwait(false);
                    await _home.WaitForReturnAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }
                if (ShouldRefreshPricing(invocation.Command, current))
                    await TryRefreshPricingAsync(current, force: invocation.Command == AppCommand.Costs, cancellationToken).ConfigureAwait(false);

                await _commands.DispatchAsync(invocation, current, promptCount, cancellationToken).ConfigureAwait(false);
                if (action == HomeAction.Catalog)
                    await _home.WaitForReturnAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (InteractiveFlowCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _shell.RenderNotice(_text.Text("Common.Cancelled"));
            }
            catch (AppLicenseDeniedException exception)
            {
                _shell.RenderLicenseDenied(exception.License);
                if (action == HomeAction.Catalog)
                    await _home.WaitForReturnAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && exception is
                OpenAiRequestException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException
                or InvalidOperationException or ConversationLimitException)
            {
                _logger.LogWarning("Home action failed. Action={Action}, ErrorType={ErrorType}, StackTrace={StackTrace}",
                    action, exception.GetType().Name, new System.Diagnostics.StackTrace(exception, fNeedFileInfo: false).ToString());
                _shell.RenderError(FormatErrorMessage(exception, _text, OperatingSystem.IsWindows()));
                if (action == HomeAction.Catalog)
                    await _home.WaitForReturnAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Checks entitlement before a terminal action and presents a refusal at the host boundary.</summary>
    private async Task<bool> CheckLicenseAsync(AppCommand command, CancellationToken cancellationToken)
    {
        if (await _license.CheckAsync(command, cancellationToken).ConfigureAwait(false)) return true;

        _shell.RenderLicenseDenied(_license.Current);
        return false;
    }

    /// <summary>Runs commands that operate independently of the settings database.</summary>
    private async Task<int?> RunUtilityAsync(AppCommand command, CancellationToken cancellationToken)
    {
        if (command == AppCommand.Lenna)
        {
            var result = await VibeKit.Terminal.LennaConsole.WriteAsync(cancellationToken).ConfigureAwait(false);
            if (result == VibeKit.Terminal.LennaResult.Displayed) return 0;

            _shell.RenderError(result == VibeKit.Terminal.LennaResult.InvalidLocalImage
                ? _text.Text("Lenna.Unavailable", VibeKit.Terminal.LennaConsole.AssetPath)
                : _text.Text("Lenna.DownloadUnavailable"));
            return 1;
        }

        if (command == AppCommand.PrepareLogs)
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var result = await _diagnosticBundles.PrepareAsync(desktop, cancellationToken).ConfigureAwait(false);
            _shell.RenderSuccess(_text.Text("Logs.Prepared", result.Path, result.LogFileCount));
            _shell.RenderNotice(_text.Text("Logs.ReviewBeforeSending"));

            return 0;
        }
        return null;
    }

    /// <summary>Recreates the explicitly reset database and restarts onboarding on the next launch.</summary>
    private async Task ResetAllAsync(CancellationToken cancellationToken)
    {
        await _database.ResetAsync(cancellationToken).ConfigureAwait(false);
        var settings = await _settings.LoadAsync(cancellationToken).ConfigureAwait(false);
        await RestartSetupAsync(settings, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Resets onboarding and direct execution while preserving the other stored settings.</summary>
    private async Task RestartSetupAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        await _settings.SaveAsync(settings with
        {
            SetupCompleted = false,
            DirectModeEnabled = false,
            UpdatedAt = DateTimeOffset.UtcNow
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Refreshes official pricing and optional organization costs without blocking unrelated app work on failure.</summary>
    private async Task TryRefreshPricingAsync(AppSettings settings, bool force, CancellationToken cancellationToken)
    {
        _shell.WriteLine();
        try
        {
            var result = force
                ? await _shell.RunWithStatusAsync(_text.Text("Costs.Refreshing"),
                    () => _pricing.RefreshDailyIfNeededAsync(settings, true, cancellationToken)).ConfigureAwait(false)
                : await _pricing.RefreshDailyIfNeededAsync(settings, false, cancellationToken).ConfigureAwait(false);

            if (force)
            {
                _shell.RenderSuccess(_text.Text("Costs.Refreshed"));
                _shell.RenderMuted(_text.Text("Costs.DailySyncHint"));
            }

            if (force || result.PricesRefreshed || result.OrganizationCostRows > 0)
            {
                await _activity.TryRecordAsync("pricing_refresh", "completed", null, result).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OpenAiRequestException or InvalidDataException or TaskCanceledException)
        {
            _logger.LogWarning("Daily pricing refresh failed; cached data remains available. ErrorType={ErrorType}", exception.GetType().Name);

            if (force)
            {
                _shell.RenderWarning(FormatErrorMessage(exception, _text, OperatingSystem.IsWindows()));
            }
        }
    }

    #endregion

    #region Methods

    /// <summary>Adds the localized terminal-restart guidance to Windows authentication failures.</summary>
    internal static string FormatErrorMessage(Exception exception, ILocalizationService text, bool isWindows)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(text);

        return exception is OpenAiRequestException { StatusCode: 401 }
            ? AppendKeyRestartHint(exception.Message, text, isWindows)
            : exception.Message;
    }

    /// <summary>Appends the localized key-refresh guidance when Windows may retain a stale process value.</summary>
    internal static string AppendKeyRestartHint(string message, ILocalizationService text, bool isWindows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentNullException.ThrowIfNull(text);

        return isWindows
            ? $"{message}{Environment.NewLine}{text.Text("Error.KeyRestartRequired")}"
            : message;
    }

    #endregion

    #region Implementation

    /// <summary>Chooses commands where daily pricing is relevant and network access is expected.</summary>
    private static bool ShouldRefreshPricing(AppCommand command, AppSettings settings) =>
        settings.SetupCompleted && command is (AppCommand.Status or AppCommand.Query or AppCommand.Direct or AppCommand.Chat or AppCommand.TestAi or AppCommand.Costs);

    /// <summary>Returns the stable status-bar name for a parsed command.</summary>
    private static string ToCommandName(AppCommand command) => command switch
    {
        AppCommand.TestAi => "test-ai",
        AppCommand.AiSettings => "ai-settings",
        AppCommand.Theme => "theme",
        AppCommand.InstallFont => "install-font",
        AppCommand.PrepareLogs => "prepare-logs",
        AppCommand.ThirdParty => "third-party",
        _ => command.ToString().ToLowerInvariant()
    };

    #endregion

    #region Properties

    private static bool IsInteractive => CommandPreconditions.IsInteractive;

    #endregion

}
