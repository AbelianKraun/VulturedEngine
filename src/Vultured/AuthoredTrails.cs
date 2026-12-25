using Vultured.Animation;
using Vultured.Splines;

namespace Vultured;

/// <summary>
/// The trails of a scene's Trail components (<see cref="TrailSettings"/>), for SceneRuntime and the web player alike. Each
/// is created when the scene starts and added to <see cref="Scene.Trails"/>; every frame it follows its node's position
/// while the node is shown and forgets its samples while it is hidden.
/// </summary>
internal sealed class AuthoredTrails
{
    private readonly List<(Node Node, TrailEmitter Trail)> _items = [];

    public int Count => _items.Count;

    /// <summary>Creates the trail of <paramref name="node"/>'s component, with <paramref name="texture"/> resolved from its key, and adds it to the scene.</summary>
    public TrailEmitter Add(Scene scene, Node node, TrailSettings settings, Texture? texture)
    {
        var trail = Create(settings, texture);
        if (node.VisibleInHierarchy) trail.Update(0, node.WorldMatrix.Translation);
        scene.Trails.Add(trail);
        _items.Add((node, trail));
        return trail;
    }

    /// <summary>The trail that runs for the node's component, or null.</summary>
    public TrailEmitter? Find(Node node) => _items.Find(item => item.Node == node).Trail;

    /// <summary>A trail with <paramref name="settings"/>, in no scene yet.</summary>
    internal static TrailEmitter Create(TrailSettings settings, Texture? texture) => new()
    {
        MinDistance = settings.MinDistance, MaxAge = settings.MaxAge, MaxPoints = settings.MaxPoints,
        MaxLength = settings.MaxLength, Width = settings.Width,
        WidthCurve = settings.WidthKeys is { Length: > 0 } keys ? new AnimationCurve(keys) : null,
        Color = new ColorGradient(settings.StartColor, settings.EndColor),
        Orientation = settings.Orientation, Up = settings.Up, MetersPerV = settings.MetersPerV,
        CornerSubdivisions = settings.CornerSubdivisions, CornerAngle = settings.CornerAngle,
        Blend = settings.Blend, SoftnessDistance = settings.SoftnessDistance, Texture = texture,
    };

    /// <summary>Ages each trail by <paramref name="deltaSeconds"/> and moves its live end to its node. Call once a frame, after the scripts.</summary>
    public void Follow(float deltaSeconds)
    {
        foreach (var (node, trail) in _items)
        {
            if (node.VisibleInHierarchy) trail.Update(deltaSeconds, node.WorldMatrix.Translation);
            else if (trail.SampleCount > 0) trail.Clear();
        }
    }

    /// <summary>Takes the trails of <paramref name="nodes"/> out of <paramref name="scene"/>.</summary>
    public void Remove(Scene scene, IReadOnlySet<Node> nodes) => _items.RemoveAll(item =>
    {
        if (!nodes.Contains(item.Node)) return false;
        scene.Trails.Remove(item.Trail);
        return true;
    });

    /// <summary>Takes the trails out of <paramref name="scene"/>.</summary>
    public void Remove(Scene scene)
    {
        foreach (var (_, trail) in _items) scene.Trails.Remove(trail);
        _items.Clear();
    }
}
