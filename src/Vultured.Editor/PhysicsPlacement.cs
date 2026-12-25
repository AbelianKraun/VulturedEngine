using System.Numerics;
using Vultured.Physics;

namespace Vultured.Editor;

internal sealed record PlacementOptions
{
    /// <summary>Seconds of simulation after which the objects stay where they are.</summary>
    public float Seconds { get; init; } = 6;
    /// <summary>The fastest random turn an object starts with, in degrees per second.</summary>
    public float Spin { get; init; }
    public int Seed { get; init; } = 1;
    /// <summary>Lands on what is drawn too, where a mesh has no collider.</summary>
    public bool Meshes { get; init; }
    /// <summary>Goes on past <see cref="Seconds"/>, up to a minute, while an object is still in the air above something to land on.</summary>
    public bool WaitForLanding { get; init; }

    public string? Problem =>
        !(Seconds is >= 0.1f and <= 60) ? "The time is between 0.1 and 60 seconds."
        : !(Spin is >= 0 and <= 1000) ? "The spin is between 0 and 1000 degrees per second."
        : null;
}

internal enum PlacementOutcome
{
    /// <summary>It came to rest.</summary>
    Settled,
    /// <summary>It was still moving when the time ran out, and stays where it was then.</summary>
    Moving,
    /// <summary>It found nothing to land on, and is back where it started.</summary>
    Fell,
}

/// <summary>The physics world of an authored scene, for the editor's questions and placement.</summary>
internal static class EditorPhysics
{
    /// <param name="fixedBodies">Nothing moves, whatever the bodies say.</param>
    public static void AddScene(PhysicsWorld world, Scene scene, ProjectAssets assets, Func<Node, MeshData?> geometry,
        IReadOnlySet<Node>? without = null, bool fixedBodies = false)
    {
        scene.ResolveTileset ??= assets.ReadTileset;
        if (scene.Landscape is { Collision: true } landscape) world.CreateHeightfield(new LandscapeEditing(assets).Field(landscape, scene)).Tag = "Terrain";
        foreach (var node in SceneEditing.Traverse(scene.Root))
        {
            if (without?.Contains(node) == true) continue;
            ComponentEditing.Find("body").Validate(node, assets);
            if (node.Components?.Body is { } body) PhysicsAuthoring.CreateBody(world, node, fixedBodies ? body with { Motion = BodyMotion.Static } : body, geometry);
            else if (node.Components?.Path is { Collision: true }) PhysicsAuthoring.CreatePath(world, node, geometry);
            if (node.Components?.Tilemap is not null) new TilemapBodies(node).Sync(scene, () => world);
        }
    }
}

/// <summary>
/// Lets objects of an authored scene fall onto the rest of it, which stands still, and leaves them where they come to rest.
/// It moves the nodes as it goes, so the editor shows it live; <see cref="Restore"/> takes everything back.
/// </summary>
internal sealed class PhysicsPlacement : IDisposable
{
    private const float Step = 1f / 60, FallSpeed = 3, LongestWait = 60;

    private sealed class Prop(Node node, PhysicsBody body)
    {
        public readonly Node Node = node;
        public readonly PhysicsBody Body = body;
        public readonly (Vector3 Position, Quaternion Rotation, Vector3 World) Before = (node.Transform.Position, node.Transform.Rotation, node.WorldMatrix.Translation);
    }

    private readonly PhysicsWorld _world;
    private readonly List<Prop> _props = [];
    private readonly PlacementOptions _options;
    private float _pending;

    public float Elapsed { get; private set; }
    public bool Finished { get; private set; }
    public IReadOnlyList<Node> Nodes => [.. _props.Select(prop => prop.Node)];

    /// <param name="nodes">The objects that fall, each in one piece with everything below it.</param>
    public PhysicsPlacement(Scene scene, IReadOnlyList<Node> nodes, ProjectAssets assets, Func<Node, MeshData?> geometry, PlacementOptions options)
    {
        if (options.Problem is { } problem) throw new ArgumentException(problem);
        if (!PhysicsWorld.IsNativeAvailable) throw new PlatformNotSupportedException("The physics library is not available on this computer.");
        var ids = nodes.Select(node => node.Id).ToHashSet();
        var roots = EditorSelection.Roots(nodes, ids).Distinct().ToArray();
        if (roots.Length == 0 || roots.Contains(scene.Root)) throw new ArgumentException("Select the objects to drop, not the scene root.");
        _options = options;
        _world = new() { Decompose = assets.SplitConvex, Surfaces = new() { Resolve = assets.ReadSurfaceType } };
        try
        {
            var falling = roots.SelectMany(SceneEditing.Traverse).ToHashSet();
            EditorPhysics.AddScene(_world, scene, assets, geometry, falling, fixedBodies: true);
            if (options.Meshes) AddMeshes(scene, falling, assets, geometry);
            var random = new Random(options.Seed);
            foreach (var root in roots) _props.Add(new(root, CreateBody(root, geometry, random)));
        }
        catch
        {
            _world.Dispose();
            throw;
        }
    }

