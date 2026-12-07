// SPDX-License-Identifier: MIT
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Dispatching;

namespace VibeWare.Vignette;

// WinEvent hooks are delivered to the registering thread. Keep its message pump
// independent of rendering and do all overlay access on the window dispatcher.
internal sealed class PeerOrderWatcher : IDisposable
{
    private const uint WindowShown = 0x8002, WindowReordered = 0x8004;
    private const uint SkipOwnProcess = 2, Quit = 0x0012, RemoveMessage = 1;
    private const uint AllInput = 0x04FF, InputAvailable = 0x0004, Infinite = 0xFFFFFFFF, WaitFailed = 0xFFFFFFFF;
    private const int MaxPendingWindows = 256;
    private readonly DispatcherQueue dispatcher;
    private readonly Action<PeerOrderWatcher, bool, nint[]> changed;
    private readonly Action<PeerOrderWatcher, string> failed;
    private readonly WinEventCallback callback;
    private readonly object gate = new();
    private readonly object pendingGate = new();
    private readonly HashSet<nint> pendingWindows = [];
    private ManualResetEvent? shutdown = new(false);
    private int stopped;
    private bool pending, checkAll;

    internal PeerOrderWatcher(DispatcherQueue dispatcher, Action<PeerOrderWatcher, bool, nint[]> changed,
        Action<PeerOrderWatcher, string> failed)
    {
        this.dispatcher = dispatcher;
        this.changed = changed;
        this.failed = failed;
        callback = OnEvent;
    }

    internal void Start()
    {
        try { new Thread(Run) { IsBackground = true, Name = "Vignette window order" }.Start(); }
        catch (Exception error) when (error is ThreadStateException or OutOfMemoryException)
        {
            lock (gate) { shutdown?.Dispose(); shutdown = null; }
            throw new InvalidOperationException("Window order monitoring could not start.", error);
        }
    }

    private void Run()
    {
        nint hook = 0;
        try
        {
            // Create this thread's message queue before registering the hook.
            PeekMessage(out _, 0, 0, 0, 0);
            if (Volatile.Read(ref stopped) != 0) return;
            hook = SetWinEventHook(WindowShown, WindowReordered, 0, callback, 0, 0, SkipOwnProcess);
            if (hook == 0)
            {
                ReportFailure("Windows could not register the window event observer.");
                return;
            }
            // Cover peer changes that happened while the hook was starting.
            QueueChanged(0, true);
            nint[] handles = [shutdown!.SafeWaitHandle.DangerousGetHandle()];
            while (Volatile.Read(ref stopped) == 0)
            {
                uint result = MsgWaitForMultipleObjectsEx(1, handles, Infinite, AllInput, InputAvailable);
                if (result == 0) break;
                if (result == WaitFailed) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (result != 1) throw new InvalidOperationException("Unexpected window observer wait result.");
                while (Volatile.Read(ref stopped) == 0 && PeekMessage(out var message, 0, 0, 0, RemoveMessage))
                {
                    if (message.Id == Quit) throw new InvalidOperationException("The window event observer stopped unexpectedly.");
                    TranslateMessage(ref message);
                    DispatchMessage(ref message);
                }
            }
        }
        catch (Exception error)
        {
            ReportFailure(error.Message);
        }
        finally
        {
            if (hook != 0) UnhookWinEvent(hook);
            lock (gate) { shutdown?.Dispose(); shutdown = null; }
        }
    }

    private void OnEvent(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint tick)
    {
        if (window == 0 || objectId != 0 || childId != 0 || type is not (WindowShown or WindowReordered)) return;
        QueueChanged(window, type == WindowReordered && window == GetDesktopWindow());
    }

    private void QueueChanged(nint window, bool all)
    {
        if (Volatile.Read(ref stopped) != 0) return;
        lock (pendingGate)
        {
            if (all) { checkAll = true; pendingWindows.Clear(); }
            else if (!checkAll)
            {
                pendingWindows.Add(window);
                if (pendingWindows.Count > MaxPendingWindows) { checkAll = true; pendingWindows.Clear(); }
            }
            if (pending) return;
            pending = true;
        }
        try
        {
            if (!dispatcher.TryEnqueue(() =>
            {
                bool allWindows;
                nint[] windows;
                lock (pendingGate)
                {
                    allWindows = checkAll;
                    windows = new nint[pendingWindows.Count];
                    pendingWindows.CopyTo(windows);
                    pendingWindows.Clear();
                    checkAll = false;
                    pending = false;
                }
                if (Volatile.Read(ref stopped) == 0) changed(this, allWindows, windows);
            })) lock (pendingGate) pending = false;
        }
        catch (Exception)
        {
            // Never let a managed exception cross a native hook callback.
            lock (pendingGate) pending = false;
        }
    }

    private void ReportFailure(string reason)
    {
        if (Volatile.Read(ref stopped) != 0) return;
        try { dispatcher.TryEnqueue(() => { if (Volatile.Read(ref stopped) == 0) failed(this, reason); }); }
        catch (Exception) { /* The dispatcher is already shutting down. */ }
    }

    public void Dispose()
    {
        lock (gate)
        {
            Interlocked.Exchange(ref stopped, 1);
            shutdown?.Set();
        }
    }

    private delegate void WinEventCallback(nint hook, uint type, nint window, int obj, int child, uint thread, uint time);
    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        internal nint Window;
        internal uint Id;
        internal nuint WParam;
        internal nint LParam;
        internal uint Time;
        internal int X, Y;
        internal uint Private;
    }

    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint dll, WinEventCallback callback, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out Message message, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint MsgWaitForMultipleObjectsEx(uint count, nint[] handles, uint milliseconds, uint wakeMask, uint flags);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] private static extern nint DispatchMessage(ref Message message);
    [DllImport("user32.dll")] private static extern nint GetDesktopWindow();
}
