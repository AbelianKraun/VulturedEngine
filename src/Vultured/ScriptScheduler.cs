using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Vultured;

/// <summary>A call planned with <see cref="AppServices.After"/> or <see cref="AppServices.Every"/>. It goes away with the behaviour that made it.</summary>
public sealed class GameTimer
{
    internal ScriptContext Owner { get; init; } = null!;
    /// <summary>The synchronisation context <see cref="Run"/> runs in; null for a wait begun outside every script.</summary>
    internal SynchronizationContext? Context { get; init; }
    internal double Due { get; set; }
    internal double Created { get; set; }
    internal double? Interval { get; init; }
    internal bool Unscaled { get; init; }
    internal long Order { get; init; }
    internal Func<bool>? Condition { get; init; }
    internal Action Run { get; init; } = null!;
    /// <summary>What a wait does when its behaviour stops; timers just end.</summary>
    internal Action? Abandon { get; init; }
    /// <summary>It lets a method go on that awaits it.</summary>
    internal bool IsWait { get; init; }

    /// <summary>True until a one-off timer has run, the timer is cancelled or its behaviour stops.</summary>
    public bool Active { get; internal set; }

    /// <summary>Prevents the calls still to come. Harmless on a timer that already ended.</summary>
    public void Cancel() => Active = false;
}

/// <summary>
/// The synchronisation context of one behaviour. It is current while the behaviour's code runs, so whatever that code
/// awaits resumes on the game loop, and timers know who made them. Once the behaviour stops nothing more runs in it.
/// </summary>
internal sealed class ScriptContext(Node? node = null) : SynchronizationContext
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Exception, Node> s_blamed = [];

    /// <summary>The behaviour's node; null for the scene's own context.</summary>
    public Node? Node { get; } = node;

    /// <summary>
    /// Remembers the node whose script throws <paramref name="error"/>. Call it from an exception filter, which runs while
    /// the script's context is still current: <c>catch (Exception error) when (ScriptContext.Blame(error))</c>. Always true.
    /// </summary>
    public static bool Blame(Exception error)
    {
        if (Current is ScriptContext { Node: { } node }) s_blamed.TryAdd(error, node);
        return true;
    }

    /// <summary>The node <see cref="Blame"/> recorded for <paramref name="error"/> or an exception inside it.</summary>
    public static Node? Blamed(Exception? error)
    {
        for (; error is not null; error = error.InnerException)
            if (s_blamed.TryGetValue(error, out var node)) return node;
        return null;
    }

    private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _posted = new();

    /// <summary>The behaviour is stopping or has stopped: it can plan nothing more.</summary>
    public bool Ending { get; private set; }
    private volatile bool _closed;
    public bool Closed => _closed;

    public override SynchronizationContext CreateCopy() => this;

    /// <summary>Queues a continuation for the next frame. Any thread may call it.</summary>
    public override void Post(SendOrPostCallback d, object? state)
    {
        if (!_closed) _posted.Enqueue((d, state));
        else if (state is ExceptionDispatchInfo { SourceException: not OperationCanceledException } failure)
        {
            if (Node is not null) s_blamed.TryAdd(failure.SourceException, Node);
            Log.Failure(failure.SourceException);
        }
    }

    public override void Send(SendOrPostCallback d, object? state) =>
        throw new NotSupportedException("A script cannot block on the game loop. Use Post, or await.");

    public static Scope Enter(SynchronizationContext? context)
    {
        var scope = new Scope(Current);
        SetSynchronizationContext(context);
        return scope;
    }

    public readonly struct Scope(SynchronizationContext? previous) : IDisposable
    {
        public void Dispose() => SetSynchronizationContext(previous);
    }

    /// <summary>
    /// Runs what was queued before this call. An exception that escaped an async method arrives here and is thrown on,
    /// like one from Update; a cancelled one ends quietly.
    /// </summary>
    public void Drain()
    {
        if (_posted.IsEmpty) return;
        using var _ = Enter(this);
        for (var count = _posted.Count; count > 0 && _posted.TryDequeue(out var item); count--)
        {
            try { item.Callback(item.State); }
            catch (OperationCanceledException) { }
        }
    }

    /// <summary>Stops accepting timers and drops the continuations still queued.</summary>
    public void BeginEnd()
    {
        Ending = true;
        _posted.Clear();
    }

    /// <summary>Lets the methods that <see cref="BeginEnd"/>'s cancellations unwound report their errors, then closes for good.</summary>
    public void End()
    {
        while (!_posted.IsEmpty)
        {
            try { Drain(); break; }
            catch (Exception error) when (Blame(error)) { Log.Failure(error); }
        }
        _closed = true;
        _posted.Clear();
    }
}

