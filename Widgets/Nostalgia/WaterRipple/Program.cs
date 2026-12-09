using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.AppLifecycle;
using Serilog;
using Tools.Widgets;
using VirtualKey = Windows.System.VirtualKey;

namespace WaterRipple;

public partial class App : Application
{
    private MainWindow? window;
    private SettingsStore? store;
    private EventWaitHandle? relaunchSignal;
    private bool startAtSignIn, background, panelOnly;

    [STAThread]
    private static void Main()
    {
        string[] arguments = Environment.GetCommandLineArgs();
        if (Array.IndexOf(arguments, WindowsSignIn.RemoveArgument) >= 0)
        {
            StartupService.SignIn.Remove();
            return;
        }
#if DEBUG
        if (Array.IndexOf(arguments, "--check-resource-guard") >= 0) { Environment.ExitCode = ResourceChecks.Run(); return; }
        if (Array.IndexOf(arguments, "--check-settings") >= 0) { Environment.ExitCode = SettingsChecks.Run(); return; }
        if (Array.IndexOf(arguments, "--check-logging") >= 0) { Environment.ExitCode = LoggingChecks.Run(); return; }
        if (Array.IndexOf(arguments, "--check-capabilities") >= 0)
        {
            int hr = Native.RippleCheckCapabilities(0, 0, 1, 1, out var caps);
            Console.WriteLine($"HRESULT=0x{hr:X8}; GPU={caps.AdapterName}; DedicatedVRAM={caps.DedicatedVideoMemory}; SharedMemory={caps.SharedSystemMemory}; FeatureLevel=0x{caps.FeatureLevel:X}; Supported={caps.Supported}; Reason={caps.Reason}");
            Environment.ExitCode = hr < 0 ? 1 : 0; return;
        }
#endif
        WinRT.ComWrappersSupport.InitializeComWrappers();
        bool launcherBackground = Array.IndexOf(arguments, "--nostalgia-background") >= 0;
        bool launcherPanel = Array.IndexOf(arguments, "--nostalgia-panel") >= 0;
#if DEBUG
        launcherBackground |= Array.IndexOf(arguments, "--check-launcher-startup") >= 0;
#endif
        bool startAtSignIn = Array.IndexOf(arguments, WindowsSignIn.StartArgument) >= 0
            || (!launcherBackground && !launcherPanel && IsStartupTaskActivation());
        if (startAtSignIn && LauncherEffectPreferences.LauncherManagesSignIn("WaterRipple", "Water Ripple")) return;
#if DEBUG
        startAtSignIn |= Array.IndexOf(arguments, "--check-hidden-startup") >= 0;
#endif

        bool background = startAtSignIn || launcherBackground;
        bool panelOnly = !startAtSignIn && launcherPanel;

        // Share one instance across the installed package, its alias and local builds.
        using var identity = WindowsIdentity.GetCurrent();
        string instanceName = $@"Local\VibeWare.WaterRipple.{identity.User?.Value}";
        using var activation = new EventWaitHandle(false, EventResetMode.AutoReset, instanceName + ".Activate");
        using var instance = new Mutex(false, instanceName + ".Instance");
        bool isPrimary;
        try { isPrimary = instance.WaitOne(0); }
        catch (AbandonedMutexException) { isPrimary = true; }
        if (!isPrimary)
        {
            if (!background) activation.Set();
            return;
        }

        try { RunApplication(activation, startAtSignIn, background, panelOnly); }
        finally { instance.ReleaseMutex(); }
    }

    private static bool IsStartupTaskActivation() =>
        AppInstance.GetCurrent().GetActivatedEventArgs().Kind == ExtendedActivationKind.StartupTask;

