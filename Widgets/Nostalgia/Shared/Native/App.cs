// SPDX-License-Identifier: MIT
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;
using Serilog;
using Tools.Widgets;

namespace VibeWare.EffectsStudio;

public sealed partial class App : Application
{
    private Studio? window;
    private RegisteredWaitHandle? listener;
    private readonly EventWaitHandle activation;
    private readonly bool startup, background, panelOnly;
    private const string BackgroundArgument = "--nostalgia-background";
    private static string StartupArgument => Studio.Identifier == "RetroSound" ? "--autostart" : WindowsSignIn.StartArgument;
    internal static readonly WindowsSignIn SignIn = new(
        Studio.Identifier == "RetroSound" ? "VibeWareHardDriveSound" : Studio.Product,
        startArgument: StartupArgument);

    private App(EventWaitHandle activation, bool startup, bool background, bool panelOnly)
    {
        this.activation = activation;
        this.startup = startup;
        this.background = background;
        this.panelOnly = panelOnly;
        InitializeComponent();
    }

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Contains(WindowsSignIn.RemoveArgument))
        {
            SignIn.Remove();
            return;
        }
        bool startup = args.Contains(StartupArgument) || args.Contains("--autostart");
        if (startup && LauncherEffectPreferences.LauncherManagesSignIn(Studio.Identifier, Studio.Product)) return;
        bool background = startup || args.Contains(BackgroundArgument);
        bool panelOnly = !startup && (background || args.Contains("--nostalgia-panel"));
        using var activation = new EventWaitHandle(false, EventResetMode.AutoReset, Studio.InstanceName + ".Activate");
        using var singleton = new Mutex(true, Studio.InstanceName, out bool first);
        if (!first)
        {
            if (!background) activation.Set();
            return;
        }
        using var logger = VibeWareDiagnostics.CreateLogger(Studio.Identifier);
        Log.Logger = logger;
        Log.Information("{Product} starting Version={Version}", Studio.Product, typeof(App).Assembly.GetName().Version);
        try
        {
            SetCurrentProcessExplicitAppUserModelID("biz.umbertogiacobbi." + Studio.Identifier);
            WinRT.ComWrappersSupport.InitializeComWrappers();
            BetaExpiry.Run(Studio.Product, Start, _ =>
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                new App(activation, startup, background, panelOnly);
            }, () => { if ((Current as App)?.window is not null) Native.WidgetStop(); });
        }
        finally { singleton.ReleaseMutex(); }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var studio = new Studio(startup, panelOnly);
            window = studio;
            var dispatcher = studio.DispatcherQueue;
            listener = ThreadPool.RegisterWaitForSingleObject(activation,
                (_, _) => dispatcher.TryEnqueue(studio.Reveal), null, Timeout.Infinite, false);
            studio.Closed += (_, _) =>
            {
                listener?.Unregister(null);
                window = null;
                Exit();
            };
            if (startup && !string.Equals(Studio.Identifier, "RetroSound", StringComparison.Ordinal)) studio.SetEffectFromLauncher(true);
            if (!background || !studio.HasTray) studio.Reveal(showSplash: !background);
        }
        catch (Exception error)
        {
            Log.Error("Studio initialization failed Type={Type} HResult={HResult}", error.GetType().Name, error.HResult);
            try { Native.WidgetStop(); }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) {}
            ShowError(error.Message);
            Exit();
        }
    }

    internal static void ShowError(string message) => MessageBoxW(0, message, Studio.Product, 0x10);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint flags);
}
