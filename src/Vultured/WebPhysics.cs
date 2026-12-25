using System.Numerics;
using Vultured.Physics;

namespace Vultured;

/// <summary>
/// Hit on a scene-authored collider or the terrain in the browser's CPU query backend. The terrain has no node of its own:
/// its hits name the root of its scene.
/// </summary>
public readonly record struct WebRaycastHit(Node Node, Vector3 Point, Vector3 Normal, float Distance, Vector2? UV)
{
    /// <summary>What was hit is made of, as on desktop, or null.</summary>
    public SurfaceType? Surface { get; init; }

    /// <summary>The name of the shape that was hit, for a body with several: that of its settings, or of the node that holds them.</summary>
    public string? ColliderName { get; init; }
}

/// <summary>
/// Geometry queries over authored bodies with all their shapes, independent of the rigid body simulation. A mesh shape
/// takes the triangles its node draws when a query first meets it and keeps them, as the desktop cooks a collider once,
/// until <see cref="RebuildMeshCollider"/> takes them again.
/// </summary>
/// <param name="mesh">The mesh data of a Mesh Renderer key, for nodes that have no runtime mesh.</param>
public sealed class WebPhysics(Func<IEnumerable<Scene>> scenes, Func<string, MeshData?>? mesh = null)
{
    /// <summary>The meshes that a node's shapes took: what it draws, and that split into hulls in each way its shapes ask for.</summary>
    private sealed record Cooked(MeshData Drawn)
    {
        public Dictionary<ConvexDecompositionSettings, MeshData> Pieces { get; } = [];
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Node, Cooked> _colliders = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, ShapeList> _shapes = new();

    private sealed class ShapeList
    {
        public long Edits { get; set; } = -1;
        public List<(Node Body, CompoundShapes.Part Part, int Layer)> Shapes { get; } = [];
    }

    /// <summary>Splits a mesh into hulls, or finds the ones the build has.</summary>
    internal Func<MeshData, ConvexDecompositionSettings?, IReadOnlyList<MeshData>> Decompose { get; init; } = ConvexDecomposition.Cached;

    /// <param name="Root">The root of the terrain's scene.</param>
    /// <param name="SurfaceAt">The surface type a world X and Z names, or null.</param>
    internal sealed record Ground(Node Root, Heightfield Field, Func<float, float, string?> SurfaceAt);

    /// <summary>The terrain that collides, or null without one.</summary>
    internal Func<Ground?>? Terrain { get; init; }

    internal bool IsTerrain(Node node) => Terrain?.Invoke() is { } terrain && terrain.Root == node;

    /// <summary>The terrain, which lies on layer 0, if a query with this mask meets it.</summary>
    private Ground? GroundFor(uint layers, Node? ignore) =>
        (layers & 1) != 0 && Terrain?.Invoke() is { } ground && ground.Root != ignore ? ground : null;

    /// <summary>The surface types that bodies and tiles name.</summary>
    internal SurfaceTypes Surfaces { get; } = new();

    /// <summary>Takes the triangles <paramref name="node"/> draws now as its mesh collider; false when it draws no CPU mesh.</summary>
    internal bool RebuildMeshCollider(Node node)
    {
        _colliders.Remove(node);
        return Cook(node) is not null;
    }

    /// <summary>Whether a node belongs to one of the scenes.</summary>
    internal bool Holds(Node node)
    {
        while (node.Parent is { } parent) node = parent;
        return scenes().Any(scene => scene.Root == node);
    }

    /// <summary>The force zones of the scenes, as they were when each last updated its emitters.</summary>
    internal IReadOnlyList<ForceZone> Zones
    {
        get
        {
            var all = scenes().Select(scene => scene.ForceZones.Items).Where(items => items.Count > 0).ToArray();
            return all.Length switch { 0 => [], 1 => all[0], _ => [.. all.SelectMany(items => items)] };
        }
    }

    /// <summary>Whether a static or kinematic collider stands between two points.</summary>
    internal bool Covered(Vector3 from, Vector3 to)
    {
        var way = to - from;
        var length = way.Length();
        if (length < 1e-4f) return false;
        var ray = new Ray(from, way / length);
        // A dynamic body gives no cover: look for what stands behind it.
        for (var travelled = 0f; travelled < length - 1e-3f;)
        {
            if (Raycast(new(ray.GetPoint(travelled), ray.Direction), length - 1e-3f - travelled) is not { } hit) return false;
            if (hit.Node.Components?.Body?.Motion != BodyMotion.Dynamic) return true;
            travelled += hit.Distance + 0.01f;
        }
        return false;
    }

    /// <summary>Drops the collider kept for a node that left its scene; a pooled node takes a new one when it returns.</summary>
    internal void Forget(Node node) => _colliders.Remove(node);

