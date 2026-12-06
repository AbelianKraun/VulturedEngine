using System.Numerics;

namespace Vultured;

internal static class OceanGrid
{
    internal const int HalfWidth = 32;
    internal const float NearSpacing = 0.5f;
    internal const int Levels = 10;

    internal static MeshData Create(uint[] indexCounts)
    {
        var mesh = new MeshData();
        for (var level = 0; level < Levels; level++)
        {
            var spacing = NearSpacing * (1 << level);
            var first = (uint)mesh.Vertices.Count;
            for (var z = -HalfWidth; z <= HalfWidth; z++)
            for (var x = -HalfWidth; x <= HalfWidth; x++)
                mesh.Vertices.Add(new Vertex(new Vector3(x * spacing, 0, z * spacing),
                    Vector3.UnitY, default, new Vector4(1, 0, 0, 1)));

            for (var z = -HalfWidth; z < HalfWidth; z++)
            for (var x = -HalfWidth; x < HalfWidth; x++)
            {
                if (level > 0 && x >= -HalfWidth / 2 && x < HalfWidth / 2
                    && z >= -HalfWidth / 2 && z < HalfWidth / 2) continue;
                var a = first + EdgeIndex(x, z);
                var b = first + EdgeIndex(x, z + 1);
                var c = first + EdgeIndex(x + 1, z);
                var d = first + EdgeIndex(x + 1, z + 1);
                // At the positive corner, the collapsed edge makes a, b and c collinear.
                // Split through a-d so that the interior vertex remains on both triangles.
                if (x == HalfWidth - 1 && z == HalfWidth - 1)
                {
                    mesh.Indices.AddRange([a, b, d, a, d, c]);
                    continue;
                }
                if (b == c) continue;
                if (a != b && a != c) mesh.Indices.AddRange([a, b, c]);
                if (d != b && d != c) mesh.Indices.AddRange([c, b, d]);
            }
            indexCounts[level] = (uint)mesh.Indices.Count;
        }
        return mesh;
    }

    // Merge every second outer-edge vertex into its neighbour to match the next ring.
    private static uint EdgeIndex(int x, int z)
    {
        if (Math.Abs(z) == HalfWidth) x &= ~1;
        if (Math.Abs(x) == HalfWidth) z &= ~1;
        return (uint)((z + HalfWidth) * (2 * HalfWidth + 1) + x + HalfWidth);
    }
}
