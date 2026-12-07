using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace WaterRipple;

// Simulate hook registration and hotkeys without installing global input hooks.
// The hidden, message-only window dispatches injected events on the real worker
// message loop created by ScreenEffectInput.
internal static class Native
{
    internal delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    internal delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);
    [StructLayout(LayoutKind.Sequential)] internal struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct MouseData { public NativePoint Point; public uint MouseDataValue, Flags, Time; public UIntPtr ExtraInfo; }

    private const uint InjectMessage = 0x8001;
    private const string WindowClassName = "WaterRipple.MouseHookChecks";
    private static readonly WindowProc WindowCallback = WindowProcedure;
    private static readonly object ClassLock = new();
    private static readonly ConcurrentDictionary<IntPtr, Hook> Hooks = new();
    private static readonly ConcurrentDictionary<int, Injection> Injections = new();
    private static bool classRegistered;
    private static int nextInjection, starts, stops, hotkeyStarts, hotkeyStops, chained, failNext;
    private static IntPtr latest;

    internal sealed record Hook(HookProc Callback, uint ThreadId);
    private sealed record Injection(int Code, int Message, int X, int Y, ManualResetEventSlim Done);
    internal static int Starts => Volatile.Read(ref starts);
    internal static int Stops => Volatile.Read(ref stops);
    internal static int HotkeyStarts => Volatile.Read(ref hotkeyStarts);
    internal static int HotkeyStops => Volatile.Read(ref hotkeyStops);
    internal static int Chained => Volatile.Read(ref chained);
    internal static IntPtr Latest => Interlocked.CompareExchange(ref latest, IntPtr.Zero, IntPtr.Zero);
    internal static uint ThreadId(IntPtr hook) => Hooks[hook].ThreadId;
    internal static void FailNextHook() => Interlocked.Exchange(ref failNext, 1);

    internal static bool SetWindowSubclass(IntPtr owner, SubclassProc callback, UIntPtr id, UIntPtr data) => true;
    internal static bool RemoveWindowSubclass(IntPtr owner, SubclassProc callback, UIntPtr id) => true;
    internal static IntPtr DefSubclassProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam) => IntPtr.Zero;
    internal static bool RegisterHotKey(IntPtr owner, int id, uint modifiers, uint key) { Interlocked.Increment(ref hotkeyStarts); return true; }
    internal static bool UnregisterHotKey(IntPtr owner, int id) { Interlocked.Increment(ref hotkeyStops); return true; }
    internal static IntPtr GetModuleHandle(string? name) => GetModuleHandleW(null);

    internal static IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint threadId)
    {
        if (Interlocked.Exchange(ref failNext, 0) != 0) { Marshal.SetLastPInvokeError(5); return IntPtr.Zero; }
        EnsureWindowClass();
        IntPtr window = CreateWindowExW(0, WindowClassName, "", 0, 0, 0, 0, 0, new IntPtr(-3), IntPtr.Zero, module, IntPtr.Zero);
        if (window == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        Hooks[window] = new Hook(callback, GetCurrentThreadId());
        Interlocked.Exchange(ref latest, window);
        Interlocked.Increment(ref starts);
        return window;
    }

    internal static bool UnhookWindowsHookEx(IntPtr window)
    {
        Hooks.TryRemove(window, out _);
        bool destroyed = DestroyWindow(window);
        Interlocked.Increment(ref stops);
        return destroyed;
    }

    internal static IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data)
    {
        Interlocked.Increment(ref chained);
        return IntPtr.Zero;
    }

    internal static void Inject(IntPtr window, int code, int message, int x, int y)
    {
        var done = new ManualResetEventSlim(false);
        int id = Interlocked.Increment(ref nextInjection);
        Injections[id] = new Injection(code, message, x, y, done);
        if (!PostMessageW(window, InjectMessage, new IntPtr(id), IntPtr.Zero))
        {
            Injections.TryRemove(id, out _);
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        if (!done.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Synthetic hook callback did not run.");
    }

    private static IntPtr WindowProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message != InjectMessage || !Injections.TryRemove(wParam.ToInt32(), out var injection))
            return DefWindowProcW(window, message, wParam, lParam);
        try
        {
            if (Hooks.TryGetValue(window, out var hook))
            {
                var data = new MouseData { Point = new NativePoint { X = injection.X, Y = injection.Y } };
                IntPtr pointer = Marshal.AllocHGlobal(Marshal.SizeOf<MouseData>());
                try { Marshal.StructureToPtr(data, pointer, false); hook.Callback(injection.Code, new IntPtr(injection.Message), pointer); }
                finally { Marshal.FreeHGlobal(pointer); }
            }
        }
        finally { injection.Done.Set(); }
        return IntPtr.Zero;
    }

    private static void EnsureWindowClass()
    {
        lock (ClassLock)
        {
            if (classRegistered) return;
            var definition = new WindowClass { Instance = GetModuleHandleW(null), ClassName = WindowClassName, Callback = WindowCallback };
            if (RegisterClassW(ref definition) == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            classRegistered = true;
        }
    }

    private delegate IntPtr WindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Style;
        public WindowProc Callback;
        public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassW(ref WindowClass definition);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateWindowExW(uint styleEx, string className, string title, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr DefWindowProcW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool PostThreadMessageW(uint threadId, uint message, UIntPtr wParam, IntPtr lParam);
}