    /// <summary>The triangles of a mesh shape: of convex pieces, those of all its hulls.</summary>
    private MeshData? ColliderMesh(Node node, ColliderSettings shape)
    {
        if (node.Runtime.Breakable?.Rest is { } rest) return rest.Hulls();
        if (Cook(node) is not { } cooked) return null;
        if (shape.Shape != BodyShape.ConvexPieces) return cooked.Drawn;
        var settings = shape.Decomposition ?? new();
        if (cooked.Pieces.TryGetValue(settings, out var pieces)) return pieces;
        pieces = new();
        foreach (var hull in Decompose(cooked.Drawn, settings))
        {
            var first = (uint)pieces.Vertices.Count;
            pieces.Vertices.AddRange(hull.Vertices);
            foreach (var index in hull.Indices) pieces.Indices.Add(first + index);
        }
        return cooked.Pieces[settings] = pieces;
    }

    /// <summary>The triangles the node drew when a query first met it: a copy of an editable mesh, so later edits wait for a rebuild.</summary>
    private Cooked? Cook(Node node)
    {
        if (_colliders.TryGetValue(node, out var cooked)) return cooked;
        var drawn = node.MeshRenderer?.Mesh;
        var source = drawn?.Source ?? (node.Components?.MeshRenderer?.Mesh is { } key ? mesh?.Invoke(key) : null);
        if (source is null) return null;
        if (drawn is { IsEditable: true })
        {
            var copy = new MeshData();
            copy.Vertices.AddRange(source.Vertices);
            copy.Indices.AddRange(source.Indices);
            source = copy;
        }
        cooked = new(source);
        _colliders.AddOrUpdate(node, cooked);
        return cooked;
    }

    /// <summary>What a node collides with: the hulls of the pieces that are left once a Breakable is broken.</summary>
    private static IEnumerable<CompoundShapes.Part> Shapes(Node node) => node.Runtime.Breakable?.Rest is not { } rest ? CompoundShapes.Of(node)
        : rest.Pieces.Count == 0 ? [] : [new(node, -1, new() { Shape = BodyShape.ConvexPieces, Surface = node.Components?.Body?.Surface }, Matrix4x4.Identity)];

    private static bool IsMesh(ColliderSettings shape) => shape.Shape is BodyShape.ConvexMesh or BodyShape.TriangleMesh or BodyShape.ConvexPieces;

    public WebRaycastHit? Raycast(Ray ray, float maxDistance = float.PositiveInfinity,
        uint layers = uint.MaxValue, bool includeTriggers = false, Node? ignore = null) =>
        Raycast(ray, maxDistance, layers, includeTriggers, ignore, within: null);

    /// <summary>The floor under a character's feet, where a one-way platform counts only from above.</summary>
    internal WebRaycastHit? ProbeFloor(Vector3 origin, float distance, Node self) =>
        Raycast(new Ray(origin, -Vector3.UnitY), distance, uint.MaxValue, includeTriggers: false, ignore: self, within: null, feet: true);

    /// <summary>What lies under a point, past the colliders of <paramref name="self"/>.</summary>
    internal SurfaceHit? ProbeSurface(Vector3 origin, float distance, Node self) =>
        Raycast(new Ray(origin, -Vector3.UnitY), distance, uint.MaxValue, includeTriggers: false, ignore: null, within: self) is { } hit ? (SurfaceHit)hit : null;

    /// <summary>The ground under a foot, for <see cref="FootPlacement"/>.</summary>
    internal bool ProbeGround(Vector3 origin, float distance, uint layers, Node self, out Vector3 point, out Vector3 normal)
    {
        var hit = Raycast(new Ray(origin, -Vector3.UnitY), distance, layers, includeTriggers: false, ignore: null, within: self);
        (point, normal) = hit is { } ground ? (ground.Point, ground.Normal) : default;
        return hit is not null;
    }

