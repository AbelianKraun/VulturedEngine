using System.Numerics;
using Vultured.Physics;
using Vultured.Physics.Soft;

namespace Vultured;

public sealed partial class SceneRuntime
{
    private readonly Dictionary<Node, (SoftObject Body, SoftMesh Mesh, SurfaceSimulation Surface)> _deformables = [];
    private readonly Dictionary<Node, double> _nextRipple = [];
    private readonly BodySplashes _splashes = new();
    private readonly List<WaterBody> _water = [];
    private SoftWorld? _soft;
    private bool _softLinked;

    private SoftWorld GetSoftWorld()
    {
        if (_soft is not null) return _soft;
        _softLinked = _physics is not null;
        return _soft = new SoftWorld(_physics, new SoftWorldOptions { GroundHeight = _softLinked ? null : 0 }) { Air = _scene.Wind };
    }

    private void AddSimulation(Node node)
    {
        if (node.Components is { Cloth: not null, SoftBody: not null })
            throw new ArgumentException($"Node '{node.Name}' can have one cloth or soft body surface.");
        if (node.Components?.Cloth is { } cloth) AddDeformable(node, cloth.Create(node), cloth.Color);
        else if (node.Components?.SoftBody is { } softBody) AddDeformable(node, softBody.Create(node), softBody.Color);
    }

    /// <summary>Draws <paramref name="body"/> through the node's Mesh Renderer, adding an empty one when the node has none.</summary>
    private void AddDeformable(Node node, SoftObject body, System.Numerics.Vector4 color)
    {
        if (_deformables.ContainsKey(node))
            throw new InvalidOperationException($"Node '{node.Name}' already has a simulated surface.");
        var renderer = node.MeshRenderer ?? node.AddMeshRenderer();
        var fallback = renderer.Material is null ? _services.NewMaterial(color) : null;
        var mesh = new SoftMesh(_application.Device, body);
        try
        {
            GetSoftWorld().Add(body);
            var surface = new SurfaceSimulation(body is Cloth ? SimulatedSurface.Cloth : SimulatedSurface.SoftBody, mesh.Mesh, fallback);
            _deformables.Add(node, (body, mesh, surface));
            renderer.Simulation = surface;
        }
        catch
        {
            _soft?.Remove(body);
            mesh.Dispose();
            fallback?.Dispose();
            throw;
        }
    }

    private bool RemoveDeformable(Node node)
    {
        if (!_deformables.Remove(node, out var item)) return false;
        _soft?.Remove(item.Body);
        if (node.MeshRenderer is { } renderer) renderer.Simulation = null;
        item.Mesh.Dispose();
        item.Surface.Fallback?.Dispose();
        return true;
    }

    private void UpdateSimulation(Time time)
    {
        if (_soft is not null)
        {
            foreach (var (node, item) in _deformables)
                if (item.Body is Cloth cloth) cloth.LayerMask = node.LayerMask;
            if (!_softLinked) _soft.Advance(time.Delta);
            foreach (var (node, (body, mesh, surface)) in _deformables)
            {
                var simulated = body.World == _soft;
                if (node.MeshRenderer is { } renderer) renderer.Simulation = simulated ? surface : surface with { WorldMesh = null };
                if (simulated) mesh.Update(_soft.Alpha);
            }
        }
        _water.Clear();
        CollectWater(_scene.Root);
        if (_water.Count == 0)
        {
            _splashes.Clear();
            return;
        }
        EmitRipples(_scene.Root, time);
        if (_physics is not null) _splashes.Update(_bodies, WaterAt);
    }

    private void CollectWater(Node node)
    {
        if (!node.Visible) return;
        if (node.Runtime.Water is { } water) _water.Add(water);
        foreach (var child in node.Children) CollectWater(child);
    }

    // Of the visible water covering the XZ of the point, the one whose surface is nearest its height.
    private WaterBody? WaterAt(Vector3 position, out float height)
    {
        WaterBody? best = null;
        height = float.NaN;
        foreach (var water in _water)
            if (water.GetHeight(position.X, position.Z) is var surface && !float.IsNaN(surface)
                && (best is null || MathF.Abs(surface - position.Y) < MathF.Abs(height - position.Y)))
                (best, height) = (water, surface);
        return best;
    }

