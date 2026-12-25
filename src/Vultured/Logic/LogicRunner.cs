using System.Text.Json.Nodes;

namespace Vultured.Logic;

/// <summary>What a node of a running graph did last, for the live view of the editor.</summary>
public enum LogicNodeState
{
    /// <summary>Not run in this pass.</summary>
    Idle,
    Running,
    Succeeded,
    Failed,
    /// <summary>Broken off by something more urgent, by a time limit or by <see cref="LogicRunner.Stop"/>.</summary>
    Aborted,
}

/// <summary>
/// Something a graph did: a state machine went <paramref name="From"/> one state <paramref name="To"/> another, or a task of a
/// behaviour tree that takes time began (only To) or ended (only From).
/// </summary>
/// <param name="Time">Seconds since the graph started.</param>
public readonly record struct LogicChange(double Time, string? From, string? To, string Reason);

/// <summary>
/// A state machine or a behaviour tree at work on a node. Scripts get it with <c>App.GetStateMachine(node)</c> or
/// <c>App.GetBehaviourTree(node)</c>. It moves in the fixed step, after the scripts' FixedUpdate.
/// </summary>
public sealed class LogicRunner
{
    /// <summary>How many changes <see cref="History"/> keeps.</summary>
    public const int HistoryLength = 32;
    /// <summary>How deep a graph may run others with <see cref="RunGraph"/>.</summary>
    internal const int DepthLimit = 8;

    private enum Request { None, Start, Stop }

    private readonly SceneLogic _logic;
    private readonly LogicChange[] _history = new LogicChange[HistoryLength];
    private long _changes;
    private List<string> _events = [], _pending = [];
    private readonly Time _time;
    private LogicExecutor? _root;
    private Request _request;
    private bool _stepping;
    private bool _again;
    private bool _released;
    // A start from the beginning keeps the blackboard until the first one.
    private bool _begun;
    private readonly List<LogicPart> _made = [];

    internal LogicRunner(SceneLogic logic, Node node, bool isTree)
    {
        (_logic, Node, IsTree) = (logic, node, isTree);
        _time = new(logic.App.Time);
        Blackboard = new(node);
    }

    public Node Node { get; }
    public AppServices App => _logic.App;
    public Scene Scene => _logic.Scene;
    /// <summary>Whether this runs a behaviour tree rather than a state machine.</summary>
    public bool IsTree { get; }
    /// <summary>The file or the registered name of the graph.</summary>
    public string? Graph { get; private set; }
    /// <summary>The values the graph and the scripts share. They stay when the graph stops.</summary>
    public Blackboard Blackboard { get; private set; }
    public bool IsRunning { get; private set; }
    /// <summary>Holds the graph where it is. The tasks do nothing meanwhile.</summary>
    public bool IsPaused { get; set; }
    /// <summary>How the graph ended last; Running while it has not, and Failed for one that was stopped.</summary>
    public LogicStatus Status { get; private set; }
    /// <summary>Seconds of game time since the graph started.</summary>
    public double Seconds { get; private set; }
    /// <summary>It began, or its component does not want it to.</summary>
    internal bool Settled { get; set; }
    private bool Waits => !Settled && _root is not null && Component is { AutoStart: true };
    private LogicSettings? Component => IsTree ? Node.Components?.BehaviourTree : Node.Components?.StateMachine;
    /// <summary>Grows with every <see cref="Start"/>, which takes cooldowns back.</summary>
    internal int Runs { get; private set; }

    /// <summary>Runs on each entry of <see cref="History"/>.</summary>
    public event Action<LogicChange>? Changed;

    /// <summary>The last changes, oldest first.</summary>
    public IReadOnlyList<LogicChange> History
    {
        get
        {
            var count = (int)Math.Min(_changes, HistoryLength);
            var list = new LogicChange[count];
            for (var index = 0; index < count; index++) list[index] = _history[(_changes - count + index) % HistoryLength];
            return list;
        }
    }

    /// <summary>The path of the innermost active state of a state machine, such as <c>Fight/Reload</c>; null for a tree or one that stopped.</summary>
    public string? ActiveState => (_root as StateMachineExecutor)?.ActiveState;

    /// <summary>Seconds the innermost active state of a state machine has been active.</summary>
    public double StateSeconds => (_root as StateMachineExecutor)?.StateSeconds ?? 0;

    /// <summary>The labels of the behaviour tree's nodes that are running, from the root down; empty for a state machine.</summary>
    public IReadOnlyList<string> RunningNodes => (_root as BehaviourTreeExecutor)?.Running ?? [];