    private static void RunApplication(EventWaitHandle activation, bool startAtSignIn, bool background, bool panelOnly)
    {
        LoggingService.Initialize();
        DispatcherQueue? dispatcher = null;
        using var memoryWatchdog = new VibeWare.MemoryProtection.ProcessMemoryWatchdog(
            "Water Ripple Studio", Tools.Widgets.VibeWareDiagnostics.GetLogDirectory(LoggingService.AppId),
            1_000_000_000, () => Volatile.Read(ref dispatcher)?.TryEnqueue(() =>
            {
                if (Current is App app && app.window is { } mainWindow) mainWindow.Controller.RequestMemoryShutdown();
                else Current.Exit();
            }), showWindowsNotice: true);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            var ex = e.ExceptionObject as Exception;
            Log.Fatal(ex, "Unhandled process exception HRESULT={HResult:X8} Terminating={Terminating}", ex?.HResult, e.IsTerminating);
            LoggingService.Shutdown();
        };
        try
        {
            Log.Information("Starting application PID={ProcessId} Version={Version} Windows={WindowsVersion} Architecture={Architecture} StartupTask={StartupTask}",
                Environment.ProcessId, typeof(App).Assembly.GetName().Version, Environment.OSVersion.Version,
                RuntimeInformation.ProcessArchitecture, startAtSignIn);
            BetaExpiry.Run("Water Ripple", Start, _ =>
            {
                var queue = DispatcherQueue.GetForCurrentThread();
                Log.Information("WinUI dispatcher started");
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                new App { relaunchSignal = activation, startAtSignIn = startAtSignIn, background = background, panelOnly = panelOnly };
                Volatile.Write(ref dispatcher, queue);
            }, () => (Current as App)?.window?.Controller.StopScreen());
        }
        catch (Exception ex) { Log.Fatal(ex, "Application startup failed HRESULT={HResult:X8}", ex.HResult); throw; }
        finally { Log.Information("Application stopped"); LoggingService.Shutdown(); }
    }

    public App()
    {
        UnhandledException += (_, e) =>
        {
            Log.Fatal(e.Exception, "Unhandled WinUI exception HRESULT={HResult:X8}", e.Exception.HResult);
            LoggingService.Shutdown();
        };
        Log.Information("Initializing WinUI resources");
        InitializeComponent();
        Log.Information("WinUI resources initialized");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (window is not null)
        {
            window.Controller.ActivateExistingInstance();
            return;
        }
        try { CreateMainWindow(); }
        catch (Exception ex)
        {
#if DEBUG
            Console.Error.WriteLine(ex);
#endif
            Log.Fatal(ex, "Main window construction or activation failed HRESULT={HResult:X8}", ex.HResult);
            LoggingService.Shutdown();
            throw;
        }
    }

    private void CreateMainWindow()
    {
        Log.Information("Loading Studio settings");
        StudioModel? model = null;
        string pendingError = "";
        Microsoft.UI.Dispatching.DispatcherQueue? persistenceDispatcher = null;
        void UpdatePersistenceError(string message)
        {
            if (persistenceDispatcher is null) pendingError = message;
            else persistenceDispatcher.TryEnqueue(() =>
            {
                if (model is not null) model.State.PersistenceError = message;
            });
        }
        store = new SettingsStore(onError: ex =>
        {
            Log.Error(ex, "Settings persistence failed");
            UpdatePersistenceError("Settings could not be saved: " + ex.Message);
        }, onSaved: () => UpdatePersistenceError(""));
        AppSettings settings;
        try { settings = store.Load(); }
        catch (InvalidDataException error)
        {
            Log.Error(error, "Could not load Water Ripple settings");
            store.Dispose();
            Native.MessageBox(0, error.Message, "Water Ripple could not start", 0x10);
            Environment.ExitCode = 1;
            Exit();
            return;
        }
        model = new StudioModel(settings);
        model.State.PersistenceError = pendingError;
        store.Attach(model.Settings);
        Log.Information("Constructing Studio window");
        var mainWindow = new MainWindow(model, background, store.FlushAsync, () => store.DiscardAsync().AsTask());
        window = mainWindow;
        var dispatcher = mainWindow.DispatcherQueue;
        persistenceDispatcher = dispatcher;
        RegisteredWaitHandle? activationListener = null;
        if (relaunchSignal is not null)
        {
            activationListener = ThreadPool.RegisterWaitForSingleObject(relaunchSignal, (_, _) =>
            {
                dispatcher.TryEnqueue(() =>
                {
                    if (ReferenceEquals(window, mainWindow)) mainWindow.Controller.ActivateExistingInstance();
                });
            }, null, Timeout.Infinite, executeOnlyOnce: false);
        }
        var control = mainWindow.Controller.CreateEffectControl();
        mainWindow.Closed += (_, _) =>
        {
            control.Dispose();
            window = null;
            activationListener?.Unregister(null);
            // The close sequence awaited FlushAsync before allowing native Window.Close.
            store.Dispose();
            Exit();
        };
        Log.Information("Studio window constructed StartupTask={StartupTask}", startAtSignIn);
        if (background)
        {
            mainWindow.Controller.StartInBackground(startAtSignIn);
            mainWindow.FinishHiddenStartup();
#if DEBUG
            bool checkLauncher = Array.IndexOf(Environment.GetCommandLineArgs(), "--check-launcher-startup") >= 0;
            if (checkLauncher || Array.IndexOf(Environment.GetCommandLineArgs(), "--check-hidden-startup") >= 0)
                mainWindow.Controller.CheckHiddenStartup(checkLauncher);
#endif
        }
        else
        {
            StartupSplash.Attach(mainWindow, "Water Ripple", "Assets/WaterRipple.ico");
            if (panelOnly) mainWindow.Controller.OpenPanelWithoutStartingEffect();
            mainWindow.Activate();
        }
        Log.Information("Application started Version={Version} StartupTask={StartupTask}", typeof(App).Assembly.GetName().Version, startAtSignIn);
    }
}