/// <summary>The timers and waits of one scene's scripts, run on the game loop at the start of each frame.</summary>
internal sealed class ScriptScheduler
{
    // Frame times add up to a whole number of seconds only to within float rounding.
    private const double Epsilon = 1e-6;

    private readonly List<GameTimer> _timers = [];
    private readonly List<GameTimer> _due = [];
    private readonly List<ScriptContext> _contexts = [];
    private readonly ScriptContext _scene;
    private double _now;
    private double _unscaledNow;
    private long _created;
    // Timers that ended while a recorder may go back to before that, oldest first.
    private readonly List<(GameTimer Timer, double Ended)> _ended = [];
    private double _remember;

    public ScriptScheduler() => _scene = CreateContext();

    public ScriptContext CreateContext(Node? node = null)
    {
        var context = new ScriptContext(node);
        _contexts.Add(context);
        return context;
    }

    private double Now(bool unscaled) => unscaled ? _unscaledNow : _now;

    /// <summary>A timer of the running behaviour, or of the scene when no behaviour is running, such as in a GUI event.</summary>
    public GameTimer Call(double seconds, Action action, bool repeat, bool unscaled)
    {
        ArgumentNullException.ThrowIfNull(action);
        CheckSeconds(seconds);
        if (repeat) ArgumentOutOfRangeException.ThrowIfLessThan(seconds, 0.001);
        var owner = SynchronizationContext.Current as ScriptContext ?? _scene;
        return Add(new()
        {
            Owner = owner, Context = owner, Due = Now(unscaled) + seconds, Interval = repeat ? seconds : null, Unscaled = unscaled,
            Order = _created++, Run = action,
        });
    }

    /// <summary>A task that ends after <paramref name="seconds"/>, no earlier than the next frame, and once <paramref name="condition"/> holds.</summary>
    public Task Wait(double seconds, bool unscaled, Func<bool>? condition = null)
    {
        CheckSeconds(seconds);
        var context = SynchronizationContext.Current;
        var script = context as ScriptContext;
        var owner = script ?? _scene;
        // Never ends, instead of cancelling again: a loop that catches every exception would spin on it.
        if (owner.Ending) return new TaskCompletionSource().Task;
        // Continuations run inside TrySetResult when the context is the one they were awaited in.
        var completion = new TaskCompletionSource();
        Add(new()
        {
            Owner = owner, Context = context, Due = Now(unscaled) + seconds, Unscaled = unscaled, Order = _created++, Condition = condition,
            Run = () => completion.TrySetResult(), IsWait = true,
            // Outside a script nobody would catch the cancellation, so that wait never ends instead.
            Abandon = script is null ? null : () => completion.TrySetCanceled(),
        });
        return completion.Task;
    }

