#if !VULTURED_BROWSER
using System.Reflection;
using System.Runtime.Loader;
#endif
using Silk.NET.Input;

namespace Vultured;

#if !VULTURED_BROWSER
internal sealed class ScriptAssembly : AssemblyLoadContext
{
    private readonly Dictionary<string, Type> _behaviours;
    private readonly Dictionary<string, Type> _logic;

    public ScriptAssembly(byte[]? bytes) : base(isCollectible: true)
    {
        (_behaviours, _logic) = (new(StringComparer.Ordinal), new(StringComparer.Ordinal));
        if (bytes is null) return;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            Defined = LoadFromStream(stream).GetTypes();
            foreach (var type in Defined)
            {
                if (type is not { IsAbstract: false, ContainsGenericParameters: false } || type.GetConstructor(Type.EmptyTypes) is null) continue;
                if (typeof(Behaviour).IsAssignableFrom(type)) _behaviours.Add(type.FullName!, type);
                else if (typeof(Logic.LogicPart).IsAssignableFrom(type) && type.IsDefined(typeof(Logic.LogicNodeAttribute))) _logic.Add(type.FullName!, type);
            }
        }
        catch
        {
            Unload();
            throw;
        }
    }

    /// <summary>Behaviours of an assembly that is already loaded.</summary>
    internal ScriptAssembly(IEnumerable<Type> types) : base(isCollectible: true) =>
        (_behaviours, _logic) = (types.ToDictionary(type => type.FullName!, StringComparer.Ordinal), new(StringComparer.Ordinal));

    /// <summary>The same types again, for a game that starts over under code that knows them. Their static fields keep their values.</summary>
    internal ScriptAssembly(ScriptAssembly other) : base(isCollectible: true) => (_behaviours, _logic, Defined) = (other._behaviours, other._logic, other.Defined);

    /// <summary>Every type of the assembly, behaviours or not.</summary>
    internal Type[] Defined { get; } = [];

    public string[] Types => _behaviours.Keys.Order(StringComparer.Ordinal).ToArray();

    /// <summary>The names of the tasks and conditions for state machines and behaviour trees.</summary>
    internal string[] LogicNames => [.. _logic.Keys.Order(StringComparer.Ordinal)];

    internal Logic.LogicPart? CreateLogic(string type) =>
        _logic.TryGetValue(type, out var known) ? (Logic.LogicPart)Activator.CreateInstance(known)! : null;

    /// <summary>What the editor knows of the tasks and conditions. The result stays valid after this assembly unloads.</summary>
    internal Logic.LogicType[] DescribeLogic() => [.. _logic.Values.Select(Logic.LogicType.Describe)];

    /// <summary>The editable fields of every behaviour. The result stays valid after this assembly unloads.</summary>
    public Dictionary<string, ScriptField[]> DescribeFields()
    {
        var fields = new Dictionary<string, ScriptField[]>(StringComparer.Ordinal);
        foreach (var (name, type) in _behaviours)
        {
            fields.Add(name, ScriptField.Describe(type, out var problem));
            if (problem is not null)
                Log.Warning($"{name}: the inspector cannot show the script's default values because its constructor failed. {problem}");
        }
        return fields;
    }

    public IEnumerable<(Node Node, Type Type)> Components(IEnumerable<Node> nodes)
    {
        foreach (var node in nodes)
            foreach (var name in node.Behaviours)
                yield return (node, _behaviours.TryGetValue(name, out var type) ? type
                    : throw new InvalidOperationException($"Node '{node.Name}' references missing C# behaviour '{name}'."));
    }

    protected override Assembly? Load(AssemblyName name) =>
        AssemblyName.ReferenceMatchesDefinition(name, typeof(Behaviour).Assembly.GetName()) ? typeof(Behaviour).Assembly : null;
}
#endif

