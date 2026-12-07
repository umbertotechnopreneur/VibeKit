// A controllable dispatcher for the watcher checks; it does not run a WinUI loop.
using System.Collections.Concurrent;

namespace Microsoft.UI.Dispatching;

internal sealed class DispatcherQueue
{
    private readonly ConcurrentQueue<Action> actions = new();
    internal int Count => actions.Count;
    public bool TryEnqueue(Action action) { actions.Enqueue(action); return true; }
    internal void Drain()
    {
        while (actions.TryDequeue(out var action)) action();
    }
}