    private static void CheckSeconds(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
            throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "The time to wait must be zero or a positive number of seconds.");
    }

    private GameTimer Add(GameTimer timer)
    {
        if (timer.Owner.Ending) return timer;
        timer.Active = true;
        timer.Created = Now(timer.Unscaled);
        _timers.Add(timer);
        return timer;
    }

    /// <summary>Runs this frame's continuations and every timer that came due, the longest overdue first.</summary>
    public void Advance(float delta, float unscaledDelta)
    {
        _now += delta;
        _unscaledNow += unscaledDelta;
        // What a continuation plans now belongs to the next frame, like what Update plans.
        var created = _created;
        for (var index = 0; index < _contexts.Count; index++) _contexts[index].Drain();

        _timers.RemoveAll(EndsNow);
        foreach (var timer in _timers)
            if (timer.Order < created && Late(timer) >= -Epsilon) _due.Add(timer);
        if (_due.Count == 0) return;
        _due.Sort((a, b) => Late(b).CompareTo(Late(a)) is not 0 and var order ? order : a.Order.CompareTo(b.Order));
        try
        {
            foreach (var timer in _due)
                if (timer.Active) Fire(timer);
        }
        finally { _due.Clear(); }
    }

    /// <summary>Game seconds the scripts of this scene have run.</summary>
    internal double Clock => _now;

    /// <summary>Keeps the timers that end for this many game seconds, for <see cref="Rewind"/>; 0 keeps none.</summary>
    internal double Remember
    {
        set
        {
            _remember = value;
            _ended.RemoveRange(0, value <= 0 ? _ended.Count : Math.Max(0, _ended.FindIndex(entry => _now - entry.Ended <= value) is >= 0 and var first ? first : _ended.Count));
        }
    }

    private bool EndsNow(GameTimer timer)
    {
        if (timer.Active && !timer.Owner.Ending) return false;
        // A wait that is over has let its method go on, which nothing can take back.
        if (_remember > 0 && timer is { Unscaled: false, IsWait: false } && !timer.Owner.Ending) _ended.Add((timer, _now));
        return true;
    }

    /// <summary>
    /// Takes the game-time timers of some behaviours back by <paramref name="seconds"/>: those planned since are cancelled,
    /// those that ended since are due again, and all have as long to go as they had then. The clock itself goes on, so the
    /// timers of others are not touched. Waits keep the time they have left now.
    /// </summary>
    internal void Rewind(double seconds, Func<Node?, bool> covers)
    {
        _timers.RemoveAll(EndsNow);
        _timers.RemoveAll(timer =>
        {
            if (timer.Unscaled || timer.IsWait || !covers(timer.Owner.Node)) return false;
            if (_now - timer.Created < seconds - Epsilon) return !(timer.Active = false);
            Return(timer);
            return false;
        });
        for (var index = _ended.Count - 1; index >= 0; index--)
        {
            var (timer, ended) = _ended[index];
            if (timer.Owner.Ending || !covers(timer.Owner.Node)) continue;
            // What it did before the moment stays done, and what was planned after it never was.
            if (_now - ended >= seconds - Epsilon)
            {
                _ended[index] = (timer, ended + seconds);
                timer.Created += seconds;
                continue;
            }
            _ended.RemoveAt(index);
            if (_now - timer.Created < seconds - Epsilon) continue;
            Return(timer);
            timer.Active = true;
            if (!_timers.Contains(timer)) _timers.Add(timer);
        }
        _ended.Sort(static (a, b) => a.Ended.CompareTo(b.Ended));

        void Return(GameTimer timer)
        {
            (timer.Created, timer.Due) = (timer.Created + seconds, timer.Due + seconds);
            if (timer.Interval is not { } interval) return;
            // The calls it made since are to come again.
            while (timer.Due - interval > _now + Epsilon) timer.Due -= interval;
        }
    }

    private double Late(GameTimer timer) => Now(timer.Unscaled) - timer.Due;

    private void Fire(GameTimer timer)
    {
        using var _ = ScriptContext.Enter(timer.Context);
        if (timer.Condition is { } holds && !holds()) return;
        if (timer.Interval is not { } interval)
        {
            timer.Active = false;
            timer.Run();
            return;
        }
        // A frame longer than the interval makes every call it covers, so the count does not depend on the frame rate.
        do
        {
            timer.Due += interval;
            timer.Run();
        }
        while (timer.Active && Late(timer) >= -Epsilon);
    }

    /// <summary>Ends a behaviour's timers and cancels what it awaits, which runs its pending finally blocks now.</summary>
    public void Close(ScriptContext context)
    {
        if (context.Ending) return;
        context.BeginEnd();
        foreach (var timer in _timers.ToArray())
        {
            if (timer.Owner != context || !timer.Active) continue;
            timer.Active = false;
            if (timer.Abandon is not { } abandon) continue;
            using var _ = ScriptContext.Enter(context);
            abandon();
        }
        context.End();
        _contexts.Remove(context);
    }

    /// <summary>Ends what belongs to the scene rather than to one of its behaviours.</summary>
    public void Close()
    {
        Close(_scene);
        _timers.Clear();
    }
}