    // The water a body whose lowest point is here floats in: the lowest surface above it, so a crate deep in a mountain lake
    // is not on the sea, or the highest one below it.
    private WaterBody? WaterOver(Vector3 position, out float height)
    {
        WaterBody? best = null;
        height = float.NaN;
        foreach (var water in _water)
        {
            var surface = water.GetHeight(position.X, position.Z);
            if (float.IsNaN(surface)) continue;
            var above = surface > position.Y;
            if (best is null || (above != height > position.Y ? above : above == surface < height)) (best, height) = (water, surface);
        }
        return best;
    }

    // Ripple components drop a ring every interval on their water: the referenced node's, or the water under them.
    private void EmitRipples(Node node, Time time)
    {
        if (!node.Visible) return;
        if (node.Components?.Ripple is { } ripple && time.Total >= _nextRipple.GetValueOrDefault(node))
        {
            var position = node.WorldMatrix.Translation;
            var water = ripple.WaterNode is { } id ? FindWater(id) : WaterAt(position, out _);
            if (water is not null && ripple.Radius > 0 && float.IsFinite(ripple.Strength))
                water.Splash(position, ripple.Radius, ripple.Strength);
            _nextRipple[node] = time.Total + Math.Max(ripple.Interval, 0.05f);
        }
        foreach (var child in node.Children) EmitRipples(child, time);
    }

    private WaterBody? FindWater(string id) =>
        Guid.TryParse(id, out var guid) ? Scene.AuthoredNodes(_scene.Root).FirstOrDefault(node => node.Id == guid)?.Runtime.Water : null;

    /// <summary>
    /// The ground under a foot: the nearer of what physics holds and the drawn terrain, which may have no collider. A scene
    /// without bodies has no physics world, and asking must not make one.
    /// </summary>
    private bool ProbeGround(Vector3 origin, float distance, uint layers, Node self, out Vector3 point, out Vector3 normal)
    {
        (point, normal) = (origin with { Y = float.NegativeInfinity }, Vector3.UnitY);
        var ray = new Ray(origin, -Vector3.UnitY);
        if (_groundFilter.LayerMask != layers) _groundFilter = new() { LayerMask = layers };
        if (_physics?.Raycast(ray, distance, out var hit, _groundFilter) == true)
        {
            // Rarely a wall the foot swings into or the character's own body, such as something in its hand, is in the way:
            // look past all of it.
            if (!IsGround(hit, self))
            {
                hit = default;
                _physics.RaycastAll(ray, distance, _groundHits, _groundFilter);
                foreach (var item in _groundHits)
                {
                    if (!IsGround(item, self)) continue;
                    hit = item;
                    break;
                }
            }
            if (hit.Body is not null) (point, normal) = (hit.Point, hit.Normal);
        }
        if (_application?.Renderer.Terrain is { } terrain && terrain.Heightfield.FindBelow(origin, distance, out var land, out var slope) && land.Y > point.Y)
            (point, normal) = (land, slope);
        return float.IsFinite(point.Y);

        // A ray that starts inside a collider hits it at once, wherever its top is.
        static bool IsGround(in RaycastHit item, Node self) =>
            item.Distance > 0 && !(item.Body.Owner is { } node && ConstrainedPose.IsWithin(node, self));
    }

    /// <summary>
    /// How far a third-person camera can back away from its pivot: up to the first body that is not the target's own.
    /// Like <see cref="ProbeGround"/> it asks only a physics world that exists.
    /// </summary>
    private float CameraRoom(Vector3 origin, Vector3 direction, float distance, float radius, uint layers, Node? target)
    {
        if (_roomFilter.LayerMask != layers) _roomFilter = new() { LayerMask = layers };
        if (_physics?.SphereCast(origin, radius, direction, distance, out var hit, _roomFilter) != true) return distance;
        if (!IsTarget(hit)) return hit.Distance;
        _physics.SphereCastAll(origin, radius, direction, distance, _roomHits, _roomFilter);
        foreach (var item in _roomHits)
            if (!IsTarget(item)) distance = MathF.Min(distance, item.Distance);
        return distance;

        bool IsTarget(in RaycastHit item) => target is not null && item.Body.Owner is { } node && ConstrainedPose.IsWithin(node, target);
    }

    private QueryFilter _roomFilter = QueryFilter.Default;
    private readonly List<RaycastHit> _roomHits = [];

    private QueryFilter _groundFilter = QueryFilter.Default;
    private readonly List<RaycastHit> _groundHits = [];

    private void DisposeSimulation()
    {
        foreach (var node in _deformables.Keys.ToArray()) RemoveDeformable(node);
        _soft?.Dispose();
    }
}
