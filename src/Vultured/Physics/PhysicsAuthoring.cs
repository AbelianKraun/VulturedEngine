using System.Numerics;
namespace Vultured.Physics;

internal static class PhysicsAuthoring
{
    /// <summary>The body of a node with all its shapes.</summary>
    public static PhysicsBody CreateBody(PhysicsWorld world, Node node, BodySettings settings, Func<Node, MeshData?> geometry)
    {
        world.Geometry = geometry;
        return CreateBody(world, node, settings);
    }

    /// <summary>The same, where the mesh shapes ask <see cref="PhysicsWorld.Geometry"/>.</summary>
    public static PhysicsBody CreateBody(PhysicsWorld world, Node node, BodySettings settings)
    {
        var (scale, rotation, position) = Pose(node);
        if (LostMesh(node, settings, world) is { } key)
        {
            Log.Write(LogLevel.Warning, $"The body of '{node.Name}' has no shape of its own: its model no longer has the part {key}.", new(LogTopic.Game, node));
            settings = settings with { Shape = BodyShape.None };
        }
        var shape = settings.Shape == BodyShape.None ? null : Shape(node, ColliderSettings.Of(settings), scale, world);
        var material = world.CreateMaterial(settings.StaticFriction, settings.DynamicFriction, settings.Restitution);
        PhysicsBody body;
        try
        {
            body = shape is null ? world.CreateCompound(position, rotation, settings.Motion != BodyMotion.Static)
                : settings.Motion == BodyMotion.Static
                ? world.CreateStatic(shape, position, rotation, material)
                : world.CreateDynamic(shape, position, rotation, material);
        }
        catch
        {
            world.Destroy(material);
            throw;
        }
        body.OwnedMaterial = material;
        body.ShapeScale = scale;
        if (settings.Surface is not null) material.Surface = settings.Surface;
        body.Compound = new(node, body, scale);
        try
        {
            Configure(body, node, settings, scale);
            body.Compound.Sync();
            // Last: the edits above wake the body.
            if (settings.StartAsleep) body.Sleep();
        }
        catch
        {
            body.Destroy();
            throw;
        }
        return body;
    }

    /// <summary>The model part a body takes its shape from, when a reimport or a merge took that part away. The rest of the scene still plays.</summary>
    private static string? LostMesh(Node node, BodySettings settings, PhysicsWorld world) =>
        settings.Shape is BodyShape.ConvexMesh or BodyShape.TriangleMesh or BodyShape.ConvexPieces
            && ModelPartKey.TryParse(node.Components?.MeshRenderer?.Mesh, out var key) && world.Geometry(node) is null ? key.ToString() : null;

    /// <param name="node">Where the settings come from: the mesh shapes take its mesh, and it lends its name.</param>
    /// <param name="scale">Of the node, together with that of the body's.</param>
    /// <param name="position">Of the node in the body.</param>
    public static PhysicsCollider AddCollider(PhysicsBody body, Node? node, ColliderSettings settings, Vector3 scale, Vector3 position, Quaternion rotation)
    {
        var world = body.World;
        var shape = Shape(node, settings, scale, world);
        var material = world.CreateMaterial(settings.StaticFriction, settings.DynamicFriction, settings.Restitution);
        PhysicsCollider collider;
        try
        {
            material.Surface = settings.Surface;
            collider = body.AddCollider(shape, position + Vector3.Transform(settings.Offset * scale, rotation), rotation * settings.OffsetRotation,
                material, settings.IsTrigger, settings.Layer, settings.Enabled);
        }
        catch
        {
            world.Destroy(material);
            throw;
        }
        collider.OwnedMaterial = material;
        collider.Node = node;
        collider.Name = string.IsNullOrEmpty(settings.Name) ? node?.Name : settings.Name;
        return collider;
    }

    /// <summary>Changes a collider from one description to another; what both say alike keeps the value a script gave it.</summary>
    public static void Apply(PhysicsCollider collider, Node node, ColliderSettings from, ColliderSettings to,
        in (Vector3 Scale, Quaternion Rotation, Vector3 Position) before, in (Vector3 Scale, Quaternion Rotation, Vector3 Position) pose)
    {
        if (from == to && before == pose) return;
        if (from.IsTrigger != to.IsTrigger && !to.IsTrigger) collider.IsTrigger = false;
        if (before.Scale != pose.Scale || (from.Shape, from.BoxSize, from.Radius, from.Height, from.Decomposition) != (to.Shape, to.BoxSize, to.Radius, to.Height, to.Decomposition))
            collider.Shape = Shape(node, to, pose.Scale, collider.Body.World);
        if (before != pose || (from.Offset, from.OffsetRotation) != (to.Offset, to.OffsetRotation))
        {
            collider.Offset = pose.Position + Vector3.Transform(to.Offset * pose.Scale, pose.Rotation);
            collider.OffsetRotation = pose.Rotation * to.OffsetRotation;
        }
        if (from.IsTrigger != to.IsTrigger && to.IsTrigger) collider.IsTrigger = true;
        if (from.Layer != to.Layer) collider.Layer = to.Layer;
        if (from.Enabled != to.Enabled) collider.Enabled = to.Enabled;
        if (from.Name != to.Name) collider.Name = string.IsNullOrEmpty(to.Name) ? node.Name : to.Name;
        if (collider.OwnedMaterial is not { IsReleased: false } material) return;
        if (from.StaticFriction != to.StaticFriction) material.StaticFriction = to.StaticFriction;
        if (from.DynamicFriction != to.DynamicFriction) material.DynamicFriction = to.DynamicFriction;
        if (from.Restitution != to.Restitution) material.Restitution = to.Restitution;
        if (from.Surface != to.Surface) material.Surface = to.Surface;
    }

