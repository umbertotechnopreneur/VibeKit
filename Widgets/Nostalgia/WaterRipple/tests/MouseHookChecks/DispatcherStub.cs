using System.Collections.Concurrent;

namespace Microsoft.UI.Dispatching;

// The test thread owns this dispatcher and chooses when callbacks can run.
internal sealed class DispatcherQueue
{
    private readonly ConcurrentQueue<Action> actions = new();
    internal bool TryEnqueue(Action action) { actions.Enqueue(action); return true; }
    internal int Pending => actions.Count;
    internal void Drain()
    {
        while (actions.TryDequeue(out var action)) action();
    }
}