internal sealed class MainWindow : Window
{
    internal StudioController Controller { get; }
    private readonly IntPtr startupHandle;
    private readonly bool startupWasLayered;
    private bool startupTransparent;

    internal MainWindow(StudioModel model, bool startHidden, Func<System.Threading.Tasks.Task<bool>> flushSettings,
        Func<System.Threading.Tasks.Task> discardSettings)
    {
        if (startHidden)
        {
            // The native window may be exposed before XAML has finished building.
            // Keep even its non-client area transparent until it is in the tray.
            startupHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            long style = Native.GetWindowLongPtr(startupHandle, -20).ToInt64();
            startupWasLayered = (style & 0x00080000L) != 0;
            Marshal.SetLastPInvokeError(0);
            IntPtr previous = Native.SetWindowLongPtr(startupHandle, -20, new IntPtr(style | 0x00080000L));
            if (previous == IntPtr.Zero && Marshal.GetLastPInvokeError() != 0)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            if (!Native.SetLayeredWindowAttributes(startupHandle, 0, 0, 2))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            startupTransparent = true;
        }
        Title = "VibeWare – Water Ripple";
        var root = new Grid { DataContext = model };
        EffectStudioLayout.Initialize(this, root, "Water Ripple", "WaterRipple");
        if (startHidden)
        {
            if (AppWindow.Presenter is not OverlappedPresenter presenter)
                throw new InvalidOperationException("The startup window requires an overlapped presenter.");
            // Establish the native startup show state while the transparency guard is
            // still in place, before constructing services or starting capture.
            AppWindow.Show(false);
            presenter.Minimize(false);
            Log.Information("Startup main window initially minimized Visible={Visible} Minimized={Minimized} Foreground={Foreground}",
                Native.IsWindowVisible(startupHandle), Native.IsIconic(startupHandle), Native.GetForegroundWindow() == startupHandle);
#if DEBUG
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "--check-hidden-startup") >= 0)
            {
                if (!Native.IsIconic(startupHandle) || Native.GetForegroundWindow() == startupHandle)
                    throw new InvalidOperationException("Sign-in startup did not minimize without taking focus before service initialization.");
                Console.WriteLine("PASS sign-in Studio is minimized without focus before services and capture initialize");
            }
#endif
        }
        Ui.AttachAppearance(this, root, model.Settings);
        Controller = new StudioController(model, this, root, flushSettings, discardSettings);
        var effectSwitch = new ToggleSwitch();
        var effectStatus = Ui.Text("Checking the display GPU…", 13);
        var emergency = new EffectStudioLayout.EmergencyShortcutRow("Ctrl + Alt + Shift + W", "Emergency exit shortcut");
        Ui.Bind(emergency.Toggle, ToggleSwitch.IsOnProperty, model.Settings,
            nameof(AppSettings.EmergencyShortcutEnabled), BindingMode.TwoWay);
        var statusBar = EffectStudioLayout.StatusBar(effectStatus, effectSwitch, isActive: () => model.State.IsCaptureValid);
        var gpuNotice = new InfoBar
        {
            Title = "Screen effect unavailable",
            Severity = InfoBarSeverity.Error,
            IsClosable = false,
            IsOpen = false,
            Margin = new Thickness(12, 0, 12, 8),
            ActionButton = new Button { Content = "Recheck GPU", Command = Controller.RestartCommand }
        };
        var statusHeader = new StackPanel();
        statusHeader.Children.Add(statusBar);
        statusHeader.Children.Add(gpuNotice);
        Grid.SetRow(statusHeader, 0);
        root.Children.Add(statusHeader);

        bool syncingEffect = false, changingEffect = false;
        void RefreshEffectSwitch()
        {
            syncingEffect = true;
            effectSwitch.IsOn = model.State.EffectEnabled;
            effectSwitch.IsEnabled = !changingEffect && (model.State.EffectEnabled || model.State.CanApply);
            syncingEffect = false;
        }
        void RefreshEmergencyStatus()
        {
            string status = model.State.EmergencyShortcutStatus;
            emergency.SetStatus(status, status == EmergencyShortcut.RegisteredStatus);
        }
        void RefreshGpuNotice()
        {
            gpuNotice.Message = model.State.CapabilityText;
            gpuNotice.IsOpen = !model.State.CanApply && model.State.CapabilityText != "Checking the display GPU…";
        }
        void EffectStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(AppState.EffectEnabled) or nameof(AppState.CanApply))
                RefreshEffectSwitch();
            if (e.PropertyName == nameof(AppState.StatusMessage)) effectStatus.Text = model.State.StatusMessage;
            if (e.PropertyName == nameof(AppState.EmergencyShortcutStatus)) RefreshEmergencyStatus();
            if (e.PropertyName is nameof(AppState.CanApply) or nameof(AppState.CapabilityText)) RefreshGpuNotice();
        }
        effectSwitch.Toggled += async (_, _) =>
        {
            if (syncingEffect || changingEffect || effectSwitch.IsOn == model.State.EffectEnabled) return;
            changingEffect = true;
            effectSwitch.IsEnabled = false;
            try { await Controller.ToggleScreenAsync(); }
            finally
            {
                changingEffect = false;
                RefreshEffectSwitch();
            }
        };
        model.State.PropertyChanged += EffectStateChanged;
        RefreshEffectSwitch();
        RefreshEmergencyStatus();
        var controls = new RippleView(model, Controller, this, root, effectSwitch);
        Grid.SetRow(controls, 1);
        root.Children.Add(controls);
        var footer = EffectStudioLayout.FooterBar(emergency,
            WidgetFooter.Create("Water Ripple", () => AboutWindow.Show(this, model.Settings)));
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        root.Loaded += (_, _) => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Controller.SurfaceLoaded);
        root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) => { e.Handled = Controller.HandleKey(e.Key); }), true);
        Closed += (_, _) =>
        {
            model.State.PropertyChanged -= EffectStateChanged;
            Controller.Dispose();
        };
    }

    internal void FinishHiddenStartup()
    {
        if (!startupTransparent) return;
        // Successful tray startup stays hidden. If the shell rejects the tray icon,
        // leave a minimized taskbar entry instead of opening the full control window.
        bool inTray = Controller.IsInTray;
        if (inTray) AppWindow.Hide();
        else
        {
            AppWindow.Show(false);
            if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.Minimize(false);
        }
        if (!Native.SetLayeredWindowAttributes(startupHandle, 0, 255, 2))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        if (!startupWasLayered)
        {
            long style = Native.GetWindowLongPtr(startupHandle, -20).ToInt64();
            Marshal.SetLastPInvokeError(0);
            IntPtr previous = Native.SetWindowLongPtr(startupHandle, -20, new IntPtr(style & ~0x00080000L));
            if (previous == IntPtr.Zero && Marshal.GetLastPInvokeError() != 0)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        }
        startupTransparent = false;
        Log.Information("Startup main window presentation ready InTray={InTray} Visible={Visible} Minimized={Minimized}",
            inTray, Native.IsWindowVisible(startupHandle), Native.IsIconic(startupHandle));
    }
}
