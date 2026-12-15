using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Dispatching;

namespace WaterRipple;

internal sealed class ScreenEffectInput : IDisposable
{
    private const uint HotkeyMessage = 0x0312, DisplayChangeMessage = 0x007E, DeviceChangeMessage = 0x0219;
    private const int HotkeyId = 0x5752;
    private static readonly UIntPtr SubclassId = new((uint)HotkeyId);
    private readonly IntPtr owner;
    private readonly DispatcherQueue dispatcher;
    private readonly Action stopRequested, displaysChanged;
    private readonly Action<string> observerFailed;
    private readonly Action<int, int> clicked;
    private readonly Native.SubclassProc windowCallback;
    private readonly bool subclassed;
    private MouseHookWorker? mouseHook;
    private bool registered, disposed;

    internal ScreenEffectInput(IntPtr owner, DispatcherQueue dispatcher, Action stopRequested,
        Action displaysChanged, Action<int, int> clicked, Action<string> observerFailed)
    {
        this.owner = owner;
        this.dispatcher = dispatcher;
        this.stopRequested = stopRequested;
        this.displaysChanged = displaysChanged;
        this.clicked = clicked;
        this.observerFailed = observerFailed;
        windowCallback = WindowMessage;
        subclassed = Native.SetWindowSubclass(owner, windowCallback, SubclassId, UIntPtr.Zero);
    }

    internal void Start()
    {
        if (mouseHook is { IsRunning: true }) return;
        PauseMouseObservation();
        if (!subclassed) throw new Win32Exception("Stop command could not be installed.");
        if (!registered) registered = Native.RegisterHotKey(owner, HotkeyId, 0x4003, 0x1B);
        if (!registered) throw new Win32Exception("Ctrl+Alt+Esc is already in use; screen mode was not started.");
        MouseHookWorker? worker = null;
        worker = new MouseHookWorker(dispatcher, clicked, message =>
        {
            if (ReferenceEquals(mouseHook, worker)) observerFailed(message);
        });
        mouseHook = worker;
        try { worker.Start(); }
        catch { Stop(); throw; }
    }

    internal void PauseMouseObservation()
    {
        mouseHook?.Stop();
        mouseHook = null;
    }

    internal void Stop()
    {
        PauseMouseObservation();
        if (registered) { Native.UnregisterHotKey(owner, HotkeyId); registered = false; }
    }

    // The low-level hook must not share the graphics/UI message loop. A slow UI
    // operation can otherwise prevent mouse input from being observed in time.
    private sealed class MouseHookWorker
    {
        private const uint QuitMessage = 0x0012, RemoveMessage = 1;
        private const uint AllInput = 0x04FF, InputAvailable = 0x0004, Infinite = 0xFFFFFFFF, WaitFailed = 0xFFFFFFFF;
        private readonly DispatcherQueue dispatcher;
        private readonly Action<int, int> clicked;
        private readonly Action<string> failed;
        private readonly ManualResetEventSlim ready = new(false);
        private readonly Native.HookProc callback;
        private readonly Thread thread;
        private readonly object lifecycle = new();
        private ManualResetEvent? shutdown = new(false);
        private int active = 1;
        private int pendingClicks;
        private Exception? startupError;

        internal MouseHookWorker(DispatcherQueue dispatcher, Action<int, int> clicked, Action<string> failed)
        {
            this.dispatcher = dispatcher;
            this.clicked = clicked;
            this.failed = failed;
            callback = MouseEvent;
            thread = new Thread(Run) { IsBackground = true, Name = "Water Ripple mouse observer" };
        }

        internal bool IsRunning => Volatile.Read(ref active) != 0 && thread.IsAlive;

        internal void Start()
        {
            try { thread.Start(); }
            catch
            {
                lock (lifecycle) { shutdown?.Dispose(); shutdown = null; }
                throw;
            }
            if (!ready.Wait(TimeSpan.FromSeconds(2)))
                throw new TimeoutException("Mouse observer did not start in time.");
            if (startupError is not null) throw new InvalidOperationException("Mouse observer could not start.", startupError);
            if (!IsRunning) throw new InvalidOperationException("Mouse observer stopped during startup.");
        }

        internal void Stop()
        {
            lock (lifecycle)
            {
                Interlocked.Exchange(ref active, 0);
                shutdown?.Set();
            }
        }