    /// <summary>
    /// How far a third-person camera can back away from its pivot, as the desktop's sphere sweep tells: here five rays, one
    /// through the middle and four along the sides of the sphere. Colliders under <paramref name="target"/> do not count,
    /// and neither do those a ray starts in.
    /// </summary>
    internal float CameraRoom(Vector3 origin, Vector3 direction, float distance, float radius, uint layers, Node? target)
    {
        var side = Vector3.Normalize(Vector3.Cross(direction, MathF.Abs(direction.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX)) * radius;
        var up = Vector3.Cross(side, direction);
        var room = distance;
        if (Hit(Vector3.Zero, distance + radius) is { } middle) room = MathF.Min(room, MathF.Max(0, middle - radius));
        foreach (var edge in new[] { side, -side, up, -up })
            if (Hit(edge, room) is { } graze) room = MathF.Min(room, graze);
        return room;

        float? Hit(Vector3 offset, float reach) =>
            Raycast(new Ray(origin + offset, direction), reach, layers, includeTriggers: false, ignore: null, within: target ?? _nothing)?.Distance;
    }

    private static readonly Node _nothing = new();

    /// <summary>Whether a collider stands between the listener and a sound, other than the sound's own and those around the listener.</summary>
    internal bool BlocksSound(Vector3 listener, Vector3 source, uint layers, Node? owner)
    {
        var way = source - listener;
        return Raycast(new(listener, way), way.Length(), layers, includeTriggers: false, ignore: null, within: owner ?? _nothing) is not null;
    }

    /// <param name="within">Set for a ground probe: colliders under this node are ignored too, and so are the ones the ray starts in.</param>
    private WebRaycastHit? Raycast(Ray ray, float maxDistance, uint layers, bool includeTriggers, Node? ignore, Node? within, bool feet = false)
    {
        if (!float.IsFinite(ray.Direction.LengthSquared()) || ray.Direction.LengthSquared() <= 0 ||
            !float.IsFinite(ray.Origin.LengthSquared()) || !(maxDistance >= 0)) return null;
        ray = Ray.Create(ray.Origin, ray.Direction);
        WebRaycastHit? best = null;
        foreach (var (node, part, world, inverse) in Colliders(layers, includeTriggers, ignore))
        {
            var body = part.Settings;
            if (within is not null && ConstrainedPose.IsWithin(node, within)) continue;
            var local = ray.Transform(inverse);
            float distance;
            Vector3 normal;
            Vector2? uv = null;
            if (IsMesh(body))
            {
                if (ColliderMesh(part.Node, body) is not { } data || !HitMesh(local, data, maxDistance, out distance, out normal, out uv)) continue;
                if (body.Shape == BodyShape.ConvexPieces) uv = null;
            }
            else if (!HitPrimitive(local, body, out distance, out normal)) continue;
            if (distance > maxDistance || within is not null && distance <= 0) continue;

            normal = Vector3.TransformNormal(normal, Matrix4x4.Transpose(inverse));
            normal = normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : -ray.Direction;
            if (Vector3.Dot(normal, ray.Direction) > 0) normal = -normal;
            maxDistance = distance;
            best = new(node, ray.GetPoint(distance), normal, distance, uv) { Surface = Surfaces.Get(body.Surface), ColliderName = part.Name };
        }
        foreach (var (node, tiles, _, inverse) in Tilemaps(layers, ignore))
        {
            if (within is not null && ConstrainedPose.IsWithin(node, within)) continue;
            if (!tiles.Raycast(ray.Transform(inverse), maxDistance, feet, out var distance, out var normal, out var surface) || within is not null && distance <= 0) continue;
            normal = Vector3.TransformNormal(normal, Matrix4x4.Transpose(inverse));
            normal = normal.LengthSquared() > 0 ? Vector3.Normalize(normal) : -ray.Direction;
            maxDistance = distance;
            best = new(node, ray.GetPoint(distance), normal, distance, null) { Surface = Surfaces.Get(surface) };
        }
        if (GroundFor(layers, ignore) is { } ground
            && ground.Field.Raycast(ray.Origin, ray.Direction, maxDistance, out var reached) && (within is null || reached > 0))
        {
            var point = ray.GetPoint(reached);
            best = new(ground.Root, point, ground.Field.GetNormal(point.X, point.Z), reached, null) { Surface = Surfaces.Get(ground.SurfaceAt(point.X, point.Z)) };
        }
        return best;
    }

    /// <summary>Tests a world-space sphere against the collider surfaces and solid primitives.</summary>
    public IReadOnlyList<Node> OverlapSphere(Vector3 center, float radius, uint layers = uint.MaxValue,
        bool includeTriggers = false, Node? ignore = null) => OverlapSphere(center, radius, layers, includeTriggers, ignore, oneWay: true);

    /// <summary>What stops the sphere of a character: the terrain too, and one-way platforms of tilemaps never.</summary>
    internal IReadOnlyList<Node> Solids(Vector3 center, float radius, Node self)
    {
        var solids = OverlapSphere(center, radius, uint.MaxValue, includeTriggers: false, self, oneWay: false);
        return GroundFor(uint.MaxValue, self) is { } ground && ground.Field.ClosestPoint(center, radius) is not null
            ? [.. solids, ground.Root] : solids;
    }

    private IReadOnlyList<Node> OverlapSphere(Vector3 center, float radius, uint layers, bool includeTriggers, Node? ignore, bool oneWay)
    {
        if (!float.IsFinite(radius) || radius < 0) return [];
        var hits = new List<Node>();
        foreach (var (node, _) in ShapesAt(center, radius, layers, includeTriggers, ignore))
            if (!hits.Contains(node)) hits.Add(node);
        foreach (var (node, tiles, world, inverse) in Tilemaps(layers, ignore))
            if (ClosestTile(tiles, world, inverse, center, radius, oneWay) is { } point && Vector3.DistanceSquared(point, center) <= radius * radius)
                hits.Add(node);
        return hits;
    }

    /// <summary>Every shape that touches the sphere, for bodies with several: the node of the body and the name of the shape.</summary>
    public IReadOnlyList<(Node Node, string? ColliderName)> OverlapSphereColliders(Vector3 center, float radius, uint layers = uint.MaxValue,
        bool includeTriggers = false, Node? ignore = null) =>
        !float.IsFinite(radius) || radius < 0 ? [] : [.. ShapesAt(center, radius, layers, includeTriggers, ignore).Select(hit => (hit.Body, hit.Part.Name))];

    /// <summary>The bodies with a trigger shape that touches the sphere.</summary>
    internal IEnumerable<Node> TriggersAt(Vector3 center, float radius, Node? ignore) =>
        ShapesAt(center, radius, uint.MaxValue, triggers: true, ignore).Where(hit => hit.Part.Settings.IsTrigger).Select(hit => hit.Body);

    /// <summary>Whether a node still has what can stop a character.</summary>
    internal bool IsSolid(Node node) => IsTerrain(node) || node.Components is { Tilemap.Enabled: true }
        || node.Components?.Body is not null && Shapes(node).Any(part => part.Settings is { Enabled: true, IsTrigger: false });

    private IEnumerable<(Node Body, CompoundShapes.Part Part)> ShapesAt(Vector3 center, float radius, uint layers, bool triggers, Node? ignore)
    {
        foreach (var (node, part, world, inverse) in Colliders(layers, triggers, ignore))
        {
            var body = part.Settings;
            if (IsMesh(body))
            {
                if (ColliderMesh(part.Node, body) is { } data && OverlapsMesh(data, world, center, radius)) yield return (node, part);
                continue;
            }
            var p = Vector3.Transform(center, inverse);
            // Bound the ellipsoid produced by nonuniform or sheared transforms.
            var inverseAxes = Matrix4x4.Transpose(inverse);
            var x = Vector3.TransformNormal(Vector3.UnitX, inverseAxes);
            var y = Vector3.TransformNormal(Vector3.UnitY, inverseAxes);
            var z = Vector3.TransformNormal(Vector3.UnitZ, inverseAxes);
            var xy = MathF.Abs(Vector3.Dot(x, y));
            var xz = MathF.Abs(Vector3.Dot(x, z));
            var yz = MathF.Abs(Vector3.Dot(y, z));
            var maxSquared = MathF.Max(x.LengthSquared() + xy + xz,
                MathF.Max(y.LengthSquared() + xy + yz, z.LengthSquared() + xz + yz));
            var localRadius = radius * MathF.Sqrt(maxSquared);
            if (body.Shape == BodyShape.Box)
            {
                var half = Vector3.Abs(body.BoxSize) * 0.5f;
                var closest = Vector3.Clamp(p, -half, half);
                // Without shear the box stays a box in the world, and its closest point is the clamped local one. A flat
                // scaled slab, such as a low ceiling, then blocks only what touches it.
                if (xy + xz + yz < 1e-4f * maxSquared
                        ? Vector3.DistanceSquared(Vector3.Transform(closest, world), center) <= radius * radius
                        : Vector3.DistanceSquared(p, closest) <= localRadius * localRadius)
                    yield return (node, part);
            }
            else
            {
                var half = body.Shape == BodyShape.Capsule ? CapsuleHalf(body) : 0;
                var closest = new Vector3(0, Math.Clamp(p.Y, -half, half), 0);
                var sum = localRadius + body.Radius;
                if (Vector3.DistanceSquared(p, closest) <= sum * sum) yield return (node, part);
            }
        }
    }

    private static Vector3? ClosestTile(TilemapQueries tiles, in Matrix4x4 world, in Matrix4x4 inverse, Vector3 center, float radius, bool oneWay)
    {
        // The sphere's half-width along the map's axes.
        var reach = new Vector2(new Vector3(inverse.M11, inverse.M21, inverse.M31).Length(), new Vector3(inverse.M12, inverse.M22, inverse.M32).Length()) * radius;
        return tiles.Closest(Vector3.Transform(center, inverse), reach, oneWay) is { } local ? Vector3.Transform(local, world) : null;
    }

    private IEnumerable<(Node, TilemapQueries, Matrix4x4, Matrix4x4)> Tilemaps(uint layers, Node? ignore)
    {
        foreach (var scene in scenes())
        foreach (var node in Nodes(scene.Root))
        {
            if (node == ignore || node.Components?.Tilemap is not { Enabled: true } settings || (layers & (1u << settings.CollisionLayer)) == 0) continue;
            var tiles = node.Runtime.Tilemap!.Queries;
            var world = node.WorldMatrix;
            if (tiles.Update(scene) && Matrix4x4.Invert(world, out var inverse)) yield return (node, tiles, world, inverse);
        }
    }

    /// <summary>The point of the solid shapes of <paramref name="node"/> nearest to <paramref name="point"/>, or <paramref name="point"/> itself inside one.</summary>
    /// <param name="reach">How far to look for the tiles of a map.</param>
    /// <param name="shape">The shape it is on; null for a tile.</param>
    internal Vector3 ClosestPoint(Node node, Vector3 point, float reach, out CompoundShapes.Part? shape)
    {
        shape = null;
        if (Terrain?.Invoke() is { } terrain && terrain.Root == node) return terrain.Field.ClosestPoint(point, reach) ?? point;
        if (node.Components is { Body: null, Tilemap: not null })
        {
            var map = node.WorldMatrix;
            return Matrix4x4.Invert(map, out var toMap) && ClosestTile(node.Runtime.Tilemap!.Queries, map, toMap, point, reach, oneWay: true) is { } tile ? tile : point;
        }
        var (best, distance) = (point, float.PositiveInfinity);
        foreach (var part in Shapes(node))
        {
            if (part.Settings is not { Enabled: true, IsTrigger: false } || ClosestPoint(part, point) is not { } candidate) continue;
            if (Vector3.DistanceSquared(candidate, point) is var squared && squared < distance) (best, distance, shape) = (candidate, squared, part);
        }
        return best;
    }

    private Vector3? ClosestPoint(in CompoundShapes.Part part, Vector3 point)
    {
        var body = part.Settings;
        var world = Placed(part);
        if (IsMesh(body))
        {
            if (ColliderMesh(part.Node, body) is not { } data) return null;
            var (best, distance) = (point, float.PositiveInfinity);
            for (var i = 0; i + 2 < data.Indices.Count; i += 3)
            {
                var candidate = Geometry.ClosestPointOnTriangle(point, Corner(i), Corner(i + 1), Corner(i + 2));
                if (Vector3.DistanceSquared(candidate, point) is var squared && squared < distance) (best, distance) = (candidate, squared);
            }
            return best;

            Vector3 Corner(int index) => Vector3.Transform(data.Vertices[(int)data.Indices[index]].Position, world);
        }
        if (!Matrix4x4.Invert(world, out var inverse)) return null;
        var local = Vector3.Transform(point, inverse);
        if (body.Shape == BodyShape.Box)
        {
            var half = Vector3.Abs(body.BoxSize) * 0.5f;
            return Vector3.Transform(Vector3.Clamp(local, -half, half), world);
        }
        var cap = body.Shape == BodyShape.Capsule ? CapsuleHalf(body) : 0;
        var axis = new Vector3(0, Math.Clamp(local.Y, -cap, cap), 0);
        var away = local - axis;
        return away.Length() <= body.Radius ? point : Vector3.Transform(axis + Vector3.Normalize(away) * body.Radius, world);
    }

    private static Matrix4x4 Placed(in CompoundShapes.Part part) =>
        Matrix4x4.CreateFromQuaternion(part.Settings.OffsetRotation) * Matrix4x4.CreateTranslation(part.Settings.Offset) * part.Node.WorldMatrix;

    private IEnumerable<(Node, CompoundShapes.Part, Matrix4x4, Matrix4x4)> Colliders(uint layers, bool triggers, Node? ignore)
    {
        foreach (var scene in scenes())
        {
            var list = _shapes.GetOrCreateValue(scene);
            if (list.Edits != Node.Edits)
            {
                list.Edits = Node.Edits;
                list.Shapes.Clear();
                foreach (var node in Nodes(scene.Root))
                    if (node.Components?.Body is { } body)
                        foreach (var part in Shapes(node))
                            if (part.Settings.Enabled) list.Shapes.Add((node, part, part.Settings.Layer ?? body.Layer));
            }
            // A script that changes a component between two hits makes a new list for the next query.
            foreach (var (node, part, layer) in list.Shapes.ToArray())
            {
                if (node == ignore || !triggers && part.Settings.IsTrigger || layer is < 0 or >= 32 || (layers & (1u << layer)) == 0) continue;
                var world = Placed(part);
                if (Matrix4x4.Invert(world, out var inverse)) yield return (node, part, world, inverse);
            }
        }
    }

    internal static IEnumerable<Node> Nodes(Node node)
    {
        yield return node;
        foreach (var child in node.Children)
            if (!child.Cleared)
                foreach (var descendant in Nodes(child)) yield return descendant;
    }

    private static float CapsuleHalf(ColliderSettings body) => MathF.Max(0, body.Height * 0.5f - body.Radius);

    private static bool HitPrimitive(Ray ray, ColliderSettings body, out float distance, out Vector3 normal)
    {
        distance = 0;
        normal = default;
        if (body.Shape == BodyShape.Box)
        {
            var half = Vector3.Abs(body.BoxSize) * 0.5f;
            if (!ray.Intersects(new Aabb(-half, half), out distance)) return false;
            var point = ray.GetPoint(distance);
            var margins = half - Vector3.Abs(point);
            var axis = margins.X < margins.Y ? 0 : 1;
            if (margins.Z < margins[axis]) axis = 2;
            normal[axis] = point[axis] < 0 ? -1 : 1;
            return true;
        }

        var cap = body.Shape == BodyShape.Capsule ? CapsuleHalf(body) : 0;
        var radius = body.Radius;
        distance = float.PositiveInfinity;
        if (Vector3.DistanceSquared(ray.Origin, new(0, Math.Clamp(ray.Origin.Y, -cap, cap), 0)) <= radius * radius)
        {
            distance = 0;
            return true;
        }
        foreach (var y in cap > 0 ? new[] { -cap, cap } : new[] { 0f })
        {
            var sphere = new BoundingSphere(new(0, y, 0), radius);
            if (!ray.Intersects(sphere, out var sphereDistance) || sphereDistance >= distance) continue;
            distance = sphereDistance;
            normal = ray.GetPoint(distance) - sphere.Center;
        }
        var o = new Vector2(ray.Origin.X, ray.Origin.Z);
        var d = new Vector2(ray.Direction.X, ray.Direction.Z);
        var a = d.LengthSquared();
        var b = Vector2.Dot(o, d);
        var discriminant = b * b - a * (o.LengthSquared() - radius * radius);
        if (cap > 0 && a > 0 && discriminant >= 0)
        {
            var sideDistance = (-b - MathF.Sqrt(discriminant)) / a;
            var point = ray.GetPoint(sideDistance);
            if (sideDistance >= 0 && sideDistance < distance && MathF.Abs(point.Y) <= cap)
            {
                distance = sideDistance;
                normal = new(point.X, 0, point.Z);
            }
        }
        return float.IsFinite(distance);
    }

    private static bool HitMesh(Ray ray, MeshData mesh, float limit, out float distance, out Vector3 normal, out Vector2? uv)
    {
        distance = limit;
        normal = default;
        uv = null;
        for (var i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[(int)mesh.Indices[i]];
            var b = mesh.Vertices[(int)mesh.Indices[i + 1]];
            var c = mesh.Vertices[(int)mesh.Indices[i + 2]];
            if (!ray.Intersects(a.Position, b.Position, c.Position, false, out var t, out var u, out var v) || t > distance) continue;
            distance = t;
            normal = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            uv = (1 - u - v) * a.TexCoord + u * b.TexCoord + v * c.TexCoord;
        }
        return uv.HasValue;
    }

    private static bool OverlapsMesh(MeshData mesh, Matrix4x4 world, Vector3 center, float radius)
    {
        for (var i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            var a = Vector3.Transform(mesh.Vertices[(int)mesh.Indices[i]].Position, world);
            var b = Vector3.Transform(mesh.Vertices[(int)mesh.Indices[i + 1]].Position, world);
            var c = Vector3.Transform(mesh.Vertices[(int)mesh.Indices[i + 2]].Position, world);
            var point = Geometry.ClosestPointOnTriangle(center, a, b, c);
            if (Vector3.DistanceSquared(point, center) <= radius * radius) return true;
        }
        return false;
    }
}

/// <summary>Query-based controller with stepped movement, axis sliding, a ground probe and a crouch height.</summary>
public sealed class WebCharacter(Node node, WebPhysics physics)
{
    private float _verticalSpeed;
    private float? _floor;
    private readonly Dictionary<Node, ContactPoint> _hits = [];
    private readonly CharacterDrift _drift = new();

