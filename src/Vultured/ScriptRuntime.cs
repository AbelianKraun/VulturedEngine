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

    public ScriptAssembly(byte[]? bytes) : base(isCollectible: true)
    {
        _behaviours = new(StringComparer.Ordinal);
        if (bytes is null) return;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            foreach (var type in LoadFromStream(stream).GetTypes())
                if (typeof(Behaviour).IsAssignableFrom(type) && type is { IsAbstract: false, ContainsGenericParameters: false }
                    && type.GetConstructor(Type.EmptyTypes) is not null)
                    _behaviours.Add(type.FullName!, type);
        }
        catch
        {
            Unload();
            throw;
        }
    }

    public string[] Types => _behaviours.Keys.Order(StringComparer.Ordinal).ToArray();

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

    public IEnumerable<(Node Node, Type Type)> Components(Scene scene)
    {
        foreach (var node in Scene.AuthoredNodes(scene.Root))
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
#if !VULTURED_BROWSER
    private readonly bool _ownsAssembly;
#endif
    private readonly Scene _scene;
    private readonly IInputContext _input;
    private readonly AppServices _services;
    private ZoneStreaming? _streaming;
    private readonly List<Behaviour?> _running = [];
    private bool _updating;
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

    internal static ScriptSession FromCompiled(Scene scene, IInputContext input, AppServices services, Func<string, Behaviour> compiled) =>
        new(compiled, scene, input, services);

    public void Start()
    {
#if !VULTURED_BROWSER
        if (_assembly is { } assembly)
        {
            foreach (var (node, type) in assembly.Components(_scene).ToArray())
                Add(node, (Behaviour)Activator.CreateInstance(type)!);
        }
        else
#endif
        {
            var bindings = Scene.AuthoredNodes(_scene.Root)
                .SelectMany(node => node.Behaviours.Select(name => (node, name))).ToArray();
            foreach (var (node, name) in bindings)
                Add(node, _compiled!(name));
        }
    }

    public T Add<T>(Node node, T script, Action<T>? configure = null) where T : Behaviour
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(node);
        var root = node;
        while (root.Parent is { } parent) root = parent;
        if (root != _scene.Root) throw new ArgumentException("The node must belong to this session's scene.", nameof(node));
        script.Scene = _scene;
        script.Node = node;
        script.Input = _input;
        script.App = _services;
        BehaviourFields.Apply(script);
        configure?.Invoke(script);
        _running.Add(script);
        try { script.Start(); }
        catch
        {
            Remove(script);
            throw;
        }
        return script;
    }

    public T? Find<T>(Node node) where T : Behaviour =>
        _running.OfType<T>().FirstOrDefault(script => script.Node == node);

    public bool Remove(Behaviour script)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (_disposed) return false;
        var index = _running.FindIndex(candidate => ReferenceEquals(candidate, script));
        if (index < 0) return false;
        if (_updating)
        {
            _running[index] = null;
            _removed = true;
        }
        else _running.RemoveAt(index);
        Stop(script);
        return true;
    }

    public void Update(Time time)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var count = _running.Count;
        _updating = true;
        try
        {
            for (var index = 0; index < count; index++) _running[index]?.Update(time);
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
        finally
        {
            _updating = false;
            if (_removed)
            {
                _running.RemoveAll(script => script is null);
                _removed = false;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        for (var index = _running.Count - 1; index >= 0; index--)
            if (_running[index] is { } script) Stop(script);
        _running.Clear();
#if !VULTURED_BROWSER
        if (_ownsAssembly) _assembly!.Unload();
#endif
    }

    private static void Stop(Behaviour script)
    {
        try { script.Stop(); }
        catch (Exception error) { Log.Error(error.ToString()); }
    }
}
