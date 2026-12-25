namespace Vultured.Logic;

/// <summary>The state machines and behaviour trees of one scene.</summary>
internal sealed class SceneLogic(AppServices app, Scene scene, Func<ScriptSession?> scripts)
{
    private sealed record Entry(Node Node, bool IsTree, string? Graph, LogicRunner Runner)
    {
        /// <summary>It began, or its component does not want it to.</summary>
        public bool Settled { get; set; }
    }

    private readonly Dictionary<string, LogicGraph> _graphs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<LogicPart>> _types = new(StringComparer.Ordinal);
    private List<Entry> _entries = [], _next = [];
    private long _edits = -1;

    public AppServices App { get; } = app;
    public Scene Scene { get; } = scene;

    public void Register(string name, LogicGraph graph) => _graphs[name] = graph;
    public void Register(string type, Func<LogicPart> create) => _types[type] = create;

    /// <summary>Reads each graph once, so that a crowd shares it.</summary>
    public LogicGraph Load(string key)
    {
        if (_graphs.TryGetValue(key, out var known)) return known;
        using var reader = new StreamReader(App.OpenAsset(key));
        return _graphs[key] = LogicGraph.Parse(key, reader.ReadToEnd());
    }

    public bool Knows(string type) => _types.ContainsKey(type) || LogicTypes.BuiltIn.ContainsKey(type);

    /// <summary>A new task or condition, or null for a class that neither the engine nor the project has.</summary>
    public LogicPart? Create(string type) =>
        _types.TryGetValue(type, out var create) || LogicTypes.BuiltIn.TryGetValue(type, out create) ? create() : scripts()?.CreateLogic(type);

    public void Dispatch(Node node, LogicEvent raised) => scripts()?.Dispatch(node, raised);

    /// <summary>What runs now, in the order of the scene tree.</summary>
    public IEnumerable<LogicRunner> Runners => _entries.Select(entry => entry.Runner);

    public LogicRunner? Get(Node node, bool tree)
    {
        if ((tree ? (object?)node.Components?.BehaviourTree : node.Components?.StateMachine) is null) return null;
        Follow();
        foreach (var entry in _entries) if (entry.Node == node && entry.IsTree == tree) return entry.Runner;
        return null;
    }

    /// <summary>Makes runners for the components that came and drops those of the ones that went.</summary>
    private void Follow()
    {
        if (_edits == Node.Edits) return;
        _edits = Node.Edits;
        _next.Clear();
        Visit(Scene.Root);
        (_entries, _next) = (_next, _entries);
        foreach (var entry in _next) if (!_entries.Contains(entry)) entry.Runner.Release();
        _next.Clear();
    }

    private void Visit(Node node)
    {
        if (node.Components is { } components)
        {
            if (components.StateMachine is { } machine) Keep(node, false, machine.Graph);
            if (components.BehaviourTree is { } tree) Keep(node, true, tree.Graph);
        }
        var children = node.Children;
        for (var index = 0; index < children.Count; index++) Visit(children[index]);
    }

    private void Keep(Node node, bool tree, string? graph)
    {
        if (scripts() is { } session && session.Leaving.Contains(node)) return;
        foreach (var entry in _entries)
            if (entry.Node == node && entry.IsTree == tree && entry.Graph == graph)
            {
                _next.Add(entry);
                return;
            }
        _next.Add(new(node, tree, graph, NewRunner(node, tree, graph)));
    }

    private LogicRunner NewRunner(Node node, bool tree, string? graph)
    {
        var runner = new LogicRunner(this, node, tree);
        runner.Use(graph);
        return runner;
    }

    /// <summary>One fixed step of every graph, in the order of the scene tree.</summary>
    public void Step(float seconds)
    {
        Follow();
        // A task may destroy its node or add another, which the next step sees.
        var entries = _entries;
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            if (!entry.Settled)
            {
                entry.Settled = true;
                if ((entry.IsTree ? (LogicSettings?)entry.Node.Components?.BehaviourTree : entry.Node.Components?.StateMachine) is { AutoStart: true } && !entry.Runner.IsRunning)
                    entry.Runner.Start();
            }
            entry.Runner.Step(seconds);
        }
    }

    /// <summary>Marks a runner as begun, for one that a save game put back.</summary>
    public void Settle(LogicRunner runner)
    {
        foreach (var entry in _entries) if (entry.Runner == runner) entry.Settled = true;
    }

    public void Close()
    {
        foreach (var entry in _entries) entry.Runner.Release();
        _entries.Clear();
        _edits = -1;
    }
}

/// <summary>The tasks and conditions that come with the engine.</summary>
internal static class LogicTypes
{
    public static IReadOnlyDictionary<string, Func<LogicPart>> BuiltIn { get; } = new Dictionary<string, Func<LogicPart>>(StringComparer.Ordinal)
    {
        [typeof(MoveTo).FullName!] = static () => new MoveTo(),
        [typeof(Wait).FullName!] = static () => new Wait(),
        [typeof(LookAt).FullName!] = static () => new LookAt(),
        [typeof(PlayAnimation).FullName!] = static () => new PlayAnimation(),
        [typeof(SetAnimatorParameter).FullName!] = static () => new SetAnimatorParameter(),
        [typeof(PlaySound).FullName!] = static () => new PlaySound(),
        [typeof(SetValue).FullName!] = static () => new SetValue(),
        [typeof(SendEvent).FullName!] = static () => new SendEvent(),
        [typeof(RunGraph).FullName!] = static () => new RunGraph(),
        [typeof(Compare).FullName!] = static () => new Compare(),
        [typeof(IsSet).FullName!] = static () => new IsSet(),
        [typeof(IsNear).FullName!] = static () => new IsNear(),
        [typeof(EventSent).FullName!] = static () => new EventSent(),
    };
}