    internal Node Node => node;

    internal bool IsTerrain(Node other) => physics.IsTerrain(other);

    // A frame can move the character more than once, and several frames can pass between two fixed steps.
    private bool _hitsReported;
    private Vector3 _moved;

    /// <summary>
    /// What stopped or carried the character since the previous fixed step, one contact per node. While nothing moves the
    /// character the same contacts stay, except with what left the scene or lost its body; a teleport ends them all.
    /// </summary>
    internal IReadOnlyDictionary<Node, ContactPoint> ReportHits()
    {
        _hitsReported = true;
        if (node.Transform.Position != _moved) _hits.Clear();
        foreach (var other in _hits.Keys)
            if (!physics.IsSolid(other) || !physics.Holds(other)) _hits.Remove(other);
        return _hits;
    }

    /// <summary>The triggers the capsule overlaps now.</summary>
    internal IEnumerable<Node> Triggers()
    {
        if (node.Components?.Character is not { Radius: > 0, Height: > 0 } settings) return [];
        var top = MathF.Max(settings.Radius, HeightOf(settings) - settings.Radius);
        return Spheres(node.WorldMatrix.Translation, settings.Radius, settings.Radius, top)
            .SelectMany(center => physics.TriggersAt(center, settings.Radius, node)).Distinct();
    }

