using System.Numerics;
using System.Runtime.CompilerServices;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

/// <summary>One world-space segment of a debug wireframe.</summary>
public readonly record struct DebugLine(Vector3 From, Vector3 To);

/// <summary>
/// Wireframe description of colliders and joint anchors as plain line segments in world space. Feed them to DebugDraw or an editor overlay.
/// </summary>
public static class PhysicsDebugDraw
{
    private const int CircleSegments = 24;
    private static readonly ConditionalWeakTable<ColliderShape, DebugLine[]> Hulls = new();

    /// <summary>Appends the outline of every shape of every body, plus a frame cross for every joint.</summary>
    public static void AddWorld(PhysicsWorld world, List<DebugLine> lines)
    {
        foreach (var body in world.Bodies) AddBody(body, lines);
        foreach (var joint in world.Joints) AddJoint(joint, lines);
    }

    public static void AddBody(PhysicsBody body, List<DebugLine> lines)
    {
        if (body.IsDestroyed) return;
        foreach (var collider in body.Colliders) AddCollider(collider, lines);
    }

    public static unsafe void AddCollider(PhysicsCollider collider, List<DebugLine> lines)
    {
        if (collider.IsDestroyed || !collider.Enabled) return;
        var body = collider.Body;
        var rotation = body.Rotation * collider.OffsetRotation;
        var center = body.Position + Vector3.Transform(collider.Offset, body.Rotation);
        var hull = collider.Shape is ColliderShape.Convex or ColliderShape.ConvexPieces ? Hulls.GetValue(collider.Shape, _ =>
        {
            var edges = new List<DebugLine>();
            foreach (PxShape* native in collider.Natives) edges.AddRange(HullEdges(((PxConvexMeshGeometry*)PxShape_getGeometry(native))->convexMesh));
            return edges.ToArray();
        }) : null;
        AddShape(collider.Shape, center, rotation, lines, hull);
    }

    /// <summary>Appends a collider outline at a world-space pose without creating a physics actor.</summary>
    public static void AddShape(ColliderShape shape, Vector3 center, Quaternion rotation, List<DebugLine> lines,
        IReadOnlyList<DebugLine>? meshOutline = null)
    {
        void Line(Vector3 a, Vector3 b) =>
            lines.Add(new DebugLine(center + Vector3.Transform(a, rotation), center + Vector3.Transform(b, rotation)));

        if (meshOutline is not null)
        {
            foreach (var edge in meshOutline) Line(edge.From, edge.To);
            return;
        }

        switch (shape)
        {
            case ColliderShape.Box { Size: var size }:
                AddBox(size * 0.5f, Line);
                break;
            case ColliderShape.Sphere { Radius: var radius }:
                AddCircle(Vector3.Zero, Vector3.UnitX, Vector3.UnitY, radius, Line);
                AddCircle(Vector3.Zero, Vector3.UnitY, Vector3.UnitZ, radius, Line);
                AddCircle(Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, radius, Line);
                break;
            case ColliderShape.Capsule { Radius: var radius, Height: var height }:
                AddCapsule(radius, MathF.Max(0f, height / 2 - radius), Line);
                break;
            case ColliderShape.Convex convex:
                AddMeshEdges(convex.Mesh, Line);
                break;
            case ColliderShape.ConvexPieces pieces:
                foreach (var hull in pieces.Hulls)
                    foreach (var edge in HullOutline(hull)) Line(edge.From, edge.To);
                break;
            case ColliderShape.TriangleMesh triangles:
                AddMeshEdges(triangles.Mesh, Line);
                break;
        }
    }

    /// <summary>The edges of a convex hull, without those between two triangles of one flat side.</summary>
    internal static DebugLine[] HullOutline(MeshData hull)
    {
        var edges = new Dictionary<(Vector3, Vector3), Vector3>();
        var lines = new List<DebugLine>();
        for (var index = 0; index + 2 < hull.Indices.Count; index += 3)
        {
            var (a, b, c) = (At(index), At(index + 1), At(index + 2));
            var normal = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            foreach (var (from, to) in new[] { (a, b), (b, c), (c, a) })
                if (!edges.Remove((to, from), out var other)) edges[(from, to)] = normal;
                else if (!(Vector3.Dot(other, normal) > 0.9999f)) lines.Add(new(from, to));
        }
        lines.AddRange(edges.Keys.Select(edge => new DebugLine(edge.Item1, edge.Item2)));
        return [.. lines];

        Vector3 At(int index) => hull.Vertices[(int)hull.Indices[index]].Position;
    }

    internal static unsafe DebugLine[] MeshOutline(ColliderShape shape)
    {
        if (shape is ColliderShape.Convex convex && PhysicsWorld.IsNativeAvailable)
        {
            try
            {
                using var world = new PhysicsWorld();
                var hull = world.CookConvex(convex.Mesh);
                try { return HullEdges(hull); }
                finally { PxConvexMesh_release_mut(hull); }
            }
            catch (Exception error) when (error is PhysicsUnavailableException or ArgumentException or InvalidOperationException)
            {
                Log.Warning($"Convex collider preview: {error.Message}");
            }
        }
        var lines = new List<DebugLine>();
        AddShape(shape, Vector3.Zero, Quaternion.Identity, lines);
        return lines.ToArray();
    }

