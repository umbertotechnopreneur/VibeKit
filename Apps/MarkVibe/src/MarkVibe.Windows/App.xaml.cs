/* VBWR B
 *
 * Project: MarkVibe
 * Repository: https://github.com/umbertotechnopreneur/MarkVibe
 * Creator: Umberto Giacobbi | https://umbertogiacobbi.biz
 *
 * VibeWare: Human intent, AI execution, and plenty of tokens
 * Manifesto: https://umbertogiacobbi.biz/vibeware/manifesto
 *
 * Modified with AI: OpenAI Codex; readability revision; 2026-10-11
 * Human guidance: Umberto Giacobbi; repository readability rules and MIT licensing
 * Evidence: AI-DEVELOPMENT-DISCLOSURE.md; .github/tasks/archive.md
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * License: MIT (see LICENSE)
 *
 * VBWR E */
using MarkVibe.Core;
using MarkVibe.Native;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MarkVibe.Windows;
/// <summary>Starts the desktop workspace or the installer's optional default-app setup.</summary>
public partial class App : Application
{
    private Window? _window;
    private VibeWare.MemoryProtection.ProcessMemoryWatchdog? _memoryWatchdog;
    private ServiceProvider? _services;
    private IServiceScope? _windowScope;

    /// <summary>Loads WinUI resources before creating the desktop shell.</summary>
    public App() => InitializeComponent();

    /// <summary>Parses startup options and opens the desktop window, reporting initialization failures.</summary>
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var options = DesktopOptions.Parse(Environment.GetCommandLineArgs().Skip(1).ToArray());
        DesktopLog.Initialize(options.DataDirectory);
        UnhandledException += (_, failure) => DesktopLog.Error("application.dispatcherFailure", failure.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, failure) =>
        {
            if (failure.ExceptionObject is Exception error)
            {
                DesktopLog.Error("application.unhandledFailure", error);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, failure) => DesktopLog.Error("application.unobservedTask", failure.Exception);
        try
        {
            _services = BuildDesktopServices(options);
            _windowScope = _services.CreateScope();
            if (options.ConfigureFileAssociations)
            {
                var associations = _windowScope.ServiceProvider.GetRequiredService<MarkdownFileAssociations>();
                var root = new Grid();
                var setup = new Window { Title = "MarkVibe", Content = root };
                root.Loaded += async (_, _) =>
                {
                    try { await associations.OfferAsync(root.XamlRoot); }
                    finally { setup.Close(); }
                };
                _window = setup;
            }
            else
            {
                var dispatcher = DispatcherQueue.GetForCurrentThread();
                _memoryWatchdog = new VibeWare.MemoryProtection.ProcessMemoryWatchdog(
                    "MarkVibe", Path.Combine(options.DataDirectory, "logs"), 2_000_000_000,
                    () => dispatcher.TryEnqueue(() => _window?.Close()), showWindowsNotice: true, stopDescendants: true);
                _window = _windowScope.ServiceProvider.GetRequiredService<DesktopWindow>();
            }
            _window.Closed += OnClosed;
            _window.Activate();
        }
        catch (Exception error)
        {
            DisposeDesktopServices();
            _memoryWatchdog?.Dispose();
            DesktopLog.Error("application.startupFailure", error);
            throw;
        }
    }

    /// <summary>Registers a workspace model and its services with one lifetime per desktop window.</summary>
    private static ServiceProvider BuildDesktopServices(DesktopOptions options)
    {
        var services = new ServiceCollection();
        services.AddSingleton(options);
        services.AddSingleton(_ => new DesktopSettingsStore(options.DataDirectory));
        services.AddSingleton(_ => new Lazy<RecentLocations>(() => new RecentLocations(options.DataDirectory)));
        services.AddScoped(_ => new NativeFiles(options.DataDirectory));
        services.AddScoped<MarkdownParser>();
        services.AddScoped<DesktopWorkspaceModel>();
        services.AddScoped<DesktopDocumentFiles>();
        services.AddScoped(provider => new CurrentDocumentWatcher(provider.GetRequiredService<DesktopWorkspaceModel>(),
            DispatcherQueue.GetForCurrentThread()));
        services.AddScoped<DesktopCommandService>();
        services.AddScoped<DesktopThemeService>();
        services.AddScoped<DesktopDialogService>();
        services.AddScoped<DesktopAlertService>();
        services.AddScoped<DesktopNavigationService>();
        services.AddScoped<DesktopPageSearchService>();
        services.AddScoped<DesktopFindService>();
        services.AddScoped<MarkdownFileAssociations>();
        services.AddDesktopAi(options);
        services.AddScoped<DocumentRendererEnvironment>();
        services.AddScoped<DocumentRendererRequests>();
        services.AddScoped<WindowsMapModelFactory>();
        services.AddScoped(provider => new DesktopWindow(provider.GetRequiredService<DesktopOptions>(),
            provider.GetRequiredService<DesktopWorkspaceModel>(), provider.GetRequiredService<DesktopCommandService>(),
            provider.GetRequiredService<DesktopDialogService>(), provider.GetRequiredService<DesktopAlertService>(),
            provider.GetRequiredService<DesktopThemeService>(), provider.GetRequiredService<DesktopNavigationService>(),
            provider.GetRequiredService<DesktopDocumentFiles>(), provider.GetRequiredService<CurrentDocumentWatcher>(),
            provider.GetRequiredService<DesktopPageSearchService>(), provider.GetRequiredService<DesktopFindService>(),
            provider.GetRequiredService<AiConnectionService>(),
            provider.GetRequiredService<WindowsAiSession>(), provider.GetRequiredService<DocumentRendererEnvironment>(),
            provider.GetRequiredService<DocumentRendererRequests>(), provider.GetRequiredService<WindowsMapModelFactory>(),
            provider.GetRequiredService<MarkdownFileAssociations>()));
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    /// <summary>Releases the scoped model and services after the window has detached its presenters.</summary>
    private void DisposeDesktopServices()
    {
        _windowScope?.Dispose();
        _windowScope = null;
        _services?.Dispose();
        _services = null;
    }

    /// <summary>Records normal shutdown without changing the application's exit status.</summary>
    private void OnClosed(object sender, WindowEventArgs args)
    {
        DisposeDesktopServices();
        _memoryWatchdog?.Dispose();
        DesktopLog.Write("info", "application.exit");
        DesktopLog.Shutdown();
    }
}