    public bool Grounded { get; private set; }

    /// <summary>Upward speed in m/s, negative while falling. Zero on the ground.</summary>
    public float VerticalSpeed => _verticalSpeed;

    public bool Crouching { get; private set; }

    /// <summary>The capsule's current total height: the component's, or its crouching height while crouched.</summary>
    public float Height => node.Components?.Character is { } settings ? HeightOf(settings) : 0;

    /// <summary>Drops the vertical speed, for a teleport.</summary>
    public void Halt()
    {
        _verticalSpeed = 0;
        _floor = null;
        Grounded = false;
        _drift.Reset();
    }

    /// <summary>Takes back the fall it had, after <see cref="Halt"/>.</summary>
    internal void Return(float verticalSpeed, bool grounded) => (_verticalSpeed, Grounded) = (verticalSpeed, grounded);

    internal void Push(Vector3 velocityChange) => _drift.Push(velocityChange);

    /// <summary>Knocks the character away from an explosion as the desktop does; false when it is out of reach or covered.</summary>
    internal bool Explode(Vector3 position, float radius, float impulse, bool lineOfSight)
    {
        if (node.Components?.Character is not { Radius: > 0, Height: > 0 } settings) return false;
        var feet = node.WorldMatrix.Translation;
        var middle = feet + Vector3.UnitY * (HeightOf(settings) * 0.5f);
        var bottom = feet.Y + settings.Radius;
        var axis = middle with { Y = Math.Clamp(position.Y, bottom, MathF.Max(bottom, feet.Y + HeightOf(settings) - settings.Radius)) };
        var distance = MathF.Max(0, Vector3.Distance(axis, position) - settings.Radius);
        if (distance >= radius || (lineOfSight && physics.Covered(position, axis) && physics.Covered(position, middle))) return false;
        Push(CharacterDrift.Knockback(position, middle, impulse * (1 - distance / radius)));
        return true;
    }