internal sealed class ScriptSession : IDisposable
{
#if !VULTURED_BROWSER
    private readonly ScriptAssembly? _assembly;
#endif
    private readonly Func<string, Behaviour>? _compiled;
    private Func<string, Logic.LogicPart?>? _compiledLogic;
#if !VULTURED_BROWSER
    private readonly bool _ownsAssembly;
#endif
    private readonly Scene _scene;
    private readonly IInputContext _input;
    private readonly AppServices _services;
    private ZoneStreaming? _streaming;
    private readonly List<Behaviour?> _running = [];
    private readonly ScriptScheduler _scheduler = new();
    private readonly Dictionary<Node, Behaviour[]> _contactScripts = [];
    private Time? _fixedTime;
    // Phases nest when a script advances the physics itself.
    private int _iterating;
    private bool _removed;
    private bool _disposed;

#if !VULTURED_BROWSER
    public ScriptSession(Scene scene, IInputContext input, AppServices services, byte[]? bytes, ScriptAssembly? shared = null)
    {
        _ownsAssembly = shared is null;
        _assembly = shared ?? new ScriptAssembly(bytes);
        _scene = scene;
        _input = input;
        _services = services;
    }

#endif
    private ScriptSession(Func<string, Behaviour> compiled, Scene scene, IInputContext input, AppServices services)
    {
        _scene = scene;
        _input = input;
        _services = services;
        _compiled = compiled;
    }

    internal static ScriptSession FromCompiled(Scene scene, IInputContext input, AppServices services, Func<string, Behaviour> compiled,
        Func<string, Logic.LogicPart?>? logic = null) => new(compiled, scene, input, services) { _compiledLogic = logic };

    public void Start() => Start(Scene.AuthoredNodes(_scene.Root));

    /// <summary>Creates and starts the behaviours the nodes name, in order. A node that an earlier Start took out of the scene is skipped.</summary>
    internal void Start(IEnumerable<Node> nodes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
#if !VULTURED_BROWSER
        if (_assembly is { } assembly)
        {
            foreach (var (node, type) in assembly.Components(nodes).ToArray())
                if (InScene(node)) Add(node, (Behaviour)Activator.CreateInstance(type)!);
        }
        else
#endif
        {
            var bindings = nodes.SelectMany(node => node.Behaviours.Select(name => (node, name))).ToArray();
            foreach (var (node, name) in bindings)
                if (InScene(node)) Add(node, _compiled!(name));
        }
    }

    /// <summary>Stops every behaviour on the nodes, last started first.</summary>
    internal void Stop(IReadOnlyCollection<Node> nodes)
    {
        var stopping = nodes.ToHashSet();
        var scripts = _running.OfType<Behaviour>().Where(script => stopping.Contains(script.Node)).ToArray();
        for (var index = scripts.Length - 1; index >= 0; index--) Remove(scripts[index]);
    }

    /// <summary>The nodes being destroyed or despawned, which count as gone while their scripts stop.</summary>
    internal HashSet<Node> Leaving { get; } = [];

    internal bool InScene(Node node)
    {
        for (; !Leaving.Contains(node); node = node.Parent)
            if (node.Parent is null) return node == _scene.Root;
        return false;
    }