    /// <summary>
    /// Whether the state at this path is active, itself or through a state inside it, or whether a node of the tree with this name
    /// is running. A task without a name goes by its class, such as <c>MoveTo</c>.
    /// </summary>
    public bool IsIn(string name) => _root?.IsIn(name) == true;

    internal LogicExecutor? Root => _root;

    /// <summary>
    /// Begins from the start. A running graph is stopped first, and from the second time on the blackboard goes back to what the graph
    /// and the component give it; what a script sets before the first start stays.
    /// </summary>
    public void Start()
    {
        if (_stepping)
        {
            _request = Request.Start;
            return;
        }
        End();
        if (_root is null) return;
        if (_begun)
        {
            Blackboard.Reset();
            ApplyValues();
        }
        // What was sent while the graph waited to begin stays for its first step.
        _events.Clear();
        (_begun, Settled) = (true, true);
        (IsRunning, Status, Seconds, _again) = (true, LogicStatus.Running, 0, false);
        Runs++;
        Guarded(static runner => runner._root!.Start());
    }

    /// <summary>Breaks off what runs. Called by a task, it takes effect at the end of the step.</summary>
    public void Stop()
    {
        if (_stepping) _request = Request.Stop;
        else End();
    }

    /// <summary>
    /// Tells the graph that something happened. Transitions and conditions see the event in the next step, once. A graph that
    /// starts by itself hears in its first step what was sent before; one that is stopped hears nothing.
    /// </summary>
    public void Send(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (IsRunning || _stepping || Waits) _pending.Add(name);
    }

    /// <summary>Whether <paramref name="name"/> was sent since the last step, for conditions of one's own.</summary>
    public bool Heard(string name) => _events.Contains(name);

    internal IReadOnlyList<string> Events => _events;

    /// <summary>Every graph at work: the one of the component, then those its tasks run.</summary>
    internal IEnumerable<LogicExecutor> Executors => _root?.WithInner() ?? [];

    /// <summary>Starts the graph if its component wants that, the first time the scene steps it.</summary>
    internal void Begin()
    {
        if (Settled) return;
        var start = Waits && !IsRunning;
        Settled = true;
        if (start) Start();
    }

    // ---- What the scene does with it -----------------------------------------------------------------------------

    /// <summary>Reads the graph and makes its parts. A graph that cannot be read is reported, and the runner stays idle.</summary>
    internal void Use(string? graph)
    {
        End();
        _root?.Release();
        (_root, Graph) = (null, graph);
        Blackboard = new(Node);
        if (graph is not { Length: > 0 }) return;
        try { _root = Make(graph, 0); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Tasks of the project run code of their own in Created, so anything can come out of it.
            if (error is not (IOException or InvalidDataException or ArgumentException or KeyNotFoundException or UnauthorizedAccessException)) Log.Failure(error);
            App.Problems.Report($"The graph '{graph}' cannot run. {error.Message}", Node, LogLevel.Error);
            // The parts of an inner graph are in the list themselves.
            foreach (var part in _made) if (part is not RunGraph) LogicExecutor.Release(part);
            return;
        }
        finally { _made.Clear(); }
        ApplyValues();
    }

    /// <exception cref="IOException">There is no such file.</exception>
    /// <exception cref="InvalidDataException">It is not a graph, or not of the kind asked for.</exception>
    internal LogicExecutor Make(string key, int depth)
    {
        if (depth > DepthLimit) throw new InvalidDataException($"Graphs run each other more than {DepthLimit} deep; one of them probably runs itself.");
        var graph = _logic.Load(key);
        if (depth == 0 && graph is BehaviourTreeGraph != IsTree)
            throw new InvalidDataException(IsTree ? "It is a state machine, which needs the State machine component." : "It is a behaviour tree, which needs the Behaviour tree component.");
        foreach (var entry in graph.Blackboard) Blackboard.Declare(entry);
        return graph is BehaviourTreeGraph tree ? new BehaviourTreeExecutor(this, key, depth, tree)
            : new StateMachineExecutor(this, key, depth, (StateMachineGraph)graph);
    }

