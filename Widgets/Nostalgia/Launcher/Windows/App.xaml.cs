// SPDX-License-Identifier: MIT
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Tools.Widgets;

namespace VibeWare.Nostalgia;

public sealed partial class App : Application
{
    internal static readonly WindowsSignIn SignIn = new("Nostalgia");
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

        try
        {
            SetCurrentProcessExplicitAppUserModelID("biz.umbertogiacobbi.Nostalgia");
            WinRT.ComWrappersSupport.InitializeComWrappers();
            BetaExpiry.Run("Nostalgia", Start, _ =>
            {
                var dispatcher = DispatcherQueue.GetForCurrentThread();
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(dispatcher));
                new App(signal, signInSignal, atSignIn);
            });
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
            (_, _) => dispatcher.TryEnqueue(() => { _ = launcher.RestoreAtSignInAsync(); }), null, Timeout.Infinite, false);
        launcher.Closed += (_, _) =>
        {
            window = null;
            listener.Unregister(null);
            signInListener.Unregister(null);
            Exit();
        };
        launcher.Reveal();
        if (startedAtSignIn) _ = launcher.RestoreAtSignInAsync();
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string id);
}
