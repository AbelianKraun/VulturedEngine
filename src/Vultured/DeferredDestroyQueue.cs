namespace Vultured;

/// <summary>
/// Runs destroy actions once the GPU can no longer be using what they free. Actions are tagged with the
/// frame counter when queued and run after <c>latency</c> further frames have begun, i.e. once the fence of
/// the last frame that could have recorded a use of the resource is known to have signalled.
/// </summary>
internal sealed class DeferredDestroyQueue(int latency)
{
    private readonly Queue<(long Frame, Action Destroy)> _pending = new();
    private readonly object _lock = new();
    private long _frame;

    public long Frame { get { lock (_lock) return _frame; } }

    public int PendingCount { get { lock (_lock) return _pending.Count; } }

    public void Defer(Action destroy)
    {
        lock (_lock) _pending.Enqueue((_frame, destroy));
    }

    /// <summary>Call after the wait on a frame slot's fence. Runs what is now safe to destroy.</summary>
    public void Advance()
    {
        List<Action> ready = [];
        lock (_lock)
        {
            _frame++;
            while (_pending.TryPeek(out var item) && item.Frame + latency <= _frame)
                ready.Add(_pending.Dequeue().Destroy);
        }
        Run(ready);
    }

    /// <summary>Runs everything, including what those actions defer in turn. Only valid when the GPU is idle.</summary>
    public void Flush()
    {
        while (true)
        {
            List<Action> all;
            lock (_lock)
            {
                if (_pending.Count == 0) return;
                all = _pending.Select(item => item.Destroy).ToList();
                _pending.Clear();
            }
            Run(all);
        }
    }

    private static void Run(List<Action> actions)
    {
        foreach (var action in actions)
        {
            try { action(); }
            catch (Exception e) { Log.Error($"Deferred destroy failed: {e}"); }
        }
    }
}