    /// <summary>A task or a condition of the graph, with its fields set. One whose class is gone is reported, and replaced by one that does nothing.</summary>
    internal T Part<T>(GraphPart settings, int depth, string graph) where T : LogicPart
    {
        LogicPart? part = null;
        try { part = _logic.Create(settings.Type); }
        catch (Exception error) when (error.GetBaseException() is not OutOfMemoryException)
        {
            App.Problems.Report($"{graph}: {settings.Type} cannot be made. {error.GetBaseException().Message}", Node, LogLevel.Error);
        }
        if (part is not T)
        {
            if (part is not null || !_logic.Knows(settings.Type))
                App.Problems.Report($"{graph}: the project has no {(typeof(T) == typeof(LogicTask) ? "task" : "condition")} class '{settings.Type}' with [LogicNode].", Node, LogLevel.Error);
            part = typeof(T) == typeof(LogicTask) ? new MissingTask() : new MissingCondition();
        }
        else if (settings.Fields is { } fields) SetFields(part, fields);
        part.Runner = this;
        if (part is RunGraph inner) inner.Depth = depth;
        _made.Add(part);
        part.Created();
        return (T)part;
    }

    private void SetFields(LogicPart part, JsonObject fields) => BehaviourFields.Write(part, part.GetType(), Node, fields, clear: false);

    private void ApplyValues()
    {
        if (Component?.Values is not { } values) return;
        foreach (var (name, value) in values)
        {
            try { Blackboard.Write(name, value); }
            catch (ArgumentException error) { App.Problems.Report($"The start value '{name}' of the graph '{Graph}' is ignored. {error.Message}", Node); }
        }
    }

    /// <summary>One fixed step. No closures here: it runs all the time.</summary>
    internal void Step(float seconds)
    {
        if (!IsRunning || IsPaused) return;
        _time.Step(seconds);
        Seconds += seconds;
        (_events, _pending) = (_pending, _events);
        _pending.Clear();
        Guarded(static runner =>
        {
            if (runner._again)
            {
                runner._again = false;
                runner._root!.Start();
            }
            var status = runner._root!.Step(runner._time);
            if (status == LogicStatus.Running) return;
            if (runner.IsTree && runner.Node.Components?.BehaviourTree is { Loop: true })
            {
                runner._again = true;
                return;
            }
            (runner.IsRunning, runner.Status) = (false, status);
            runner._pending.Clear();
        });
        _events.Clear();
    }

    private void Guarded(Action<LogicRunner> action)
    {
        _stepping = true;
        try { action(this); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // One broken task must not stop the game, and must not be tried again in every step either.
            Log.Write(LogLevel.Error, $"Node '{Node.Name}': the graph '{Graph}' stops. {error}", new(LogTopic.Game, Node, Exception: error));
            App.Problems.Report($"The graph '{Graph}' stopped: {error.Message}", Node, LogLevel.Error);
            _request = Request.Stop;
        }
        finally { _stepping = false; }
        var request = _request;
        _request = Request.None;
        if (_released) Release();
        else if (request == Request.Stop) End();
        else if (request == Request.Start) Start();
    }

    private void End()
    {
        if (!IsRunning) return;
        (IsRunning, Status) = (false, LogicStatus.Failed);
        _stepping = true;
        try { _root?.Abort("stopped"); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Write(LogLevel.Error, $"Node '{Node.Name}': a task of the graph '{Graph}' did not end. {error}", new(LogTopic.Game, Node, Exception: error));
        }
        finally { _stepping = false; }
        _request = Request.None;
        _pending.Clear();
        _events.Clear();
    }

    /// <summary>The node or the scene is gone.</summary>
    internal void Release()
    {
        _released = true;
        // A task that takes its own node out of the scene is let finish.
        if (_stepping)
        {
            _request = Request.Stop;
            return;
        }
        End();
        _root?.Release();
        _root = null;
    }

    internal void Record(string? from, string? to, string reason)
    {
        var change = new LogicChange(Seconds, from, to, reason);
        _history[_changes++ % HistoryLength] = change;
        Changed?.Invoke(change);
    }

    /// <summary>Where the graph is and what its blackboard holds, for a session that looks for a difference.</summary>
    internal void AddTo(SessionSum sum)
    {
        sum.Add((IsRunning ? 1ul : 0) | (ulong)Status << 1);
        sum.Add((ulong)_changes);
        sum.Add(ActiveState);
        Blackboard.AddTo(sum);
    }

    // ---- Save games ----------------------------------------------------------------------------------------------

    internal JsonObject WriteState()
    {
        var values = new JsonObject();
        foreach (var name in Blackboard.Names) values[name] = Blackboard.Read(name);
        var state = new JsonObject { ["graph"] = Graph, ["running"] = IsRunning, ["paused"] = IsPaused, ["status"] = Status.ToString(), ["seconds"] = Seconds, ["values"] = values };
        if (_again) state["again"] = true;
        if (Waits) state["waiting"] = true;
        if (_pending.Count > 0) state["events"] = new JsonArray([.. _pending.Select(name => (JsonNode)name)]);
        if (IsRunning && !_again && _root is { } root) state["at"] = root.Write();
        return state;
    }