    /// <summary>
    /// Changes a running body from one description to another; what both say alike keeps the value a script gave it. Returns
    /// false, with nothing changed, where the body must be made again: it starts or stops moving at all, gains or loses its
    /// own shape, or its node has another scale.
    /// </summary>
    public static bool Apply(PhysicsBody body, Node node, BodySettings from, BodySettings to)
    {
        if ((from.Motion == BodyMotion.Static) != (to.Motion == BodyMotion.Static) || (from.Shape == BodyShape.None) != (to.Shape == BodyShape.None)) return false;
        var scale = Pose(node).Scale;
        if (Vector3.Distance(scale, body.ShapeScale) > 1e-4f * body.ShapeScale.Length()) return false;
        if (to.Shape != BodyShape.None)
        {
            if (body.Colliders.FirstOrDefault(item => item.Node == node && item.Part < 0) is not { } collider) return false;
            var pose = (body.ShapeScale, Quaternion.Identity, Vector3.Zero);
            Apply(collider, node, ColliderSettings.Of(from), ColliderSettings.Of(to), pose, pose);
        }
        if (body.OwnedMaterial is { IsReleased: false } material)
        {
            if (from.StaticFriction != to.StaticFriction) material.StaticFriction = to.StaticFriction;
            if (from.DynamicFriction != to.DynamicFriction) material.DynamicFriction = to.DynamicFriction;
            if (from.Restitution != to.Restitution) material.Restitution = to.Restitution;
            if (from.Surface != to.Surface) material.Surface = to.Surface;
        }
        if (from.Layer != to.Layer) body.Layer = to.Layer;
        if (!body.IsDynamic) return true;
        if (from.Motion != to.Motion) body.IsKinematic = to.Motion == BodyMotion.Kinematic;
        if (from.Density != to.Density || from.Mass != to.Mass)
        {
            if (to.Density > 0) body.Density = to.Density;
            else body.Mass = to.Mass;
        }
        if (from.LinearDamping != to.LinearDamping) body.LinearDamping = to.LinearDamping;
        if (from.AngularDamping != to.AngularDamping) body.AngularDamping = to.AngularDamping;
        if (from.CollisionDetection != to.CollisionDetection) body.CollisionDetection = to.CollisionDetection;
        if (from.LockedAxes != to.LockedAxes) body.LockedAxes = to.LockedAxes;
        if (from.GravityScale != to.GravityScale) body.GravityScale = to.GravityScale;
        if (from.BuoyancyDensity != to.BuoyancyDensity) body.BuoyancyDensity = to.BuoyancyDensity;
        if (from.MaxLinearVelocity != to.MaxLinearVelocity) body.MaxLinearVelocity = to.MaxLinearVelocity;
        if (from.MaxAngularVelocity != to.MaxAngularVelocity) body.MaxAngularVelocity = to.MaxAngularVelocity;
        if (from.SleepThreshold != to.SleepThreshold) body.SleepThreshold = to.SleepThreshold;
        if ((from.SolverPositionIterations, from.SolverVelocityIterations) != (to.SolverPositionIterations, to.SolverVelocityIterations))
            body.SetSolverIterations(to.SolverPositionIterations, to.SolverVelocityIterations);
        if (from.CenterOfMassOffset != to.CenterOfMassOffset) body.CenterOfMassOffset = to.CenterOfMassOffset * scale;
        if (from.InertiaTensor != to.InertiaTensor && to.InertiaTensor is { } inertia) body.InertiaTensor = inertia;
        if (!body.IsKinematic) body.WakeUp();
        return true;
    }

    private static void Configure(PhysicsBody body, Node node, BodySettings settings, Vector3 scale)
    {
        body.Tag = node;
        body.Layer = settings.Layer;
        if (body.Colliders is [var collider])
        {
            if (settings.Offset != Vector3.Zero) collider.Offset = settings.Offset * scale;
            if (settings.OffsetRotation != Quaternion.Identity) collider.OffsetRotation = settings.OffsetRotation;
            (collider.Node, collider.Part, collider.Name) = (node, -1, node.Name);
        }
        if (body.IsDynamic)
        {
            if (settings.Density > 0) body.Density = settings.Density;
            else body.Mass = settings.Mass;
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
        if (body.Colliders.Count > 0) body.IsTrigger = settings.IsTrigger;
    }

    internal static ColliderShape Shape(Node? node, ColliderSettings settings, Vector3 scale, PhysicsWorld world) =>
        ColliderGeometry.Shape(node, settings, scale, world.Geometry, world.Decompose);

    public static PhysicsBody CreatePath(PhysicsWorld world, Node node, Func<Node, MeshData?> geometry)
    {
        var (scale, rotation, position) = Pose(node);
        var body = world.CreateStaticMesh(ColliderGeometry.Scaled(ColliderGeometry.Source(node, geometry), scale), position, rotation);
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
}
