using System.Numerics;

namespace Vultured;

/// <summary>What a player does for nodes that join or leave a running scene.</summary>
/// <param name="Add">Creates the runtime side of the nodes' components, as when a scene loads.</param>
/// <param name="Remove">Releases what <paramref name="Add"/> created. Safe on nodes that hold nothing.</param>
/// <param name="ReadPrefab">Reads the prefab asset at a path under Assets/.</param>
internal sealed record NodeHost(Action<IReadOnlyList<Node>> Add, Action<IReadOnlyList<Node>> Remove, Func<string, Node>? ReadPrefab = null);

/// <summary>
/// Creates and removes prefab instances while the game runs, from <c>App.Prefabs</c>. A name is a <c>.prefab.json</c>
/// path under Assets/, with or without that ending, or a name given to <see cref="Register"/>. The prefab is read the first
/// time it is used. An instance is live when <see cref="Spawn"/> returns: its components run and its behaviours have started.
/// </summary>
public sealed class PrefabService
{
    internal const string Extension = ".prefab.json";

    private sealed class Pool
    {
        public Pool(string key, Node template)
        {
            (Key, Template) = (key, template);
            template.PrefabSource = key;
        }

        public string Key { get; }
        public Node Template { get; }
        public Stack<NodeCopy> Idle { get; } = [];
    }

    private readonly Dictionary<string, Pool> _pools = new(StringComparer.Ordinal);
    private readonly Dictionary<Node, (Pool Pool, NodeCopy Copy, long Spawn)> _instances = [];
    private long _spawns;
    private readonly Scene _scene;
    private readonly Func<ScriptSession> _scripts;
    private readonly NodeHost _host;

    internal PrefabService(Scene scene, Func<ScriptSession> scripts, NodeHost host)
    {
        _scene = scene;
        _scripts = scripts;
        _host = host;
    }

    /// <summary>
    /// Adds an instance of <paramref name="prefab"/> to the scene and returns its root node, taking one from the pool when
    /// there is one. If a component or a behaviour's <c>Start</c> fails, the instance is removed again and the exception passes on.
    /// </summary>
    /// <param name="position">World position; null keeps the prefab's own, relative to <paramref name="parent"/>.</param>
    /// <param name="rotation">World rotation; null keeps the prefab's own, relative to <paramref name="parent"/>.</param>
    /// <param name="parent">The node to add it under; null is the scene's root.</param>
    /// <param name="configure">Changes the instance before its components are created and its behaviours start, for example
    /// with <c>node.SetBehaviourField</c>.</param>
    /// <exception cref="FileNotFoundException">There is no such prefab in the project or the game package.</exception>
    public Node Spawn(string prefab, Vector3? position = null, Quaternion? rotation = null, Node? parent = null, Action<Node>? configure = null)
    {
        parent = Parent(parent);
        var pool = Load(prefab);
        var copy = Take(pool);
        Place(copy.Root, parent, position, rotation);
        configure?.Invoke(copy.Root);
        return Start(pool, copy, parent);
    }

    /// <summary>The saved identity of a live instance, or null when <paramref name="node"/> is not the root of one.</summary>
    internal SavedSpawn? Describe(Node node) => !_instances.TryGetValue(node, out var item) ? null
        : new(item.Pool.Key, node.Parent == _scene.Root ? null : node.Parent?.Id, [.. item.Copy.Nodes.Select(member => member.Id)]);

    /// <summary>Tells a live instance from a later one that got its nodes from the pool. 0 when it is not live.</summary>
    internal long SpawnOf(Node node) => _instances.TryGetValue(node, out var item) ? item.Spawn : 0;

    /// <summary>The nodes that came with the live instance <paramref name="root"/>, also those destroyed or moved away since.</summary>
    internal IEnumerable<Node> Members(Node root) => _instances.TryGetValue(root, out var item) ? item.Copy.Nodes : [];

    /// <summary>Despawns the instances a save keeps, before a load brings back the ones it holds.</summary>
    /// <param name="all">The save holds every instance.</param>
    internal void DespawnSaveable(bool all = false)
    {
        foreach (var root in _instances.Keys.Where(root => all || root.Components?.Saveable is not null).ToArray()) Despawn(root);
    }

    /// <summary>Spawns a saved instance again under the IDs it had, so its state and the references to it find it.</summary>
    internal Node Respawn(SavedSpawn saved, Node parent, Action<Node> configure)
    {
        var pool = Load(saved.Prefab);
        var copy = Take(pool);
        copy.Reset(saved.Nodes);
        configure(copy.Root);
        return Start(pool, copy, parent);
    }

    private static NodeCopy Take(Pool pool) => pool.Idle.TryPop(out var idle) ? idle : new(pool.Template);

    private Node Start(Pool pool, NodeCopy copy, Node parent)
    {
        _instances.Add(copy.Root, (pool, copy, ++_spawns));
        return Start(copy.Root, parent);
    }

    /// <summary>
    /// Removes an instance from the scene as <c>App.Destroy</c> does and keeps its nodes for a later <see cref="Spawn"/>,
    /// which gets them as the prefab describes them, with new behaviour objects. Returns false when <paramref name="instance"/>
    /// is not the root of a live instance.
    /// </summary>
    public bool Despawn(Node instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        if (!_instances.TryGetValue(instance, out var item)) return false;
        // A script can move a node of the instance elsewhere; it goes back to the pool too.
        Release(instance, Scene.AuthoredNodes(instance).Union(item.Copy.Nodes));
        item.Copy.Reset();
        item.Pool.Idle.Push(item.Copy);
        return true;
    }