    /// <summary>Goes on where <see cref="WriteState"/> was. One that no longer fits the graph begins from the start with the saved values.</summary>
    internal void ReadState(JsonObject state)
    {
        if (_root is null) return;
        if ((string?)state["graph"] != Graph)
        {
            Log.Warning($"Node '{Node.Name}': the saved state of the graph '{state["graph"]}' is ignored because the node runs '{Graph}'.");
            return;
        }
        End();
        // It was saved before its first step, so it still begins by itself, with the values it had.
        Settled = (bool?)state["waiting"] != true;
        _begun = Settled;
        Blackboard.Reset();
        if (state["values"] is JsonObject values)
            foreach (var (name, value) in values)
            {
                try { if (Blackboard.Has(name)) Blackboard.Write(name, value); }
                catch (ArgumentException error) { Log.Warning($"Node '{Node.Name}': the saved blackboard value '{name}' is ignored, {error.Message}."); }
            }
        _pending.Clear();
        if (state["events"] is JsonArray events) _pending.AddRange(events.Select(name => (string)name!));
        IsPaused = (bool?)state["paused"] ?? false;
        Seconds = (double?)state["seconds"] ?? 0;
        Status = Enum.TryParse<LogicStatus>((string?)state["status"], out var status) ? status : LogicStatus.Running;
        if ((bool?)state["running"] != true) return;
        IsRunning = true;
        Runs++;
        Status = LogicStatus.Running;
        _again = (bool?)state["again"] ?? false;
        if (_again) return;
        var at = state["at"] as JsonObject;
        Guarded(runner =>
        {
            if (at is not null && runner._root!.Read(at)) return;
            Log.Warning($"Node '{runner.Node.Name}': the graph '{runner.Graph}' has changed since the save, so it begins from the start.");
            runner._root!.Abort("changed");
            runner._root.Start();
        });
    }
}

/// <summary>One graph at work for a <see cref="LogicRunner"/>: the one of the component, or one that a <see cref="RunGraph"/> task runs.</summary>
internal abstract class LogicExecutor(LogicRunner runner, string key, int depth, LogicGraph graph)
{
    public LogicRunner Runner { get; } = runner;
    public string Key { get; } = key;
    public LogicGraph Graph { get; } = graph;
    protected int Depth { get; } = depth;
    protected List<LogicPart> Parts { get; } = [];

    protected LogicTask[] Tasks(GraphPart[] parts) => [.. parts.Select(Task)];

    protected LogicTask Task(GraphPart part)
    {
        var task = Runner.Part<LogicTask>(part, Depth, Key);
        Parts.Add(task);
        return task;
    }

    protected Check[] Checks(GraphPart[] parts) => [.. parts.Select(part =>
    {
        var condition = Runner.Part<LogicCondition>(part, Depth, Key);
        Parts.Add(condition);
        return new Check(condition, part.Not);
    })];

    protected static bool Hold(Check[] checks)
    {
        foreach (var check in checks)
            if (check.Condition is MissingCondition || check.Condition.Check() == check.Not) return false;
        return true;
    }

    /// <summary>A task of one step. Whatever takes longer is broken off.</summary>
    protected static void RunOnce(LogicTask task, Time time)
    {
        task.Enter();
        try { task.Update(time); }
        finally { task.Exit(); }
    }

    public abstract void Start();
    public abstract LogicStatus Step(Time time);
    public abstract void Abort(string reason);
    public abstract bool IsIn(string name);
    public abstract JsonObject Write();
    /// <summary>False when the graph has no place for what was saved.</summary>
    public abstract bool Read(JsonObject state);

    public void Release()
    {
        foreach (var part in Parts) Release(part);
    }

    internal static void Release(LogicPart part)
    {
        try { part.Released(); }
        catch (Exception error) when (error is not OutOfMemoryException) { Log.Failure(error); }
    }

    public IEnumerable<LogicExecutor> WithInner() =>
        Parts.OfType<RunGraph>().Where(part => part.Inner is not null).SelectMany(part => part.Inner!.WithInner()).Prepend(this);

    protected static JsonObject? Saved(LogicTask task)
    {
        var section = new SaveSection([]);
        task.Save(section);
        return section.Json.Count == 0 ? null : section.Json;
    }

    protected static void Resume(LogicTask task, JsonNode? state) => task.Load(new(state as JsonObject ?? []));

    protected readonly record struct Check(LogicCondition Condition, bool Not);
}