    /// <summary>The terrain and the drawn meshes that nothing collides with in the game.</summary>
    private void AddMeshes(Scene scene, HashSet<Node> falling, ProjectAssets assets, Func<Node, MeshData?> geometry)
    {
        foreach (var node in SceneEditing.Traverse(scene.Root))
            if (!falling.Contains(node) && node.VisibleInHierarchy && node.Components is { Body: null, Path: not { Collision: true } } && CompoundShapes.BodyOf(node) is null
                && geometry(node) is { Indices.Count: > 2 } && PhysicsAuthoring.TryPose(node, out _) is null)
                PhysicsAuthoring.CreatePath(_world, node, geometry);
        if (scene.Landscape is { Collision: false } landscape) _world.CreateHeightfield(new LandscapeEditing(assets).Field(landscape, scene));
    }

    /// <summary>
    /// One moving body with every collider at and below the node, also those of bodies that joints or scripts move apart in
    /// the game. An object without colliders falls as the convex pieces of its meshes.
    /// </summary>
    private PhysicsBody CreateBody(Node root, Func<Node, MeshData?> geometry, Random random)
    {
        var (scale, rotation, position) = PhysicsAuthoring.Pose(root);
        if (CompoundShapes.BodyOf(root) is { } owner && owner != root && SceneEditing.Traverse(root).Any(node => node.Components is { Body: null, Colliders: not null }))
            throw new ArgumentException($"'{root.Name}' is part of the body of '{owner.Name}'. Select that object.");
        var parts = new List<(Node Node, ColliderSettings Settings)>();
        foreach (var node in SceneEditing.Traverse(root))
        {
            if (node.Components?.Body is { Shape: not BodyShape.None } body) parts.Add((node, ColliderSettings.Of(body)));
            foreach (var shape in node.Components?.Colliders?.Shapes ?? []) parts.Add((node, shape));
        }
        parts.RemoveAll(part => part.Settings.IsTrigger || !part.Settings.Enabled);
        if (parts.Count == 0)
            parts.AddRange(SceneEditing.Traverse(root).Where(node => geometry(node) is { Indices.Count: > 2 }).Select(node => (node, new ColliderSettings { Shape = BodyShape.ConvexPieces })));
        if (parts.Count == 0) throw new ArgumentException($"'{root.Name}' has neither a collider nor a mesh, so nothing of it can land.");

        _world.Geometry = geometry;
        var result = _world.CreateCompound(position, rotation);
        result.Tag = root;
        foreach (var (node, settings) in parts)
        {
            if (CompoundShapes.TryPose(node, CompoundShapes.ToBody(node, root), scale, out var pose) is { } problem) throw new ArgumentException(problem);
            // A triangle mesh cannot move, so its hulls stand in for it. Bounces only make an object land somewhere else.
            var solid = settings with { Shape = settings.Shape == BodyShape.TriangleMesh ? BodyShape.ConvexPieces : settings.Shape, Restitution = 0 };
            PhysicsAuthoring.AddCollider(result, node, solid, pose.Scale, pose.Position, pose.Rotation);
        }
        result.Density = 500;
        result.CollisionDetection = CollisionDetection.Continuous;
        result.AngularDamping = 0.3f;
        // An object that starts inside another is pushed out, not shot away.
        result.MaxLinearVelocity = 25;
        result.SetSolverIterations(8, 2);
        if (_options.Spin > 0)
        {
            var axis = new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f);
            result.AngularVelocity = Vector3.Normalize(axis + new Vector3(1e-4f)) * (0.3f + 0.7f * random.NextSingle()) * _options.Spin * MathF.PI / 180;
        }
        return result;
    }

    /// <summary>Simulates the time that passed, at most a few steps, and moves the nodes. True once everything rests or the time is over.</summary>
    public bool Advance(float seconds)
    {
        if (Finished) return true;
        _pending = MathF.Min(_pending + seconds, 4 * Step);
        for (; _pending >= Step - 1e-5f && !Finished; _pending -= Step) Simulate();
        foreach (var prop in _props) TransformGesture.SetWorldPose(prop.Node, prop.Body.Position, prop.Body.Rotation);
        return Finished;
    }

    /// <summary>Simulates to the end at once.</summary>
    public void Complete()
    {
        while (!Advance(Step)) { }
    }

    private void Simulate()
    {
        _world.Advance(Step);
        Elapsed += Step;
        Finished = _props.TrueForAll(prop => prop.Body.IsSleeping || Falls(prop) && Lost(prop))
            || Elapsed >= _options.Seconds && !(_options.WaitForLanding && Elapsed < LongestWait && _props.Exists(prop => Falls(prop) && HasGroundBelow(prop)));
    }

    private static bool Falls(Prop prop) => prop.Body.LinearVelocity.Y < -FallSpeed;
    /// <summary>So far down that nothing is coming any more.</summary>
    private static bool Lost(Prop prop) => prop.Body.Position.Y < prop.Before.World.Y - 200;

    /// <summary>Whether the scene, and not only another object that falls, is under it.</summary>
    private bool HasGroundBelow(Prop prop) => !Lost(prop) && _world.RaycastAll(new Ray(prop.Body.Position, -Vector3.UnitY), 10_000, _below) > 0
        && _below.Exists(hit => !_props.Exists(other => ReferenceEquals(other.Body, hit.Body)));
    private readonly List<RaycastHit> _below = [];

    /// <summary>Keeps the poses. An object that is falling with nothing below it goes back.</summary>
    public (Node Node, PlacementOutcome Outcome)[] Keep() => [.. _props.Select(prop =>
    {
        if (prop.Body.IsSleeping) return (prop.Node, PlacementOutcome.Settled);
        if (!Lost(prop) && (!Falls(prop) || HasGroundBelow(prop))) return (prop.Node, PlacementOutcome.Moving);
        Restore(prop);
        return (prop.Node, PlacementOutcome.Fell);
    })];

    public void Restore() => _props.ForEach(Restore);

    private static void Restore(Prop prop) => (prop.Node.Transform.Position, prop.Node.Transform.Rotation) = (prop.Before.Position, prop.Before.Rotation);

    public void Dispose() => _world.Dispose();

    // ---- Scattering --------------------------------------------------------------------------------------------

    public const int MaxCopies = 500;

    /// <summary>
    /// Adds <paramref name="count"/> copies above a circle, turned at random and stacked where they would overlap, ready to
    /// fall. They go below the root.
    /// </summary>
    /// <param name="center">On the surface; each copy starts above the highest collider under it near that height.</param>
    public static Node[] Scatter(Scene scene, Func<Node> create, Vector3 center, float radius, int count, ProjectAssets assets, Func<Node, MeshData?> geometry, int seed = 1)
    {
        if (count is < 1 or > MaxCopies) throw new ArgumentException($"The number of copies is between 1 and {MaxCopies}.");
        if (!(radius is >= 0 and <= 1000)) throw new ArgumentException("The radius of the circle is between 0 and 1000 m.");
        if (!PhysicsWorld.IsNativeAvailable) throw new PlatformNotSupportedException("The physics library is not available on this computer.");
        var copies = new List<Node>();
        try
        {
            using var world = new PhysicsWorld { Decompose = assets.SplitConvex };
            EditorPhysics.AddScene(world, scene, assets, geometry, fixedBodies: true);
            var random = new Random(seed);
            var placed = new List<(Vector2 At, float Radius, float Top)>();
            for (var index = 0; index < count; index++)
            {
                var node = create();
                copies.Add(node);
                node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, random.NextSingle() * MathF.Tau) * node.Transform.Rotation;
                node.Transform.Position = Vector3.Zero;
                var bounds = SurfaceSnap.Bounds(node, geometry);
                var reach = new Vector2(MathF.Max(-bounds.Min.X, bounds.Max.X), MathF.Max(-bounds.Min.Z, bounds.Max.Z)).Length();
                // Of a few places it takes the one with the least under it, so that copies pile up only when the circle is full.
                var (at, floor, raised) = (Vector2.Zero, 0f, float.PositiveInfinity);
                for (var attempt = 0; attempt < 16 && raised > 0; attempt++)
                {
                    // The square root spreads the copies evenly over the area instead of the distance.
                    var (sin, cos) = MathF.SinCos(random.NextSingle() * MathF.Tau);
                    var spot = new Vector2(center.X, center.Z) + new Vector2(cos, sin) * radius * MathF.Sqrt(random.NextSingle());
                    var ground = world.Raycast(new(spot.X, center.Y + radius + 1, spot.Y), -Vector3.UnitY, 2 * radius + 50, out var hit) ? hit.Point.Y : center.Y;
                    var top = ground;
                    foreach (var other in placed)
                        if (Vector2.Distance(other.At, spot) < other.Radius + reach) top = MathF.Max(top, other.Top);
                    if (top - ground < raised) (at, floor, raised) = (spot, top, top - ground);
                }
                node.Transform.Position = new(at.X, floor + 0.1f - bounds.Min.Y, at.Y);
                placed.Add((at, reach, node.Transform.Position.Y + bounds.Max.Y));
            }
            return [.. copies];
        }
        catch
        {
            foreach (var copy in copies) copy.Parent?.Remove(copy);
            throw;
        }
    }
}