    /// <summary>
    /// Reads the prefab with its meshes and materials and fills its pool up to <paramref name="count"/> instances. What its
    /// components load when they start, such as sounds and particle textures, still loads at the first <see cref="Spawn"/>.
    /// </summary>
    public void Prewarm(string prefab, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var pool = Load(prefab);
        while (pool.Idle.Count < count) pool.Idle.Push(new(pool.Template));
    }

    /// <summary>
    /// Makes a copy of <paramref name="template"/>, for example nodes built in code, spawnable as <paramref name="name"/>.
    /// It replaces a prefab with the same name for the instances spawned from now on.
    /// </summary>
    public void Register(string name, Node template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var key = Key(name);
        _pools[key] = new(key, new NodeCopy(template).Root);
    }

    /// <summary>Forgets a prefab and its pool. Live instances stay; despawning one later drops it. The next spawn reads the prefab again.</summary>
    public bool Unload(string prefab) => _pools.Remove(Key(prefab));

    /// <summary>The live instances of <paramref name="prefab"/>.</summary>
    public Node[] Instances(string prefab) => _pools.TryGetValue(Key(prefab), out var pool)
        ? _instances.Where(item => item.Value.Pool == pool).Select(item => item.Key).ToArray() : [];

    /// <summary>How many instances of <paramref name="prefab"/> are live.</summary>
    public int Count(string prefab) => _pools.TryGetValue(Key(prefab), out var pool) ? _instances.Values.Count(item => item.Pool == pool) : 0;

    /// <summary>How many despawned or prewarmed instances of <paramref name="prefab"/> wait for reuse.</summary>
    public int Pooled(string prefab) => _pools.TryGetValue(Key(prefab), out var pool) ? pool.Idle.Count : 0;

    internal static string Key(string prefab)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefab);
        var key = prefab.Replace('\\', '/');
        return key.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? key : key + Extension;
    }

    internal Node Instantiate(Node source, Vector3? position, Quaternion? rotation, Node? parent)
    {
        ArgumentNullException.ThrowIfNull(source);
        parent = Parent(parent ?? source.Parent);
        var copy = new NodeCopy(source).Root;
        Place(copy, parent, position, rotation);
        return Start(copy, parent);
    }

    internal Node Add(Node node, Node? parent)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.Parent is not null || node == _scene.Root)
            throw new ArgumentException($"'{node.Name}' already has a parent. Spawn a node before adding it anywhere.", nameof(node));
        return Start(node, Parent(parent));
    }

    internal bool Destroy(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node == _scene.Root) throw new ArgumentException("The scene's root cannot be destroyed.", nameof(node));
        if (!InScene(node)) return false;
        Release(node, Scene.AuthoredNodes(node));
        return true;
    }

    private Node Start(Node node, Node parent)
    {
        parent.Add(node);
        var nodes = Scene.AuthoredNodes(node).ToArray();
        try
        {
            _host.Add(nodes);
            _scripts().Start(nodes);
        }
        catch
        {
            // Again from the tree: a Start that ran may have spawned nodes under it, or moved some of its own away.
            Release(node, Scene.AuthoredNodes(node).Union(nodes));
            throw;
        }
        return node;
    }

    /// <summary>Stops and releases the nodes and takes <paramref name="root"/> out of the scene. Nothing can join them meanwhile.</summary>
    private void Release(Node root, IEnumerable<Node> members)
    {
        var nodes = members.ToArray();
        var scripts = _scripts();
        // First, so that a Stop that despawns or destroys the same nodes again does nothing.
        foreach (var node in nodes) _instances.Remove(node);
        scripts.Leaving.UnionWith(nodes);
        try
        {
            scripts.Stop(nodes);
            _host.Remove(nodes);
            root.Parent?.Remove(root);
        }
        finally { scripts.Leaving.ExceptWith(nodes); }
    }

    private Pool Load(string prefab)
    {
        var key = Key(prefab);
        if (_pools.TryGetValue(key, out var pool)) return pool;
        if (_host.ReadPrefab is not { } read)
            throw new FileNotFoundException($"No prefab is registered as '{prefab}', and this host has no prefab assets. Call App.Prefabs.Register first.", key);
        return _pools[key] = new(key, read(key));
    }

    private Node Parent(Node? parent) => parent is null || InScene(parent) ? parent ?? _scene.Root
        : throw new ArgumentException($"The parent '{parent.Name}' is not in this scene, or is being destroyed.", nameof(parent));

    private bool InScene(Node node) => _scripts().InScene(node);

    private static void Place(Node node, Node parent, Vector3? position, Quaternion? rotation)
    {
        if (position is { } point)
            node.Transform.Position = Matrix4x4.Invert(parent.WorldMatrix, out var inverse) ? Vector3.Transform(point, inverse)
                : throw new ArgumentException($"The parent '{parent.Name}' has no scale to place a node in.", nameof(parent));
        if (rotation is { } turn)
            node.Transform.Rotation = Matrix4x4.Decompose(parent.WorldMatrix, out _, out var parentRotation, out _)
                ? Quaternion.Normalize(Quaternion.Inverse(parentRotation) * turn) : turn;
    }
}
