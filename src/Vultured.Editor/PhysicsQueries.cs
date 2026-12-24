using System.Numerics;
using Vultured.Physics;

namespace Vultured.Editor;

internal enum PhysicsQueryKind { Ray, SphereCast, CapsuleCast, BoxCast, OverlapSphere, OverlapCapsule, OverlapBox, Closest }

internal sealed record PhysicsQuery
{
    public PhysicsQueryKind Kind { get; init; }
    public Vector3 Origin { get; init; } = new(0, 5, 0);
    public Vector3 End { get; init; } = new(0, 6, 0);
    public Vector3 Direction { get; init; } = -Vector3.UnitY;
    public float Radius { get; init; } = 0.5f;
    public Vector3 HalfExtents { get; init; } = new(0.5f);
    public Quaternion Rotation { get; init; } = Quaternion.Identity;
    public float MaxDistance { get; init; } = 100;
    public uint LayerMask { get; init; } = PhysicsLayers.All;
    public bool IncludeTriggers { get; init; }
    public Guid? Ignore { get; init; }
    public Guid? Target { get; init; }
}

internal sealed class PhysicsQueries(ProjectAssets assets)
{
    public object Run(Scene scene, PhysicsQuery query)
    {
        Check(query);
        scene.ResolveTileset ??= assets.ReadTileset;
        using var world = new PhysicsWorld { Surfaces = new() { Resolve = assets.ReadSurfaceType } };
        var geometry = new SceneRays(assets);
        if (scene.Landscape is { Collision: true } landscape)
            world.CreateHeightfield(new LandscapeEditing(assets).Field(landscape)).Tag = "Terrain";
        foreach (var node in SceneEditing.Traverse(scene.Root))
        {
            ComponentEditing.Find("body").Validate(node, assets);
            if (node.Components?.Body is { } body) PhysicsAuthoring.CreateBody(world, node, body, geometry.MeshFor);
            else if (node.Components?.Path is { Collision: true }) PhysicsAuthoring.CreatePath(world, node, geometry.MeshFor);
            if (node.Components?.Tilemap is not null) new TilemapBodies(node).Sync(scene, () => world);
        }
        var filter = new QueryFilter
        {
            LayerMask = query.LayerMask, IncludeTriggers = query.IncludeTriggers,
            Ignore = query.Ignore is { } ignored ? Body(ignored) : null,
        };
        var swept = new List<RaycastHit>();
        var overlaps = new List<PhysicsBody>();
        var touched = new List<PhysicsCollider>();
        var rotation = Quaternion.Normalize(query.Rotation);
        switch (query.Kind)
        {
            case PhysicsQueryKind.Ray: world.RaycastAll(new Ray(query.Origin, query.Direction), query.MaxDistance, swept, filter); break;
            case PhysicsQueryKind.SphereCast: world.SphereCastAll(query.Origin, query.Radius, query.Direction, query.MaxDistance, swept, filter); break;
            case PhysicsQueryKind.CapsuleCast: world.CapsuleCastAll(query.Origin, query.End, query.Radius, query.Direction, query.MaxDistance, swept, filter); break;
            case PhysicsQueryKind.BoxCast: world.BoxCastAll(query.Origin, query.HalfExtents, rotation, query.Direction, query.MaxDistance, swept, filter); break;
            case PhysicsQueryKind.OverlapSphere: world.OverlapSphere(query.Origin, query.Radius, overlaps, filter); world.OverlapSphereColliders(query.Origin, query.Radius, touched, filter); break;
            case PhysicsQueryKind.OverlapCapsule: world.OverlapCapsule(query.Origin, query.End, query.Radius, overlaps, filter); world.OverlapCapsuleColliders(query.Origin, query.End, query.Radius, touched, filter); break;
            case PhysicsQueryKind.OverlapBox: world.OverlapBox(query.Origin, query.HalfExtents, rotation, overlaps, filter); world.OverlapBoxColliders(query.Origin, query.HalfExtents, rotation, touched, filter); break;
            case PhysicsQueryKind.Closest:
            {
                var target = Body(query.Target ?? throw new ArgumentException("Closest needs a target body ID."));
                return world.ClosestPoint(target, query.Origin, out var point, out var distance)
                    ? new { body = Describe(target), point = SceneEditing.Components(point), distance } : new { body = Describe(target) };
            }
        }
        return new
        {
            hits = swept.Select(hit => new { body = Describe(hit.Body), hit.Distance,
                point = SceneEditing.Components(hit.Point), normal = SceneEditing.Components(hit.Normal), surface = hit.Surface?.Key, collider = hit.ColliderName }).ToArray(),
            overlaps = overlaps.Select(Describe).ToArray(),
            colliders = touched.Select(collider => new { nodeId = collider.Node?.Id, name = collider.Name, index = collider.Part }).ToArray(),
        };

        PhysicsBody Body(Guid id) => world.Bodies.FirstOrDefault(body => body.Tag is Node node && node.Id == id)
            ?? throw new ArgumentException($"No collider for node '{id}'.");

        static object Describe(PhysicsBody body) => new
        {
            nodeId = (body.Tag as Node)?.Id, name = (body.Tag as Node)?.Name ?? body.Tag as string,
            body.Layer, body.IsTrigger,
        };
    }

    private static void Check(PhysicsQuery query)
    {
        if (!Enum.IsDefined(query.Kind)
            || !Finite(query.Origin) || !Finite(query.End) || !Finite(query.Direction) || !Finite(query.HalfExtents)
            || !float.IsFinite(query.MaxDistance) || query.MaxDistance <= 0
            || !float.IsFinite(query.Radius) || query.Radius <= 0
            || query.HalfExtents.X <= 0 || query.HalfExtents.Y <= 0 || query.HalfExtents.Z <= 0)
            throw new ArgumentException("The query needs finite points and positive distances and extents.");
        if (!float.IsFinite(query.Rotation.LengthSquared()) || query.Rotation.LengthSquared() < 1e-8f)
            throw new ArgumentException("The box rotation needs a finite, nonzero quaternion.");
        if (query.Kind is PhysicsQueryKind.Ray or PhysicsQueryKind.SphereCast or PhysicsQueryKind.BoxCast or PhysicsQueryKind.CapsuleCast
            && (!float.IsFinite(query.Direction.LengthSquared()) || query.Direction.LengthSquared() < 1e-8f))
            throw new ArgumentException("A cast needs a finite, nonzero direction.");

        static bool Finite(Vector3 vector) => float.IsFinite(vector.X) && float.IsFinite(vector.Y) && float.IsFinite(vector.Z);
    }
}