    /// <summary>Shrinks the capsule to the crouching height; the feet stay where they are.</summary>
    public void Crouch() => Crouching = true;

    /// <summary>Restores the standing height if the space it adds above the crouched capsule is clear.</summary>
    public bool TryStand()
    {
        if (!Crouching) return true;
        if (node.Components?.Character is { Radius: > 0 } settings &&
            Overlaps(node.WorldMatrix.Translation, settings.Radius, HeightOf(settings) - settings.Radius, settings.Height - settings.Radius))
            return false;
        Crouching = false;
        return true;
    }

    private float HeightOf(CharacterSettings settings) =>
        Crouching ? MathF.Min(settings.Height, Vultured.Physics.CharacterOptions.From(settings).ResolvedCrouchingHeight) : settings.Height;

    /// <summary>Moves the node with world-space horizontal velocity. The node origin is at the feet.</summary>
    public void Move(Vector3 velocity, float seconds, bool jump = false)
    {
        if (node.Components?.Character is not { Radius: > 0, Height: > 0 } settings || !(seconds > 0)) return;
        var start = node.WorldMatrix.Translation;
        var world = start;
        var parent = node.Parent?.WorldMatrix ?? Matrix4x4.Identity;
        if (!Matrix4x4.Invert(parent, out var inverse)) return;
        var height = HeightOf(settings);
        var radius = settings.Radius;
        var top = MathF.Max(radius, height - radius);
        // As on desktop, a crouched capsule never steps higher than it is tall.
        var stepOffset = MathF.Min(settings.StepOffset, height);
        var delta = Math.Min(seconds, 0.1f);
        if (Grounded && jump) _verticalSpeed = settings.JumpSpeed;
        var (drift, rise, stride) = _drift.Step(physics.Zones, world, height, _verticalSpeed, -9.81f, delta, Grounded, node.LayerMask);
        _verticalSpeed += rise - 9.81f * delta;
        var motion = new Vector3(velocity.X * stride + drift.X, _verticalSpeed, velocity.Z * stride + drift.Z) * delta;
        var steps = (int)Math.Clamp(MathF.Ceiling(motion.Length() / (radius * 0.4f)), 1, 128);
        var step = motion / steps;
        Grounded = false;
        if (_hitsReported) _hits.Clear();
        _hitsReported = false;
        for (var i = 0; i < steps; i++)
        {
            var horizontal = new Vector3(step.X, 0, step.Z);
            if (!Blocked(world + horizontal)) world += horizontal;
            else if (!StepUp(horizontal))
            {
                RecordHits(world + horizontal, radius, top);
                if (settings.Slide)
                {
                    TryMove(new(step.X, 0, 0));
                    TryMove(new(0, 0, step.Z));
                }
            }
            if (step.Y == 0) continue;
            if (step.Y < 0 && physics.ProbeFloor(world + Vector3.UnitY * 0.02f, 0.02f - step.Y, node) is { } floor &&
                floor.Normal.Y >= MathF.Cos(settings.SlopeLimit * MathF.PI / 180))
            {
                _hits[floor.Node] = new(floor.Point, floor.Normal, 0, Vector3.Zero) { Surface = floor.Surface, OwnSurface = OwnSurface, Collider = floor.ColliderName };
                world.Y = floor.Point.Y;
                _floor = world.Y;
                Grounded = true;
                _verticalSpeed = 0;
                continue;
            }
            if (TryMove(new(0, step.Y, 0))) continue;
            RecordHits(world + new Vector3(0, step.Y, 0), radius, top);
            _verticalSpeed = 0;
        }
        _drift.Hold(motion / delta, (world - start) / delta);
        node.Transform.Position = _moved = Vector3.Transform(world, inverse);

        // Climbs a ledge up to the step offset, such as a curb: rises, moves, then settles until the capsule rests on it.
        bool StepUp(Vector3 horizontal)
        {
            var rise = Vector3.UnitY * stepOffset;
            if (stepOffset <= 0 || horizontal == Vector3.Zero || Blocked(world + rise) || Blocked(world + rise + horizontal))
                return false;
            const float probe = 0.01f;
            var lifted = world + rise + horizontal;
            var drop = 0f;
            while (drop < stepOffset && !Blocked(lifted - Vector3.UnitY * (drop + probe))) drop += probe;
            // Resting on an edge part way up counts towards the same step, measured from the last floor stood on.
            if (lifted.Y - drop - (_floor ?? world.Y) > stepOffset + 0.001f) return false;
            world = lifted - Vector3.UnitY * drop;
            Grounded = true;
            _verticalSpeed = 0;
            return true;
        }

        bool TryMove(Vector3 offset)
        {
            if (Blocked(world + offset)) return false;
            world += offset;
            return true;
        }

        bool Blocked(Vector3 feet) => Overlaps(feet, radius, radius, top);
    }