        private void Run()
        {
            IntPtr hook = IntPtr.Zero;
            bool started = false;
            string failure = "Mouse observer stopped unexpectedly. The screen effect was stopped.";
            try
            {
                // Create the queue before installing the hook. The shutdown event
                // wakes the worker even when its message queue cannot accept posts.
                PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
                if (Volatile.Read(ref active) == 0) return;
                hook = Native.SetWindowsHookEx(14, callback, Native.GetModuleHandle(null), 0);
                if (hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
                started = true;
                ready.Set();
                IntPtr[] handles = [shutdown!.SafeWaitHandle.DangerousGetHandle()];
                while (Volatile.Read(ref active) != 0)
                {
                    uint result = MsgWaitForMultipleObjectsEx(1, handles, Infinite, AllInput, InputAvailable);
                    if (result == 0) break;
                    if (result == WaitFailed) throw new Win32Exception(Marshal.GetLastWin32Error());
                    if (result != 1) throw new InvalidOperationException("Unexpected mouse observer wait result.");
                    while (Volatile.Read(ref active) != 0 && PeekMessage(out var message, IntPtr.Zero, 0, 0, RemoveMessage))
                    {
                        if (message.Id == QuitMessage) throw new InvalidOperationException("Mouse observer stopped unexpectedly.");
                        TranslateMessage(ref message);
                        DispatchMessage(ref message);
                    }
                }
            }
            catch (Exception error)
            {
                startupError = error;
                failure = "Mouse observer stopped: " + error.Message;
            }
            finally
            {
                bool unexpected;
                lock (lifecycle)
                {
                    unexpected = Interlocked.Exchange(ref active, 0) != 0 && started;
                }
                if (hook != IntPtr.Zero) Native.UnhookWindowsHookEx(hook);
                lock (lifecycle) { shutdown?.Dispose(); shutdown = null; }
                ready.Set();
                if (unexpected)
                {
                    try { dispatcher.TryEnqueue(() => failed(failure)); }
                    catch (Exception) { }
                }
            }
        }

        private IntPtr MouseEvent(int code, IntPtr message, IntPtr data)
        {
            try
            {
                if (Volatile.Read(ref active) != 0 && code >= 0 && message.ToInt32() is 0x201 or 0x204 or 0x207 or 0x20B)
                {
                    var point = Marshal.PtrToStructure<Native.MouseData>(data).Point;
                    if (Interlocked.Increment(ref pendingClicks) > 64)
                    {
                        Interlocked.Decrement(ref pendingClicks);
                    }
                    else
                    {
                        bool queued = false;
                        try
                        {
                            queued = dispatcher.TryEnqueue(() =>
                            {
                                try { if (Volatile.Read(ref active) != 0) clicked(point.X, point.Y); }
                                catch (Exception) { }
                                finally { Interlocked.Decrement(ref pendingClicks); }
                            });
                        }
                        finally { if (!queued) Interlocked.Decrement(ref pendingClicks); }
                    }
                }
            }
            catch (Exception) { }
            return Native.CallNextHookEx(IntPtr.Zero, code, message, data);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Message
        {
            internal IntPtr Window;
            internal uint Id;
            internal UIntPtr WParam;
            internal IntPtr LParam;
            internal uint Time;
            internal int X, Y;
            internal uint Private;
        }

        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PeekMessage(out Message message, IntPtr window, uint minimum, uint maximum, uint remove);
        [DllImport("user32.dll", SetLastError = true)] private static extern uint MsgWaitForMultipleObjectsEx(uint count, IntPtr[] handles, uint milliseconds, uint wakeMask, uint flags);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TranslateMessage(ref Message message);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref Message message);
    }

    private IntPtr WindowMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
    {
        if (message == HotkeyMessage && wParam.ToInt32() == HotkeyId && registered)
        {
            dispatcher.TryEnqueue(() => { if (registered) stopRequested(); });
            return IntPtr.Zero;
        }
        if (message == DisplayChangeMessage || (message == DeviceChangeMessage && wParam.ToInt32() == 7))
            dispatcher.TryEnqueue(() => { if (!disposed) displaysChanged(); });
        return Native.DefSubclassProc(window, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Stop();
        if (subclassed) Native.RemoveWindowSubclass(owner, windowCallback, SubclassId);
    }
}
