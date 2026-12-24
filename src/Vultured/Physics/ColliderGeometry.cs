using System.Numerics;

namespace Vultured.Physics;

/// <summary>The geometry that the settings of a shape describe at the scale of their node.</summary>
internal static class ColliderGeometry
{
    public static ColliderShape Shape(Node? node, ColliderSettings settings, Vector3 scale, Func<Node, MeshData?> geometry,
        Func<MeshData, ConvexDecompositionSettings?, IReadOnlyList<MeshData>> decompose)
    {
        var extent = Vector3.Abs(scale);
        var radius = settings.Radius * ColliderFit.RadiusScale(settings.Shape, extent);
        return settings.Shape switch
        {
            BodyShape.Box => new ColliderShape.Box(settings.BoxSize * extent),
            BodyShape.Sphere => new ColliderShape.Sphere(radius),
            BodyShape.Capsule => new ColliderShape.Capsule(radius, MathF.Max(2 * radius, settings.Height * extent.Y)),
            BodyShape.ConvexMesh => new ColliderShape.Convex(Scaled(Source(node, geometry), scale)),
            BodyShape.TriangleMesh => new ColliderShape.TriangleMesh(Scaled(Source(node, geometry), scale)),
            BodyShape.ConvexPieces => new ColliderShape.ConvexPieces([.. decompose(Source(node, geometry), settings.Decomposition).Select(hull => Scaled(hull, scale))]),
            _ => throw new ArgumentOutOfRangeException(nameof(settings), $"A collider cannot have the shape {settings.Shape}."),
        };
    }

    public static MeshData Source(Node? node, Func<Node, MeshData?> geometry) => (node is null ? null : geometry(node))
        ?? throw new InvalidOperationException(node is null ? "A body without a node has no mesh for its collider." : $"Node '{node.Name}' has no CPU mesh for its collider.");

    public static MeshData Scaled(MeshData source, Vector3 scale)
    {
        var mesh = new MeshData();
        foreach (var vertex in source.Vertices) mesh.Vertices.Add(vertex with { Position = vertex.Position * scale });
        mesh.Indices.AddRange(source.Indices);
        if (scale.X * scale.Y * scale.Z < 0)
            for (var index = 0; index < mesh.Indices.Count; index += 3)
                (mesh.Indices[index + 1], mesh.Indices[index + 2]) = (mesh.Indices[index + 2], mesh.Indices[index + 1]);
        return mesh;
    }
}