    private void RecordHits(Vector3 feet, float radius, float top)
    {
        foreach (var center in Spheres(feet, radius, radius, top))
            foreach (var other in Solids(center, radius))
            {
                if (_hits.ContainsKey(other)) continue;
                var point = physics.ClosestPoint(other, center, radius, out var shape);
                var away = center - point;
                _hits.Add(other, new(point, away.LengthSquared() > 1e-10f ? Vector3.Normalize(away) : Vector3.UnitY, 0, Vector3.Zero)
                {
                    Surface = shape is { } part ? physics.Surfaces.Get(part.Settings.Surface) : TileSurface(other, center, point), OwnSurface = OwnSurface, Collider = shape?.Name,
                });
            }
    }

    private SurfaceType? OwnSurface => physics.Surfaces.Get(node.Components?.Body?.Surface);

    /// <summary>What the tile of <paramref name="other"/> that the character touches is made of.</summary>
    private SurfaceType? TileSurface(Node other, Vector3 center, Vector3 point) =>
        physics.Raycast(new Ray(center, point - center), Vector3.Distance(center, point) + 0.05f, ignore: node) is { } hit && hit.Node == other ? hit.Surface : null;

    private bool Overlaps(Vector3 feet, float radius, float bottom, float top) =>
        Spheres(feet, radius, bottom, top).Any(center => Solids(center, radius).Count > 0);

