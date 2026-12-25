using System.Numerics;

namespace Vultured;

/// <summary>
/// The emitters of a scene's Particle emitter components (<see cref="ParticleSettings"/>), for SceneRuntime and the web
/// player alike. Each is created when the scene starts and added to <see cref="Scene.Emitters"/>; every frame it follows
/// its node: position, the component's direction and fan axis turned with the node, and spawning only while the node is shown.
/// </summary>
internal sealed class AuthoredEmitters
{
    private readonly List<(Node Node, ParticleEmitter Emitter, Vector3 Direction, Vector3 FanAxis)> _items = [];

    public int Count => _items.Count;

    /// <summary>Creates the emitter of <paramref name="node"/>'s component, bursts it if the component asks, and adds it to the scene.</summary>
    public ParticleEmitter Add(Scene scene, Node node, ParticleSettings settings)
    {
        var emitter = Create(node, settings);
        if (emitter.Enabled && settings.Burst > 0) emitter.Burst(settings.Burst);
        scene.Emitters.Add(emitter);
        _items.Add((node, emitter, settings.Direction, settings.FanAxis));
        return emitter;
    }

    /// <summary>The emitter that runs for the node's component, or null.</summary>
    public ParticleEmitter? Find(Node node) => _items.Find(item => item.Node == node).Emitter;

    /// <summary>Has the emitter of <paramref name="node"/> follow the direction and fan axis of changed settings.</summary>
    public void Aim(Node node, ParticleSettings settings)
    {
        var index = _items.FindIndex(item => item.Node == node);
        if (index >= 0) _items[index] = _items[index] with { Direction = settings.Direction, FanAxis = settings.FanAxis };
    }

    /// <summary>An emitter with <paramref name="settings"/> where <paramref name="node"/> stands, in no scene yet.</summary>
    internal static ParticleEmitter Create(Node node, ParticleSettings settings) => new(settings.Capacity, settings.Seed)
    {
        Position = node.WorldMatrix.Translation, Enabled = node.VisibleInHierarchy, Rate = settings.Rate,
        LifetimeMin = settings.LifetimeMin, LifetimeMax = settings.LifetimeMax, Direction = settings.Direction,
        ConeAngle = settings.ConeAngle, Shape = settings.Shape, FanAngle = settings.FanAngle, FanThickness = settings.FanThickness,
        FanAxis = Vector3.TransformNormal(settings.FanAxis, node.WorldMatrix), SpeedMin = settings.SpeedMin, SpeedMax = settings.SpeedMax, Gravity = settings.Gravity,
        Drag = settings.Drag, SpinMax = settings.SpinMax, StartSize = settings.StartSize, EndSize = settings.EndSize,
        StartColor = settings.StartColor, EndColor = settings.EndColor, Blend = settings.Blend,
        SoftnessDistance = settings.SoftnessDistance, VelocityStretch = settings.VelocityStretch, MaxStretch = settings.MaxStretch,
        WindInfluence = settings.WindInfluence, GlobalWind = settings.GlobalWind, LayerMask = node.LayerMask,
    };

    /// <summary>Moves, turns and enables each emitter as its node now stands. Call once a frame, after the scripts.</summary>
    public void Follow()
    {
        foreach (var (node, emitter, direction, fanAxis) in _items)
        {
            emitter.Position = node.WorldMatrix.Translation;
            var transformed = Vector3.TransformNormal(direction, node.WorldMatrix);
            if (transformed.LengthSquared() > 1e-8f) emitter.Direction = transformed;
            emitter.FanAxis = Vector3.TransformNormal(fanAxis, node.WorldMatrix);
            emitter.Enabled = node.VisibleInHierarchy;
            emitter.LayerMask = node.LayerMask;
        }
    }

    /// <summary>Takes the emitters of <paramref name="nodes"/> out of <paramref name="scene"/>.</summary>
    public void Remove(Scene scene, IReadOnlySet<Node> nodes) => _items.RemoveAll(item =>
    {
        if (!nodes.Contains(item.Node)) return false;
        scene.Emitters.Remove(item.Emitter);
        return true;
    });

    /// <summary>Takes the emitters out of <paramref name="scene"/>.</summary>
    public void Remove(Scene scene)
    {
        foreach (var (_, emitter, _, _) in _items) scene.Emitters.Remove(emitter);
        _items.Clear();
    }
}
