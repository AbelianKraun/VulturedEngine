using System.Numerics;
namespace Vultured.Physics;

internal static class PhysicsAuthoring
{
    public static PhysicsBody CreateBody(PhysicsWorld world, Node node, BodySettings settings, Func<Node, MeshData?> geometry)
    {
        var (scale, rotation, position) = Pose(node);
        var shape = Shape(node, settings, scale, geometry);
        var material = world.CreateMaterial(settings.StaticFriction, settings.DynamicFriction, settings.Restitution);
        PhysicsBody body;
        try
        {
            body = settings.Motion == BodyMotion.Static
                ? world.CreateStatic(shape, position, rotation, material)
                : world.CreateDynamic(shape, position, rotation, material);
        }
        catch
        {
            world.Destroy(material);
            throw;
        }
        body.OwnedMaterial = material;
        if (settings.Surface is not null) material.Surface = settings.Surface;
        try { Configure(body, node, settings, scale); }
        catch
        {
            body.Destroy();
            throw;
        }
        return body;
    }

    private static void Configure(PhysicsBody body, Node node, BodySettings settings, Vector3 scale)
    {
        body.Tag = node;
        body.Layer = settings.Layer;
        var collider = body.Colliders[0];
        if (settings.Offset != Vector3.Zero) collider.Offset = settings.Offset * scale;
        if (settings.OffsetRotation != Quaternion.Identity) collider.OffsetRotation = settings.OffsetRotation;
        if (body.IsDynamic)
        {
            body.Mass = settings.Mass;
            body.IsKinematic = settings.Motion == BodyMotion.Kinematic;
            body.LinearDamping = settings.LinearDamping;
            body.AngularDamping = settings.AngularDamping;
            body.CollisionDetection = settings.CollisionDetection;
            body.LockedAxes = settings.LockedAxes;
            body.GravityScale = settings.GravityScale;
            body.BuoyancyDensity = settings.BuoyancyDensity;
            body.MaxLinearVelocity = settings.MaxLinearVelocity;
            body.MaxAngularVelocity = settings.MaxAngularVelocity;
            body.SleepThreshold = settings.SleepThreshold;
            body.SetSolverIterations(settings.SolverPositionIterations, settings.SolverVelocityIterations);
            if (settings.CenterOfMassOffset is { } center) body.CenterOfMassOffset = center * scale;
            if (settings.InertiaTensor is { } inertia) body.InertiaTensor = inertia;
        }
        body.IsTrigger = settings.IsTrigger;
        // Last: the edits above wake the body.
        if (settings.StartAsleep) body.Sleep();
    }

    internal static float RadiusScale(BodyShape shape, Vector3 extent) => shape == BodyShape.Capsule
        ? MathF.Max(extent.X, extent.Z) : MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z));

    internal static ColliderShape Shape(Node node, BodySettings settings, Vector3 scale, Func<Node, MeshData?> geometry)
    {
        var extent = Vector3.Abs(scale);
        var radius = settings.Radius * RadiusScale(settings.Shape, extent);
        return settings.Shape switch
        {
            BodyShape.Box => new ColliderShape.Box(settings.BoxSize * extent),
            BodyShape.Sphere => new ColliderShape.Sphere(radius),
            BodyShape.Capsule => new ColliderShape.Capsule(radius, MathF.Max(2 * radius, settings.Height * extent.Y)),
            BodyShape.ConvexMesh => new ColliderShape.Convex(ScaleMesh(node, scale, geometry)),
            BodyShape.TriangleMesh => new ColliderShape.TriangleMesh(ScaleMesh(node, scale, geometry)),
            _ => throw new ArgumentOutOfRangeException(nameof(settings.Shape)),
        };
    }

    public static PhysicsBody CreatePath(PhysicsWorld world, Node node, Func<Node, MeshData?> geometry)
    {
        var (scale, rotation, position) = Pose(node);
        var body = world.CreateStaticMesh(ScaleMesh(node, scale, geometry), position, rotation);
        body.Tag = node;
        return body;
    }

    public static (Node? A, Node? B) JointBodies(Node node, JointSettings settings)
    {
        var root = node;
        while (root.Parent is { } parent) root = parent;
        var a = settings.BodyA is { } first ? FindBody(first) : node.Components?.Body is null ? null : node;
        var b = settings.BodyB is { } second ? FindBody(second) : null;
        if ((a is null && b is null) || (a is not null && a == b))
            throw new ArgumentException("The joint needs one body and the world, or two distinct bodies.");
        if ((a?.Components?.Body?.Motion ?? BodyMotion.Static) == BodyMotion.Static
            && (b?.Components?.Body?.Motion ?? BodyMotion.Static) == BodyMotion.Static)
            throw new ArgumentException("At least one connected body must be dynamic or kinematic.");
        return (a, b);

        Node FindBody(string id) => Guid.TryParse(id, out var guid)
            && Scene.AuthoredNodes(root).FirstOrDefault(candidate => candidate.Id == guid && candidate.Components?.Body is not null) is { } body
            ? body : throw new ArgumentException($"No physics body for node '{id}'.");
    }

    internal static (Vector3 Scale, Quaternion Rotation, Vector3 Position) Pose(Node node) =>
        TryPose(node, out var pose) is { } problem ? throw new InvalidOperationException(problem) : pose;

    /// <summary>What is wrong with the node's transform for a collider, or null and its <paramref name="pose"/>.</summary>
    internal static string? TryPose(Node node, out (Vector3 Scale, Quaternion Rotation, Vector3 Position) pose)
    {
        var decomposed = Matrix4x4.Decompose(node.WorldMatrix, out var scale, out var rotation, out var position);
        pose = (scale, rotation, position);
        if (!decomposed) return $"Collider '{node.Name}' needs a decomposable world transform.";
        var extent = Vector3.Abs(scale);
        return extent.X < 0.0001f || extent.Y < 0.0001f || extent.Z < 0.0001f ? $"Collider '{node.Name}' needs nonzero scale." : null;
    }

    private static MeshData ScaleMesh(Node node, Vector3 scale, Func<Node, MeshData?> geometry)
    {
        var source = geometry(node) ?? throw new InvalidOperationException($"Node '{node.Name}' has no CPU mesh for its collider.");
        var mesh = new MeshData();
        foreach (var vertex in source.Vertices) mesh.Vertices.Add(vertex with { Position = vertex.Position * scale });
        mesh.Indices.AddRange(source.Indices);
        if (scale.X * scale.Y * scale.Z < 0)
            for (var index = 0; index < mesh.Indices.Count; index += 3)
                (mesh.Indices[index + 1], mesh.Indices[index + 2]) = (mesh.Indices[index + 2], mesh.Indices[index + 1]);
        return mesh;
    }
}