    /// <summary>What stops the character: a one-way platform never does, it only carries.</summary>
    private IReadOnlyList<Node> Solids(Vector3 center, float radius) =>
        physics.Solids(center, radius, node);

    /// <summary>Centres of the spheres of <paramref name="radius"/> that fill the capsule from <paramref name="bottom"/> to
    /// <paramref name="top"/> above the feet, at most a radius apart.</summary>
    private static IEnumerable<Vector3> Spheres(Vector3 feet, float radius, float bottom, float top)
    {
        var count = Math.Clamp((int)MathF.Ceiling((top - bottom) / radius), 1, 64);
        for (var sample = 0; sample <= count; sample++)
        {
            var height = float.Lerp(bottom, top, (float)sample / count) + 0.015f;
            yield return feet + Vector3.UnitY * height;
        }
    }
}

/// <summary>
/// Collision and trigger callbacks where nothing simulates the bodies: what the walking characters touch, compared from one
/// fixed step to the next. The desktop's <c>PhysicsWorld</c> adds the contacts between bodies.
/// </summary>
internal sealed class WebContacts
{
    private readonly Dictionary<(Node Character, Node Other, bool Trigger), Touch> _touches = [];

    /// <summary>Reports the touches of <paramref name="characters"/> after one fixed step to the scripts of <paramref name="session"/>.</summary>
    public void Step(IEnumerable<WebCharacter> characters, ScriptSession session)
    {
        if (!session.HasContactScripts && _touches.Count == 0) return;
        foreach (var touch in _touches.Values)
        {
            touch.Shapes.Clear();
            touch.Contacts.Clear();
        }
        foreach (var character in characters)
        {
            foreach (var (other, contact) in character.ReportHits()) Add(character.Node, other, isTrigger: false, character.IsTerrain(other)).Contacts.Add(contact);
            foreach (var trigger in character.Triggers()) Add(character.Node, trigger, isTrigger: true);
        }
        var touches = _touches.Values.ToArray();
        foreach (var (key, touch) in _touches)
            if (touch.Shapes.Count == 0) _touches.Remove(key);
        session.Dispatch(touches);
    }

    private Touch Add(Node character, Node other, bool isTrigger, bool isTerrain = false)
    {
        if (!_touches.TryGetValue((character, other, isTrigger), out var touch))
            _touches[(character, other, isTrigger)] = touch = new(character, other, isTrigger) { NodeA = character, NodeB = isTerrain ? null : other };
        touch.Shapes.Add((1, 1));
        touch.Reported = true;
        return touch;
    }
}
