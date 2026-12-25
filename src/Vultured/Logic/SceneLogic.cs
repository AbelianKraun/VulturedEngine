namespace Vultured.Logic;

/// <summary>The state machines and behaviour trees of one scene.</summary>
internal sealed class SceneLogic(AppServices app, Scene scene, Func<ScriptSession?> scripts)
{
    private sealed class Entry(Node node, string? graph, LogicRunner runner)
    {
        public Node Node { get; } = node;
        public string? Graph { get; } = graph;
        public LogicRunner Runner { get; } = runner;
        /// <summary>The last look through the scene that found it.</summary>
        public int Visit;
    }

    private readonly Dictionary<string, LogicGraph> _graphs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<LogicPart>> _types = new(StringComparer.Ordinal);
    private readonly Dictionary<(Node Node, bool Tree), Entry> _byNode = [];
    private List<Entry> _entries = [], _next = [];
    // What a step goes through, whatever the tasks do to the scene meanwhile.
    private readonly List<LogicRunner> _order = [];
    private long _edits = -1;
    private int _visit;
    private bool _following;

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
        return _byNode.GetValueOrDefault((node, tree))?.Runner;
    }

    /// <summary>Makes runners for the components that came and drops those of the ones that went.</summary>
    private void Follow()
    {
        // A task that is being made may ask for a runner; it gets those that are there by then.
        if (_following || _edits == Node.Edits) return;
        _edits = Node.Edits;
        _visit++;
        _next.Clear();
        _following = true;
        try { Visit(Scene.Root); }
        finally { _following = false; }
        (_entries, _next) = (_next, _entries);
        // Releasing one ends its tasks, which may ask for a runner and so come back here.
        LogicRunner[] gone = [.. _next.Where(entry => entry.Visit != _visit).Select(static entry => entry.Runner)];
        foreach (var entry in _next)
            if (entry.Visit != _visit && _byNode.GetValueOrDefault((entry.Node, entry.Runner.IsTree)) == entry) _byNode.Remove((entry.Node, entry.Runner.IsTree));
        _next.Clear();
        foreach (var runner in gone) runner.Release();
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
        if (!_byNode.TryGetValue((node, tree), out var entry) || entry.Graph != graph)
            _byNode[(node, tree)] = entry = new(node, graph, NewRunner(node, tree, graph));
        entry.Visit = _visit;
        _next.Add(entry);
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
        _order.Clear();
        foreach (var entry in _entries) _order.Add(entry.Runner);
        for (var index = 0; index < _order.Count; index++)
        {
            _order[index].Begin();
            _order[index].Step(seconds);
        }
    }

    public void Close()
    {
        LogicRunner[] all = [.. Runners];
        _entries.Clear();
        _byNode.Clear();
        foreach (var runner in all) runner.Release();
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
        [typeof(StartDialogue).FullName!] = static () => new StartDialogue(),
        [typeof(SetValue).FullName!] = static () => new SetValue(),
        [typeof(SendEvent).FullName!] = static () => new SendEvent(),
        [typeof(RunGraph).FullName!] = static () => new RunGraph(),
        [typeof(Compare).FullName!] = static () => new Compare(),
        [typeof(IsSet).FullName!] = static () => new IsSet(),
        [typeof(IsNear).FullName!] = static () => new IsNear(),
        [typeof(EventSent).FullName!] = static () => new EventSent(),
    };
}