/// <summary>Puts one object on a surface, standing on it.</summary>
internal static class SurfaceSnap
{
    /// <summary>The first drawn surface or terrain along a ray, except the nodes in <paramref name="without"/>. The normal faces the ray.</summary>
    public static (Vector3 Point, Vector3 Normal, Node? Node)? Find(Scene scene, Ray ray, IReadOnlySet<Node> without, Func<Node, SceneQueries.RayGeometry?> geometry, Heightfield? terrain, float limit = 100_000)
    {
        ray = Ray.Create(ray.Origin, ray.Direction);
        (Vector3, Vector3, Node?)? found = null;
        if (terrain?.Raycast(ray.Origin, ray.Direction, MathF.Min(limit, 10_000), out var distance) == true)
        {
            limit = distance;
            var point = ray.GetPoint(distance);
            found = (point, terrain.GetNormal(point.X, point.Z), null);
        }
        if (SceneQueries.RaycastWith(scene.Root, node => without.Contains(node) ? null : geometry(node), ray, out var hit, limit, RaycastPrecision.Triangles, cullBackFaces: false))
            found = (hit.Point, Vector3.Dot(hit.Normal, ray.Direction) > 0 ? -hit.Normal : hit.Normal, hit.Node);
        return found;
    }

    /// <summary>
    /// Moves a node so that its lowest point rests on the surface, with its up axis along the normal when
    /// <paramref name="align"/> is set. It keeps its heading as far as the slope allows.
    /// </summary>
    public static void Place(Node node, Vector3 point, Vector3 normal, bool align, Func<Node, MeshData?> geometry)
    {
        normal = Vector3.Normalize(normal);
        var rotation = TransformGesture.WorldRotation(node);
        if (align) rotation = Quaternion.Normalize(TransformSnapping.FromTo(Vector3.Transform(Vector3.UnitY, rotation), normal) * rotation);
        TransformGesture.SetWorldPose(node, point, rotation);
        var lowest = float.PositiveInfinity;
        foreach (var vertex in Vertices(node, geometry)) lowest = MathF.Min(lowest, Vector3.Dot(vertex - point, normal));
        if (float.IsFinite(lowest)) TransformGesture.SetWorldPose(node, point - normal * lowest, rotation);
    }

    /// <summary>The world box of what a node and those below it draw.</summary>
    public static Aabb Bounds(Node node, Func<Node, MeshData?> geometry)
    {
        var (low, high) = (new Vector3(float.PositiveInfinity), new Vector3(float.NegativeInfinity));
        foreach (var vertex in Vertices(node, geometry)) (low, high) = (Vector3.Min(low, vertex), Vector3.Max(high, vertex));
        var origin = node.WorldMatrix.Translation;
        return low.X <= high.X ? new(low, high) : new(origin, origin);
    }

    private static IEnumerable<Vector3> Vertices(Node node, Func<Node, MeshData?> geometry)
    {
        foreach (var part in SceneEditing.Traverse(node))
        {
            if (geometry(part) is not { } mesh) continue;
            var world = part.WorldMatrix;
            foreach (var vertex in mesh.Vertices) yield return Vector3.Transform(vertex.Position, world);
        }
    }
}
