using System.Numerics;

namespace Vultured.Physics;

/// <summary>
/// Collision geometry, described in the same terms as <see cref="MeshData"/> so a collider matches its mesh
/// with the same arguments. Every shape is centred on the body's origin; capsules, cylinders and cones have
/// their axis along Y.
/// </summary>
public abstract record ColliderShape
{
    /// <summary>Box with the given edge lengths.</summary>
    public sealed record Box(Vector3 Size) : ColliderShape;

    public sealed record Sphere(float Radius) : ColliderShape;

    /// <summary>Capsule along Y. <paramref name="Height"/> is the total height including both hemispheres, as in <see cref="MeshData.Capsule"/>.</summary>
    public sealed record Capsule(float Radius, float Height) : ColliderShape;

    /// <summary>Convex hull of the mesh's vertices. Concave meshes are wrapped, not followed: see <see cref="ConvexPieces"/>.</summary>
    public sealed record Convex(MeshData Mesh) : ColliderShape;

    /// <summary>
    /// Several convex hulls that act as one shape, so that a dynamic body can be hollow or branch.
    /// <see cref="ConvexDecomposition.Split"/> makes them from a mesh.
    /// </summary>
    public sealed record ConvexPieces(IReadOnlyList<MeshData> Hulls) : ColliderShape;

    /// <summary>
    /// The mesh's triangles as-is, so concave shapes such as roads and tunnels are followed exactly. Static bodies
    /// only (<see cref="PhysicsWorld.CreateStatic"/>); PhysX cannot simulate a dynamic triangle mesh. Rays and
    /// sweeps only hit the front (counter-clockwise) side of each triangle.
    /// </summary>
    public sealed record TriangleMesh(MeshData Mesh) : ColliderShape;

    public static ColliderShape Cylinder(float radius = 0.5f, float height = 1f) =>
        new Convex(MeshData.Cylinder(radius, height, segments: 24));

    public static ColliderShape Cone(float radius = 0.5f, float height = 1f) =>
        new Convex(MeshData.Cone(radius, height, segments: 24));
}
