using System.Numerics;

namespace Vultured;

/// <summary>How far a mesh's texture coordinates move per unit of its surface, which tells the mip level it shows.</summary>
internal static class MeshTexelDensity
{
    private const int Samples = 4096;
    /// <summary>The share of the surface that may be stretched further than the answer: seams and poles say little about the rest.</summary>
    private const float Ignored = 0.02f;

    /// <summary>
    /// Texture sizes per unit of the mesh, where and in the direction that it is stretched most. 0 when no triangle has
    /// texture coordinates to go by.
    /// </summary>
    internal static float Of(MeshData mesh)
    {
        var triangles = mesh.Indices.Count / 3;
        if (triangles == 0) return 0;
        var step = Math.Max(1, triangles / Samples);
        var found = new List<(float Density, float Area)>(Math.Min(triangles, Samples + 1));
        var total = 0f;
        for (var triangle = 0; triangle < triangles; triangle += step)
        {
            var (a, b, c) = (Vertex(0), Vertex(1), Vertex(2));
            var (e1, e2) = (b.Position - a.Position, c.Position - a.Position);
            var area = Vector3.Cross(e1, e2).Length();
            var length = e1.Length();
            if (!(area > 1e-12f) || !(length > 0)) continue;
            // The triangle flattened into its own plane, and the matrix from there to the texture.
            var x = Vector3.Dot(e2, e1 / length);
            var y = area / length;
            var (t1, t2) = (b.TexCoord - a.TexCoord, c.TexCoord - a.TexCoord);
            var along = t1 / length;
            var across = (t2 - along * x) / y;
            var density = TextureBudget.LeastStretch(along.X, across.X, along.Y, across.Y);
            if (!float.IsFinite(density) || density <= 0) continue;
            found.Add((density, area));
            total += area;

            Vertex Vertex(int corner) => mesh.Vertices[(int)mesh.Indices[triangle * 3 + corner]];
        }
        if (found.Count == 0) return 0;
        found.Sort(static (left, right) => left.Density.CompareTo(right.Density));
        var passed = 0f;
        foreach (var (density, area) in found)
            if ((passed += area) > total * Ignored) return density;
        return found[^1].Density;
    }
}
