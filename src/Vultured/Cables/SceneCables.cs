using System.Numerics;
using Vultured.Physics2D;

namespace Vultured;

/// <summary>The simulated cables of a running scene, stepped with its physics. The desktop and the web player use the same.</summary>
internal sealed class SceneCables(Scene scene)
{
    // Passes over cables that share a body, so that they share its weight.
    private const int SharedPasses = 4;

    private readonly List<Cable> _stepping = [], _shared = [];
    private readonly Dictionary<ICableBody, CableLoad> _loads = new(ReferenceEqualityComparer.Instance);
    private readonly List<ICableBody> _gone = [];
    private long _stamp;

    /// <summary>The body of a node with a Body, Vehicle or Rigid body 2D component. Null in a host without one kind.</summary>
    public Func<Node, bool, ICableBody?>? Bodies { get; set; }
    /// <summary>Makes what a cable collides with, in 2D or in 3D.</summary>
    public Func<bool, ICableContacts?>? Contacts { get; set; }
    /// <summary>Gravity of the 3D world, or null for the default.</summary>
    public Func<Vector3?>? WorldGravity { get; set; }

    /// <summary>How far drawing is between the last two steps.</summary>
    public float Alpha { get; set; }

    public IWind Wind => scene.Wind;
    public Vector3 Gravity { get; private set; }
    public Vector3 Gravity2D => new(scene.Gravity2D, 0);

    /// <summary>Counts the steps, for hosts that collect colliders once for all cables.</summary>
    public long Steps => _stamp;

    /// <summary>What it holds per node, for tests of leaks.</summary>
    public int Tracked => _stepping.Count + _loads.Count;

    public ICableContacts? CreateContacts(bool flat) => Contacts?.Invoke(flat);

    /// <summary>One fixed step, before the physics worlds take theirs: the pull on bodies acts in it.</summary>
    public void Step(float seconds)
    {
        _stamp++;
        _stepping.Clear();
        _shared.Clear();
        Gravity = WorldGravity?.Invoke() ?? new(0, -9.81f, 0);
        Collect(scene.Root);
        for (var index = _stepping.Count - 1; index >= 0; index--)
            if (!_stepping[index].BeginStep(this, seconds)) _stepping.RemoveAt(index);
        foreach (var (body, load) in _loads)
            if (load.Stamp != _stamp) _gone.Add(body);
        foreach (var body in _gone) _loads.Remove(body);
        _gone.Clear();
        if (_stepping.Count == 0) return;
        foreach (var load in _loads.Values) load.Begin(seconds);
        foreach (var cable in _stepping)
            if (cable.IsCoupled(this)) _shared.Add(cable);

        var h = seconds / CableChain.Substeps;
        for (var substep = 1; substep <= CableChain.Substeps; substep++)
        {
            foreach (var load in _loads.Values) load.Integrate(1f / CableChain.Substeps);
            foreach (var cable in _stepping) cable.Predict(h, (float)substep / CableChain.Substeps);
            foreach (var cable in _stepping) cable.Pull(h);
            for (var pass = 1; pass < SharedPasses; pass++)
                foreach (var cable in _shared) cable.Pull(h);
            foreach (var cable in _stepping) cable.Finish(h);
        }
        foreach (var load in _loads.Values) load.End();
        foreach (var cable in _stepping) cable.EndStep(this, seconds);
        // A cable that breaks adds a node, and its script may do anything.
        _shared.Clear();
        _shared.AddRange(_stepping);
        for (var index = _shared.Count - 1; index >= 0; index = Math.Min(index, _shared.Count) - 1)
            if (InScene(_shared[index].Node)) _shared[index].CheckBreak();
    }

    private bool InScene(Node node)
    {
        while (node.Parent is { } parent) node = parent;
        return node == scene.Root;
    }

    private void Collect(Node node)
    {
        if (node.Components?.Cable is { Mode: CableMode.Simulated }) _stepping.Add(node.Runtime.Cable!);
        var children = node.Children;
        for (var index = 0; index < children.Count; index++) Collect(children[index]);
    }

    /// <summary>The body that moves <paramref name="holder"/>: its own or that of the nearest node above it.</summary>
    public ICableBody? FindBody(Node holder, bool flat, ref Node? found, ref object? settings, ref ICableBody? body)
    {
        for (var node = holder; node is not null; node = node.Parent)
        {
            if (node.Components is not { } components || (flat ? components.RigidBody2D : (object?)components.Body ?? components.Vehicle) is not { } own) continue;
            if (found == node && ReferenceEquals(settings, own) && body is { IsGone: false }) return body;
            (found, settings) = (node, own);
            return body = Bodies?.Invoke(node, flat);
        }
        found = null;
        return body = null;
    }

    public CableLoad Load(ICableBody body)
    {
        if (!_loads.TryGetValue(body, out var load)) _loads.Add(body, load = new(body));
        if (load.Stamp != _stamp) (load.Stamp, load.Holds) = (_stamp, 0);
        return load;
    }

    /// <summary>Runs without a 3D physics world: Body components hold cables and stop them, and only 2D bodies are pulled.</summary>
    public void ConnectToNodes(AppServices app)
    {
        var colliders = new NodeCableColliders(scene);
        Bodies = (node, flat) => flat ? app.GetBody2D(node) : NodeCableColliders.Body(node);
        Contacts = flat => flat ? new CableColliders2D(() => app.Scene2D.World) : colliders.Create();
    }

    /// <summary>The scene stopped running.</summary>
    public void Disconnect()
    {
        (Bodies, Contacts, WorldGravity) = (null, null, null);
        _stepping.Clear();
        _shared.Clear();
        _loads.Clear();
    }

    /// <summary>Lets go of nodes that leave the scene, without waiting for the next step.</summary>
    public void Remove(IEnumerable<Node> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.Components?.Cable is null || node.Runtime.Cable is not { } cable) continue;
            cable.Release();
            _stepping.Remove(cable);
        }
        _shared.Clear();
        // The next step finds the bodies of the cables that stay.
        _loads.Clear();
    }
}

public sealed partial class Scene
{
    private SceneCables? _cables;
    internal SceneCables Cables => _cables ??= new(this);

    /// <summary>
    /// Adds a node with a Cable under <see cref="Root"/>, from <paramref name="start"/> to <paramref name="end"/> until the
    /// settings name nodes that hold it. <paramref name="material"/> draws it; without one it works and is not seen. Remove the
    /// node, or the component, to remove the cable; <c>App.GetCable(node)</c> changes it.
    /// </summary>
    public Node CreateCable(string name, Vector3 start, Vector3 end, CableSettings settings, Material? material = null)
    {
        settings = settings with { EndOffset = end - start };
        settings.Validate();
        var node = Root.Add(Placed(name, start, Quaternion.Identity, new() { Cable = settings }));
        if (material is not null) node.AddMeshRenderer(null, material);
        return node;
    }
}

public sealed partial class AppServices
{
    /// <summary>
    /// The Cable component of <paramref name="node"/> at runtime, or null when it has none: its length, ends, pull and points,
    /// and cutting it. Add one with <see cref="Scene.CreateCable"/> or through <see cref="Node.Components"/>.
    /// </summary>
    public Cable? GetCable(Node node) => node.Runtime.Cable;
}
