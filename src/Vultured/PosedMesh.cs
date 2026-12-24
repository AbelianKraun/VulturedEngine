using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>A skinned mesh where its bones hold it: what a ray meets in the picture, not the shape it was modelled in.</summary>
/// <param name="Box">The box around the pose in the space of <paramref name="World"/>.</param>
internal readonly record struct PosedMesh(MeshData Data, SkinPose Pose, Aabb Box, Matrix4x4 World)
{
    /// <summary>The box a Mesh Renderer draws in and the matrix that places it, in its pose when it is skinned.</summary>
    public static (Aabb Box, Matrix4x4 World)? Place(Node node)
    {
        if (node.MeshRenderer is not { Mesh: { } mesh } renderer) return null;
        return Of(node, renderer, mesh) is { } posed ? (posed.Box, posed.World) : (mesh.LocalBox, node.WorldMatrix);
    }

    public static PosedMesh? Of(Node node, MeshRenderer renderer, Mesh mesh) =>
        renderer is { Skin: { } pose, IsSimulated: false } && mesh is { SkinBounds: { } bounds, Source: { } data } && bounds.RequiredJoints <= pose.JointMatrices.Length
            ? new(data, pose, bounds.Box(pose.JointMatrices, Matrix4x4.Identity), renderer.SkinSpace?.WorldMatrix ?? node.WorldMatrix) : null;

    /// <summary>
    /// The nearest triangle along a ray in the space of <see cref="World"/>. It poses every vertex: a pick can afford that,
    /// while shots at a crowd belong to its hitboxes.
    /// </summary>
    public bool Raycast(in Ray ray, float maxDistance, bool cullBackFaces, out MeshRayHit hit)
    {
        hit = default;
        if (!ray.Intersects(Box, out var enter, out _) || enter > maxDistance) return false;
        var vertices = CollectionsMarshal.AsSpan(Data.Vertices);
        var weights = CollectionsMarshal.AsSpan(Data.SkinWeights);
        var indices = CollectionsMarshal.AsSpan(Data.Indices);
        var joints = Pose.JointMatrices;
        var points = ArrayPool<Vector3>.Shared.Rent(vertices.Length);
        for (var index = 0; index < vertices.Length; index++) points[index] = Vector3.Transform(vertices[index].Position, Blend(joints, weights[index]));
        var (best, found, bestU, bestV) = (maxDistance, -1, 0f, 0f);
        for (var index = 0; index + 2 < indices.Length; index += 3)
            if (ray.Intersects(points[indices[index]], points[indices[index + 1]], points[indices[index + 2]], cullBackFaces, out var t, out var u, out var v) && t <= best)
                (best, found, bestU, bestV) = (t, index, u, v);
        if (found >= 0)
        {
            var share = new Vector3(1 - bestU - bestV, bestU, bestV);
            var (normal, uv) = (Vector3.Zero, Vector2.Zero);
            for (var corner = 0; corner < 3; corner++)
            {
                var id = (int)indices[found + corner];
                normal += Vector3.TransformNormal(vertices[id].Normal, Blend(joints, weights[id])) * share[corner];
                uv += vertices[id].TexCoord * share[corner];
            }
            var (a, b, c) = (points[indices[found]], points[indices[found + 1]], points[indices[found + 2]]);
            var face = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            hit = new(best, found / 3, share, ray.GetPoint(best), normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : face, face, uv,
                BackFace: Vector3.Dot(ray.Direction, face) > 0);
        }
        ArrayPool<Vector3>.Shared.Return(points);
        return found >= 0;
    }

    private static Matrix4x4 Blend(ReadOnlySpan<Matrix4x4> joints, in SkinWeights weights)
    {
        var sum = weights.Weights.X + weights.Weights.Y + weights.Weights.Z + weights.Weights.W;
        var blended = default(Matrix4x4);
        for (var slot = 0; slot < 4; slot++)
            if (weights.Weights[slot] > 0) blended += joints[weights.Joint(slot)] * (weights.Weights[slot] / sum);
        return blended;
    }
}
