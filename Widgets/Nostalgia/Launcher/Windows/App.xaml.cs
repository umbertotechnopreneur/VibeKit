// SPDX-License-Identifier: MIT
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Tools.Widgets;

namespace VibeWare.Nostalgia;

public sealed partial class App : Application
{
    internal static readonly WindowsSignIn SignIn = new("Nostalgia", predecessorExecutableName: "NostalgiaLauncher.exe");
    private readonly EventWaitHandle activation;
    private readonly EventWaitHandle signInRequested;
    private readonly bool startedAtSignIn;
    private LauncherWindow? window;

    private App(EventWaitHandle activation, EventWaitHandle signInRequested, bool startedAtSignIn)
    {
        this.activation = activation;
        this.signInRequested = signInRequested;
        this.startedAtSignIn = startedAtSignIn;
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

        bool atSignIn = args.Contains(WindowsSignIn.StartArgument);
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\VibeWare.Nostalgia.Activate");
        using var signInSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\VibeWare.Nostalgia.SignIn");
        using var instance = new Mutex(false, @"Local\VibeWare.Nostalgia.Launcher");
        bool primary;
        try { primary = instance.WaitOne(0); }
        catch (AbandonedMutexException) { primary = true; }
        if (!primary)
        {
            (atSignIn ? signInSignal : signal).Set();
            return;
        }

        using var logger = VibeWareDiagnostics.CreateLogger("Nostalgia");
        Serilog.Log.Logger = logger;
        DispatcherQueue? dispatcher = null;
        // Preserve the combined memory budget of the two capture studios.
        using var watchdog = new VibeWare.MemoryProtection.ProcessMemoryWatchdog(
            "Nostalgia", VibeWareDiagnostics.GetLogDirectory("Nostalgia"), 2_000_000_000,
            () => Volatile.Read(ref dispatcher)?.TryEnqueue(() =>
            {
                if ((Current as App)?.window is { } launcher) _ = launcher.QuitAsync();
            }), showWindowsNotice: true);
        try
        {
            SetCurrentProcessExplicitAppUserModelID("biz.umbertogiacobbi.Nostalgia");
            WinRT.ComWrappersSupport.InitializeComWrappers();
            BetaExpiry.Run("Nostalgia", Start, _ =>
            {
                var queue = DispatcherQueue.GetForCurrentThread();
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
                new App(signal, signInSignal, atSignIn);
                Volatile.Write(ref dispatcher, queue);
            }, () => (Current as App)?.window?.StopEffects());
        }
        finally { instance.ReleaseMutex(); }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var launcher = window ??= new LauncherWindow();
        var dispatcher = launcher.DispatcherQueue;
        var listener = ThreadPool.RegisterWaitForSingleObject(activation,
            (_, _) => dispatcher.TryEnqueue(() => window?.Reveal()), null, Timeout.Infinite, false);
        var signInListener = ThreadPool.RegisterWaitForSingleObject(signInRequested,
            (_, _) => dispatcher.TryEnqueue(launcher.RestoreAtSignIn), null, Timeout.Infinite, false);
        launcher.Closed += (_, _) =>
        {
            window = null;
            listener.Unregister(null);
            signInListener.Unregister(null);
            Exit();
        };
        if (!startedAtSignIn || !launcher.HasTray) launcher.Reveal();
        if (startedAtSignIn) dispatcher.TryEnqueue(launcher.RestoreAtSignIn);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string id);
}
