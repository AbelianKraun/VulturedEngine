using System.Numerics;

namespace Vultured.Physics.Soft;

/// <summary>
/// Per-frame normals and tangents of a deforming triangle list, computed the same way as
/// <see cref="MeshData.ComputeNormals"/> and <see cref="MeshData.ComputeTangents"/> but into caller-owned arrays.
/// </summary>
internal static class SurfaceFrames
{
    /// <param name="normals">Area-weighted vertex normals, overwritten.</param>
    /// <param name="tangents">Tangent along +U with handedness in W, overwritten.</param>
    /// <param name="alongV">Scratch, one per vertex.</param>
    /// <param name="weld">
    /// Optional: for each vertex, the vertex whose normal it shares. Copies split only for texture seams or at a
    /// pole then shade as one smooth surface, and a copy no triangle uses still gets a normal.
    /// </param>
    public static void Compute(ReadOnlySpan<Vector3> positions, ReadOnlySpan<Vector2> uvs, ReadOnlySpan<uint> indices,
        Span<Vector3> normals, Span<Vector4> tangents, Span<Vector3> alongV, ReadOnlySpan<int> weld = default)
    {
        normals.Clear();
        alongV.Clear();
        tangents.Clear(); // xyz accumulate the U direction, finished below
        for (var i = 0; i + 2 < indices.Length; i += 3)
        {
            int a = (int)indices[i], b = (int)indices[i + 1], c = (int)indices[i + 2];
            var edge1 = positions[b] - positions[a];
            var edge2 = positions[c] - positions[a];
            var face = Vector3.Cross(edge1, edge2);
            if (weld.IsEmpty)
            {
                normals[a] += face;
                normals[b] += face;
                normals[c] += face;
            }
            else
            {
                normals[weld[a]] += face;
                normals[weld[b]] += face;
                normals[weld[c]] += face;
            }

            var uv1 = uvs[b] - uvs[a];
            var uv2 = uvs[c] - uvs[a];
            var determinant = uv1.X * uv2.Y - uv2.X * uv1.Y;
            if (MathF.Abs(determinant) < 1e-12f) continue;
            var inverse = 1f / determinant;
            var tangent = (edge1 * uv2.Y - edge2 * uv1.Y) * inverse;
            var increasingV = (edge2 * uv1.X - edge1 * uv2.X) * inverse;
            var t4 = new Vector4(tangent, 0);
            tangents[a] += t4;
            tangents[b] += t4;
            tangents[c] += t4;
            alongV[a] += increasingV;
            alongV[b] += increasingV;
            alongV[c] += increasingV;
        }

        for (var i = 0; i < normals.Length; i++)
        {
            var lengthSquared = normals[i].LengthSquared();
            normals[i] = lengthSquared > 1e-24f ? normals[i] / MathF.Sqrt(lengthSquared) : Vector3.UnitY;
        }
        // weld[i] names a vertex that welds to itself, so one pass finishes every copy.
        if (!weld.IsEmpty)
            for (var i = 0; i < normals.Length; i++) normals[i] = normals[weld[i]];

        for (var i = 0; i < normals.Length; i++)
        {
            var n = normals[i];
            var sum = new Vector3(tangents[i].X, tangents[i].Y, tangents[i].Z);
            var t = sum - n * Vector3.Dot(n, sum);
            var tLengthSquared = t.LengthSquared();
            if (tLengthSquared < 1e-24f)
            {
                var axis = MathF.Abs(n.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
                tangents[i] = new Vector4(Vector3.Normalize(Vector3.Cross(axis, n)), 1);
                continue;
            }
            t /= MathF.Sqrt(tLengthSquared);
            // The bitangent points towards decreasing V, as in MeshData.ComputeTangents.
            var handedness = Vector3.Dot(Vector3.Cross(n, t), -alongV[i]) < 0 ? -1f : 1f;
            tangents[i] = new Vector4(t, handedness);
        }
    }
}