    public T Add<T>(Node node, T script, Action<T>? configure = null) where T : Behaviour
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(node);
        if (!InScene(node)) throw new ArgumentException("The node must belong to this session's scene and not be on its way out.", nameof(node));
        script.Scene = _scene;
        script.Node = node;
        script.Input = _input;
        script.App = _services;
        script.Context = _scheduler.CreateContext(node);
        BehaviourFields.Apply(script);
        configure?.Invoke(script);
        _running.Add(script);
        node.CountEdit();
        if (script.ListensToContacts)
        {
            _contactScripts[node] = [.. _contactScripts.GetValueOrDefault(node) ?? [], script];
            ContactScriptsVersion++;
            NewContactNodes.Add(node);
        }
        try
        {
            using var _ = ScriptContext.Enter(script.Context);
            script.Start();
        }
        catch (Exception error) when (ScriptContext.Blame(error))
        {
            Remove(script);
            throw;
        }
        return script;
    }

    public T? Find<T>(Node node) where T : Behaviour =>
        _running.OfType<T>().FirstOrDefault(script => script.Node == node);

    /// <summary>All the behaviours that run.</summary>
    internal IEnumerable<Behaviour> Running => _running.OfType<Behaviour>();

    /// <summary>The behaviours running on <paramref name="node"/>, in the order they were attached.</summary>
    internal IEnumerable<Behaviour> On(Node node) => _running.OfType<Behaviour>().Where(script => script.Node == node);

    public bool Remove(Behaviour script)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (_disposed) return false;
        var index = _running.FindIndex(candidate => ReferenceEquals(candidate, script));
        if (index < 0) return false;
        if (_iterating > 0)
        {
            _running[index] = null;
            _removed = true;
        }
        else _running.RemoveAt(index);
        script.Node.CountEdit();
        if (_contactScripts.TryGetValue(script.Node, out var listeners))
        {
            listeners = [.. listeners.Where(listener => listener != script)];
            if (listeners.Length > 0) _contactScripts[script.Node] = listeners;
            else _contactScripts.Remove(script.Node);
        }
        Stop(script);
        return true;
    }

    /// <summary>The timers and waits of this scene's scripts.</summary>
    internal ScriptScheduler Scheduler => _scheduler;

    /// <summary>Resumes what the scripts await, runs their timers, then their Update.</summary>
    public void Update(Time time)
    {
        _scene.TileSeconds += time.Delta;
        ObjectDisposedException.ThrowIf(_disposed, this);
        _scheduler.Advance(time.Delta, time.UnscaledDelta);
        Run(static (script, time) => script.Update(time), time);
        _services?.UpdateStory(time);
        _scene.Timeline?.Advance(_scene, time.Delta);
        if (_streaming is not null || _scene.StreamingZones.Length != 0)
        {
#if VULTURED_BROWSER
            var loader = _services?.Scenes;
#else
            var loader = _services?.SceneLoader;
#endif
            if (loader is not null)
                (_streaming ??= new()).Update(loader, _scene.StreamingZones, _scene.MainCamera.Position);
        }
    }

    /// <summary>Runs the scripts' FixedUpdate for one step of <paramref name="seconds"/>.</summary>
    public void FixedUpdate(float seconds)
    {
        _fixedTime ??= new Time(_services?.Time);
        _fixedTime.Step(seconds);
        Run(static (script, time) => script.FixedUpdate(time), _fixedTime);
        _services?.StepLogic(seconds);
    }

    public void LateUpdate(Time time) => Run(static (script, time) => script.LateUpdate(time), time);

    // Scripts attached meanwhile wait for the next phase, and removed ones leave a gap until the loop is over.
    private void Run(Action<Behaviour, Time> phase, Time time)
    {
        var count = _running.Count;
        _iterating++;
        try
        {
            for (var index = 0; index < count; index++)
            {
                if (_running[index] is not { } script) continue;
                using var _ = ScriptContext.Enter(script.Context);
                phase(script, time);
            }
        }
        finally
        {
            if (--_iterating == 0 && _removed)
            {
                _running.RemoveAll(script => script is null);
                _removed = false;
            }
        }
    }

    /// <summary>Whether any running script overrides a collision or trigger callback.</summary>
    internal bool HasContactScripts => _contactScripts.Count > 0;
    /// <summary>Changes when a script that overrides one is attached.</summary>
    internal int ContactScriptsVersion { get; private set; }
    /// <summary>The nodes that got such a script since the physics last looked.</summary>
    internal HashSet<Node> NewContactNodes { get; } = [];
    internal bool ListensToContacts(Node node) => _contactScripts.ContainsKey(node);

    /// <summary>
    /// Turns one physics step's touches into callbacks. Each script gets its own enter, also when it was attached while the
    /// two already touched, and an exit only if it got the enter.
    /// </summary>
    internal void Dispatch(IReadOnlyList<Touch> touches)
    {
        foreach (var touch in touches)
        {
            if (touch.Reported)
            {
                // A pair that a callback ends, or that only a swept body touched, gets its exit on the next step.
                touch.Reported = false;
                Report(touch, touch.NodeA, touch.NodeB, flipped: false);
                Report(touch, touch.NodeB, touch.NodeA, flipped: true);
                continue;
            }
            if (touch.Shapes.Count > 0 || touch.Entered.Count == 0) continue;
            var entered = touch.Entered.ToArray();
            touch.Entered.Clear();
            foreach (var script in entered)
            {
                if (script.Context.Ending) continue;
                using var _ = ScriptContext.Enter(script.Context);
                var other = script.Node == touch.NodeA ? touch.NodeB : touch.NodeA;
                if (touch.IsTrigger) script.OnTriggerExit(other!);
                else script.OnCollisionExit(new(other, []));
            }
        }
    }

    /// <summary>Tells the scripts of a node that it broke.</summary>
    internal void Dispatch(BreakEvent broken)
    {
        if (_disposed) return;
        foreach (var script in On(broken.Node).ToArray())
        {
            if (script.Context.Ending) continue;
            using var _ = ScriptContext.Enter(script.Context);
            script.OnBreak(broken);
        }
    }

    /// <summary>Tells the scripts of a node about a step of a dialogue or a cutscene.</summary>
    internal void Dispatch(StoryEvent raised)
    {
        if (_disposed || raised.Node is not { } node) return;
        foreach (var script in On(node).ToArray())
        {
            if (script.Context.Ending) continue;
            using var _ = ScriptContext.Enter(script.Context);
            script.OnStoryEvent(raised);
        }
    }

    /// <summary>Tells the scripts of a node about an event that a graph sent.</summary>
    internal void Dispatch(Node node, Logic.LogicEvent raised)
    {
        if (_disposed) return;
        foreach (var script in On(node).ToArray())
        {
            if (script.Context.Ending) continue;
            using var _ = ScriptContext.Enter(script.Context);
            script.OnLogicEvent(raised);
        }
    }

    /// <summary>A task or condition class of the project's scripts, or null when there is none of this name.</summary>
    internal Logic.LogicPart? CreateLogic(string type)
    {
#if !VULTURED_BROWSER
        if (_assembly?.CreateLogic(type) is { } part) return part;
#endif
        return _compiledLogic?.Invoke(type);
    }

    private void Report(Touch touch, Node? node, Node? other, bool flipped)
    {
        if (node is null || node == other || (touch.IsTrigger && other is null)
            || !_contactScripts.TryGetValue(node, out var scripts)) return;
        Collision? collision = null;
        foreach (var script in scripts)
        {
            if (script.Context.Ending || !touch.IsTrigger && !script.ListensToCollisions) continue;
            var entering = !touch.Entered.Contains(script);
            if (!entering && touch.IsTrigger) continue;
            if (entering) touch.Entered.Add(script);
            using var _ = ScriptContext.Enter(script.Context);
            if (touch.IsTrigger)
            {
                script.OnTriggerEnter(other!);
                continue;
            }
            collision ??= new(other, [.. flipped ? touch.Contacts.Select(contact => contact.Flipped) : touch.Contacts]);
            if (entering) script.OnCollisionEnter(collision);
            else script.OnCollisionStay(collision);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        for (var index = _running.Count - 1; index >= 0; index--)
            if (_running[index] is { } script) Stop(script);
        _services?.EndLogic();
        _services?.EndStory();
        _running.Clear();
        _contactScripts.Clear();
        _scheduler.Close();
#if !VULTURED_BROWSER
        if (_ownsAssembly) _assembly!.Unload();
#endif
    }

    private void Stop(Behaviour script)
    {
        try
        {
            using var _ = ScriptContext.Enter(script.Context);
            script.Stop();
        }
        catch (Exception error) when (ScriptContext.Blame(error)) { Log.Failure(error); }
        _scheduler.Close(script.Context);
    }
}
