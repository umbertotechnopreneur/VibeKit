using System.Reflection;
using Microsoft.UI.Dispatching;
using VibeWare.Vignette;

if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("These checks require Windows.");

var onEvent = typeof(PeerOrderWatcher).GetMethod("OnEvent", BindingFlags.Instance | BindingFlags.NonPublic)
    ?? throw new InvalidOperationException("Cannot find the watcher callback.");
var gateField = typeof(PeerOrderWatcher).GetField("gate", BindingFlags.Instance | BindingFlags.NonPublic)!;
var shutdownField = typeof(PeerOrderWatcher).GetField("shutdown", BindingFlags.Instance | BindingFlags.NonPublic)!;

void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

void WaitUntil(Func<bool> condition, string message) =>
    Require(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(5)), message);

void WaitForRelease(PeerOrderWatcher watcher)
{
    var gate = gateField.GetValue(watcher)!;
    WaitUntil(() => { lock (gate) return shutdownField.GetValue(watcher) is null; },
        "The observer did not release its shutdown handle.");
}

void Event(PeerOrderWatcher watcher, uint type, nint window, int obj = 0, int child = 0) =>
    onEvent.Invoke(watcher, [nint.Zero, type, window, obj, child, 0u, 0u]);

// A real out-of-context WinEvent hook is installed on the dedicated worker.
// The startup notification is posted only after registration succeeds.
for (int attempt = 0; attempt < 2; attempt++)
{
    var queue = new DispatcherQueue();
    var batches = new List<(bool All, nint[] Windows)>();
    string? failure = null;
    var watcher = new PeerOrderWatcher(queue, (_, all, windows) => batches.Add((all, windows)),
        (_, reason) => failure = reason);
    try
    {
        watcher.Start();
        WaitUntil(() => queue.Count > 0, "The observer did not report startup or failure.");
        queue.Drain();
        Require(failure is null, "Hook registration failed: " + failure);
        Require(batches.Any(batch => batch.All), "The initial full-order check was not dispatched.");
    }
    finally { watcher.Dispose(); }
    WaitForRelease(watcher);
    queue.Drain();
    Require(failure is null, "The observer failed during shutdown: " + failure);
}

// Synthetic callbacks run against the actual callback and batching code without
// generating desktop input or relying on windows from other applications.
{
    var queue = new DispatcherQueue();
    var batches = new List<(bool All, nint[] Windows)>();
    var watcher = new PeerOrderWatcher(queue, (_, all, windows) => batches.Add((all, windows)),
        (_, reason) => throw new InvalidOperationException(reason));
    try
    {
        Event(watcher, 0x8002, 0);          // No window.
        Event(watcher, 0x8002, 1, obj: 1); // Non-window object.
        Event(watcher, 0x8002, 1, child: 1);
        Event(watcher, 0x8003, 1);         // Unsupported event.
        Require(queue.Count == 0, "The callback accepted a filtered event.");

        Event(watcher, 0x8002, 42);
        Event(watcher, 0x8002, 42);
        Event(watcher, 0x8004, 43);
        Require(queue.Count == 1, "Events were not coalesced into one dispatch.");
        queue.Drain();
        Require(batches.Count == 1 && !batches[0].All && batches[0].Windows.Length == 2 &&
            batches[0].Windows.Contains((nint)42) && batches[0].Windows.Contains((nint)43),
            "The coalesced window set was incorrect.");

        batches.Clear();
        for (int i = 1; i <= 257; i++) Event(watcher, 0x8002, (nint)i);
        Require(queue.Count == 1, "Overflow scheduled multiple dispatches.");
        queue.Drain();
        Require(batches.Count == 1 && batches[0].All && batches[0].Windows.Length == 0,
            "Overflow did not request a full-order check.");

        batches.Clear();
        Event(watcher, 0x8002, 44);
        Require(queue.Count == 1, "The pending callback was not scheduled.");
        watcher.Dispose();
        queue.Drain();
        Require(batches.Count == 0, "A callback ran after disposal.");
    }
    finally
    {
        watcher.Dispose();
        // Start after disposal solely to let the worker close its pre-created
        // event; the stopped check prevents installing a hook.
        watcher.Start();
        WaitForRelease(watcher);
    }
}

Console.WriteLine("Peer order checks passed.");
