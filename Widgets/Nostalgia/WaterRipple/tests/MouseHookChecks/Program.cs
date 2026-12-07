using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using WaterRipple;

if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("These checks require a Windows message loop.");

var dispatcher = new DispatcherQueue();
uint uiThread = Native.GetCurrentThreadId();
var received = new List<(int X, int Y, uint Thread)>();
var failures = new List<string>();
using var input = new ScreenEffectInput(IntPtr.Zero, dispatcher, () => { }, () => { },
    (x, y) => received.Add((x, y, Native.GetCurrentThreadId())), failures.Add);

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void Await(Func<bool> condition, string message)
{
    if (!SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(5))) throw new TimeoutException(message);
}

Native.FailNextHook();
try { input.Start(); throw new InvalidOperationException("Expected hook registration failure."); }
catch (InvalidOperationException error) when (error.InnerException is not null) { }
Check(Native.HotkeyStarts == 1 && Native.HotkeyStops == 1, "Failed start must unregister its hotkey.");

input.Start();
IntPtr first = Native.Latest;
Check(Native.ThreadId(first) != uiThread, "Hook registration should run on a separate thread.");
int starts = Native.Starts;
input.Start();
Check(Native.Starts == starts && Native.HotkeyStarts == 2, "Repeated Start must reuse the existing worker and hotkey.");

int chains = Native.Chained;
Native.Inject(first, 0, 0x201, 123, -45);
Native.Inject(first, -1, 0x201, 777, 888);
Native.Inject(first, 0, 0x200, 777, 888);
Check(Native.Chained == chains + 3, "Every synthetic hook callback must forward to the next hook.");
Check(dispatcher.Pending == 1 && received.Count == 0, "Only a mouse-down should be queued; delivery must not run on the hook thread.");
dispatcher.Drain();
Check(received.Count == 1 && received[0] == (123, -45, uiThread), "The dispatcher must deliver the original coordinates on the UI thread.");

Native.Inject(first, 0, 0x204, 7, 8);
Check(dispatcher.Pending == 1, "Expected a click queued before stopping.");
input.Stop();
dispatcher.Drain();
Check(received.Count == 1, "A click queued before Stop must not be delivered after Stop.");
Await(() => Native.Stops >= 1, "The first worker did not release its message window.");
input.Stop();
Check(Native.HotkeyStops == 2, "Repeated Stop must not unregister twice.");

input.Start();
IntPtr second = Native.Latest;
Check(Native.Starts == starts + 1 && Native.ThreadId(second) != uiThread, "Restart must create a new worker off the UI thread.");
for (int i = 0; i < 70; i++) Native.Inject(second, 0, 0x201, i, i);
Check(dispatcher.Pending == 64, "The callback backlog must remain bounded at 64 clicks.");
dispatcher.Drain();
Check(received.Count == 65 && received[^1] == (63, 63, uiThread), "Only the first 64 queued clicks should be delivered.");

// A queued failure from an old worker must not stop its replacement.
Check(Native.PostThreadMessageW(Native.ThreadId(second), 0x0012, UIntPtr.Zero, IntPtr.Zero), "Could not stop the simulated worker.");
Await(() => Native.Stops >= 2 && dispatcher.Pending > 0, "Unexpected worker stop was not reported.");
input.Start();
IntPtr third = Native.Latest;
dispatcher.Drain();
Check(failures.Count == 0, "An obsolete worker failure must not affect a replacement.");
Native.Inject(third, 0, 0x207, 9, 10);
dispatcher.Drain();
Check(received[^1] == (9, 10, uiThread), "The replacement worker must deliver clicks.");

Check(Native.PostThreadMessageW(Native.ThreadId(third), 0x0012, UIntPtr.Zero, IntPtr.Zero), "Could not stop the replacement worker.");
Await(() => Native.Stops >= 3 && dispatcher.Pending > 0, "Unexpected replacement stop was not reported.");
dispatcher.Drain();
Check(failures.Count == 1, "The active worker's unexpected exit must be reported once.");
input.Stop();
Check(Native.HotkeyStarts == Native.HotkeyStops, "Every registered hotkey must be unregistered.");
Console.WriteLine("PASS: mouse observer lifecycle, callback isolation, bounded queue and restart");