    private static unsafe DebugLine[] HullEdges(PxConvexMesh* hull)
    {
        var points = PxConvexMesh_getVertices(hull);
        var indices = PxConvexMesh_getIndexBuffer(hull);
        var count = PxConvexMesh_getNbPolygons(hull);
        var seen = new HashSet<(byte, byte)>();
        var lines = new List<DebugLine>();
        for (uint face = 0; face < count; face++)
        {
            PxHullPolygon polygon;
            if (!PxConvexMesh_getPolygonData(hull, face, &polygon)) continue;
            for (var i = 0; i < polygon.mNbVerts; i++)
            {
                var a = indices[polygon.mIndexBase + i];
                var b = indices[polygon.mIndexBase + (i + 1) % polygon.mNbVerts];
                if (seen.Add(a < b ? (a, b) : (b, a))) lines.Add(new(points[a], points[b]));
            }
        }
        return lines.ToArray();
    }

    /// <summary>A short axis cross at each anchor (X is the joint axis, drawn longer) and a line joining the two anchors.</summary>
    public static void AddJoint(PhysicsJoint joint, List<DebugLine> lines)
    {
        if (joint.IsDestroyed) return;
        var a = ToWorld(joint.BodyA, joint.Frames.A);
        var b = ToWorld(joint.BodyB, joint.Frames.B);
        AddAxes(a, lines);
        AddAxes(b, lines);
        lines.Add(new DebugLine(a.Position, b.Position));
    }

    private static JointFrame ToWorld(PhysicsBody? body, JointFrame local) => body is null
        ? local
        : new JointFrame(body.Position + Vector3.Transform(local.Position, body.Rotation), body.Rotation * local.Rotation);

    private static void AddAxes(JointFrame frame, List<DebugLine> lines)
    {
        lines.Add(new DebugLine(frame.Position, frame.Position + Vector3.Transform(Vector3.UnitX * 0.3f, frame.Rotation)));
        lines.Add(new DebugLine(frame.Position, frame.Position + Vector3.Transform(Vector3.UnitY * 0.15f, frame.Rotation)));
        lines.Add(new DebugLine(frame.Position, frame.Position + Vector3.Transform(Vector3.UnitZ * 0.15f, frame.Rotation)));
    }

    private static void AddBox(Vector3 h, Action<Vector3, Vector3> line)
    {
        foreach (var s in new[] { -1f, 1f })
        foreach (var t in new[] { -1f, 1f })
        {
            line(new Vector3(s * h.X, t * h.Y, -h.Z), new Vector3(s * h.X, t * h.Y, h.Z));
            line(new Vector3(s * h.X, -h.Y, t * h.Z), new Vector3(s * h.X, h.Y, t * h.Z));
            line(new Vector3(-h.X, s * h.Y, t * h.Z), new Vector3(h.X, s * h.Y, t * h.Z));
        }
    }

    private static void AddCircle(Vector3 center, Vector3 u, Vector3 v, float radius, Action<Vector3, Vector3> line, float from = 0f, float to = MathF.Tau)
    {
        var count = Math.Max(1, (int)MathF.Ceiling(CircleSegments * (to - from) / MathF.Tau));
        var previous = center + radius * (MathF.Cos(from) * u + MathF.Sin(from) * v);
        for (var i = 1; i <= count; i++)
        {
            var t = from + (to - from) * i / count;
            var next = center + radius * (MathF.Cos(t) * u + MathF.Sin(t) * v);
            line(previous, next);
            previous = next;
        }
    }

    private static void AddCapsule(float radius, float halfStraight, Action<Vector3, Vector3> line)
    {
        var top = Vector3.UnitY * halfStraight;
        var bottom = -top;
        AddCircle(top, Vector3.UnitX, Vector3.UnitZ, radius, line);
        AddCircle(bottom, Vector3.UnitX, Vector3.UnitZ, radius, line);
        foreach (var side in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
            line(top + side * radius, bottom + side * radius);
        // Hemisphere arcs in the two planes holding the axis.
        AddCircle(top, Vector3.UnitX, Vector3.UnitY, radius, line, 0f, MathF.PI);
        AddCircle(top, Vector3.UnitZ, Vector3.UnitY, radius, line, 0f, MathF.PI);
        AddCircle(bottom, Vector3.UnitX, -Vector3.UnitY, radius, line, 0f, MathF.PI);
        AddCircle(bottom, Vector3.UnitZ, -Vector3.UnitY, radius, line, 0f, MathF.PI);
    }

    /// <summary>The source mesh's triangle edges, each drawn once. This is the mesh the hull was cooked from, not the hull itself.</summary>
    private static void AddMeshEdges(MeshData mesh, Action<Vector3, Vector3> line)
    {
        var seen = new HashSet<(Vector3, Vector3)>();
        for (var i = 0; i + 2 < mesh.Indices.Count; i += 3)
        for (var e = 0; e < 3; e++)
        {
            var p = mesh.Vertices[(int)mesh.Indices[i + e]].Position;
            var q = mesh.Vertices[(int)mesh.Indices[i + (e + 1) % 3]].Position;
            var key = p.GetHashCode() <= q.GetHashCode() ? (p, q) : (q, p);
            if (seen.Add(key)) line(p, q);
        }
    }
}
