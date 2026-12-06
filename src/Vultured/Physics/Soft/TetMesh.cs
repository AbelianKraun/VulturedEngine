using System.Numerics;

namespace Vultured.Physics.Soft;

/// <summary>
/// A tetrahedral mesh for <see cref="SoftBody"/>: vertices and four indices per tetrahedron, every one with
/// positive volume. The generators cut a lattice of cubes into six tetrahedra each along the cube's main diagonal
/// (Kuhn's subdivision), so neighbouring cubes share faces exactly; no external mesher is needed.
/// </summary>
public sealed class TetMesh
{
    private readonly Vector3[] _vertices;
    private readonly int[] _tets;

    /// <param name="tetrahedra">Four vertex indices per tetrahedron. Inverted ones are reoriented; flat ones are rejected.</param>
    public TetMesh(Vector3[] vertices, int[] tetrahedra)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        ArgumentNullException.ThrowIfNull(tetrahedra);
        if (tetrahedra.Length == 0 || tetrahedra.Length % 4 != 0)
            throw new ArgumentException("Expected four indices per tetrahedron.", nameof(tetrahedra));
        _vertices = (Vector3[])vertices.Clone();
        _tets = (int[])tetrahedra.Clone();
        for (var t = 0; t < _tets.Length; t += 4)
        {
            for (var k = 0; k < 4; k++)
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)_tets[t + k], (uint)vertices.Length, nameof(tetrahedra));
            var volume = Volume(_vertices, _tets, t);
            if (!float.IsFinite(volume) || MathF.Abs(volume) < 1e-12f)
                throw new ArgumentException($"Tetrahedron {t / 4} needs a finite, nonzero volume.", nameof(tetrahedra));
            if (volume < 0) (_tets[t + 2], _tets[t + 3]) = (_tets[t + 3], _tets[t + 2]);
        }
    }

    public ReadOnlySpan<Vector3> Vertices => _vertices;

    /// <summary>Four vertex indices per tetrahedron, ordered so <see cref="Volume"/> is positive.</summary>
    public ReadOnlySpan<int> Tetrahedra => _tets;

    public int TetrahedronCount => _tets.Length / 4;

    /// <summary>Box of the given size centred on the origin, <paramref name="cells"/> cubes along its longest side.</summary>
    public static TetMesh Box(Vector3 size, int cells = 6)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cells, 1);
        if (size.X <= 0 || size.Y <= 0 || size.Z <= 0) throw new ArgumentOutOfRangeException(nameof(size), "Every side must be positive.");
        var longest = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
        var counts = new Vector3(size.X, size.Y, size.Z) / longest * cells;
        int nx = Math.Max(1, (int)MathF.Round(counts.X)), ny = Math.Max(1, (int)MathF.Round(counts.Y)), nz = Math.Max(1, (int)MathF.Round(counts.Z));
        return Lattice(nx, ny, nz, size / new Vector3(nx, ny, nz), -size / 2, static _ => true);
    }

    /// <summary>
    /// Ball of roughly <paramref name="radius"/> centred on the origin: the lattice cubes whose centres lie inside,
    /// <paramref name="cellsAcross"/> per diameter. The surface is stepped, so render it through a smooth skin
    /// (<see cref="SoftBody.Create"/> with <c>MeshData.Sphere</c>).
    /// </summary>
    public static TetMesh Sphere(float radius, int cellsAcross = 8)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(radius, 0f);
        ArgumentOutOfRangeException.ThrowIfLessThan(cellsAcross, 2);
        var cell = 2 * radius / cellsAcross;
        var origin = new Vector3(-radius);
        var limit = radius * radius;
        return Lattice(cellsAcross, cellsAcross, cellsAcross, new Vector3(cell), origin,
            center => (center - origin - new Vector3(radius)).LengthSquared() <= limit);
    }

    /// <summary>Signed volume of tetrahedron starting at index <paramref name="first"/> of <paramref name="tets"/>.</summary>
    internal static float Volume(ReadOnlySpan<Vector3> x, ReadOnlySpan<int> tets, int first)
    {
        var x0 = x[tets[first]];
        return Vector3.Dot(Vector3.Cross(x[tets[first + 1]] - x0, x[tets[first + 2]] - x0), x[tets[first + 3]] - x0) / 6f;
    }

    /// <summary>Total volume, the sum over the tetrahedra.</summary>
    public float TotalVolume()
    {
        var sum = 0f;
        for (var t = 0; t < _tets.Length; t += 4) sum += Volume(_vertices, _tets, t);
        return sum;
    }

    /// <summary>
    /// The boundary as a mesh: every tetrahedron face no other tetrahedron shares, wound outwards. Vertices are
    /// split by the axis the face mostly points along, so a box keeps sharp edges and each side gets its own
    /// planar texture coordinates over the mesh's bounds.
    /// </summary>
    public MeshData SurfaceMeshData()
    {
        var faces = new Dictionary<(int, int, int), (int A, int B, int C)>();
        for (var t = 0; t < _tets.Length; t += 4)
        for (var k = 0; k < 4; k++)
        {
            // Face opposite corner k, wound so its normal points away from that corner.
            int a = _tets[t + FaceCorners[k, 0]], b = _tets[t + FaceCorners[k, 1]], c = _tets[t + FaceCorners[k, 2]];
            var key = SortedKey(a, b, c);
            if (!faces.Remove(key)) faces[key] = (a, b, c);
        }

        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var v in _vertices)
        {
            min = Vector3.Min(min, v);
            max = Vector3.Max(max, v);
        }
        var extent = Vector3.Max(max - min, new Vector3(1e-6f));

        var data = new MeshData();
        var remap = new Dictionary<(int Vertex, int Side), uint>();
        foreach (var (a, b, c) in faces.Values)
        {
            var normal = Vector3.Cross(_vertices[b] - _vertices[a], _vertices[c] - _vertices[a]);
            var side = DominantSide(normal);
            foreach (var vertex in (ReadOnlySpan<int>)[a, b, c])
            {
                if (!remap.TryGetValue((vertex, side), out var index))
                {
                    index = (uint)data.Vertices.Count;
                    remap[(vertex, side)] = index;
                    var p = (_vertices[vertex] - min) / extent;
                    var uv = (side / 2) switch { 0 => new Vector2(p.Z, 1 - p.Y), 1 => new Vector2(p.X, p.Z), _ => new Vector2(p.X, 1 - p.Y) };
                    data.Vertices.Add(new Vertex(_vertices[vertex], Vector3.UnitY, uv, new Vector4(1, 0, 0, 1)));
                }
                data.Indices.Add(index);
            }
        }
        data.ComputeNormals();
        data.ComputeTangents();
        return data;
    }

    // Corners of the face opposite each corner, wound outwards for a positive tetrahedron.
    private static readonly int[,] FaceCorners = { { 1, 2, 3 }, { 0, 3, 2 }, { 0, 1, 3 }, { 0, 2, 1 } };

    private static (int, int, int) SortedKey(int a, int b, int c)
    {
        if (a > b) (a, b) = (b, a);
        if (b > c) (b, c) = (c, b);
        if (a > b) (a, b) = (b, a);
        return (a, b, c);
    }

    /// <summary>0..5 for +X, -X, +Y, -Y, +Z, -Z.</summary>
    private static int DominantSide(Vector3 n)
    {
        var abs = Vector3.Abs(n);
        if (abs.X >= abs.Y && abs.X >= abs.Z) return n.X >= 0 ? 0 : 1;
        if (abs.Y >= abs.Z) return n.Y >= 0 ? 2 : 3;
        return n.Z >= 0 ? 4 : 5;
    }

    /// <summary>A lattice of nx × ny × nz cubes from <paramref name="origin"/>, keeping the cubes whose centre passes <paramref name="keep"/>.</summary>
    private static TetMesh Lattice(int nx, int ny, int nz, Vector3 cell, Vector3 origin, Func<Vector3, bool> keep)
    {
        int Index(int i, int j, int k) => (k * (ny + 1) + j) * (nx + 1) + i;
        var used = new int[(nx + 1) * (ny + 1) * (nz + 1)];
        Array.Fill(used, -1);
        var vertices = new List<Vector3>();
        var tets = new List<int>();
        Span<int> corner = stackalloc int[4];
        for (var k = 0; k < nz; k++)
        for (var j = 0; j < ny; j++)
        for (var i = 0; i < nx; i++)
        {
            if (!keep(origin + new Vector3(i + 0.5f, j + 0.5f, k + 0.5f) * cell)) continue;
            // Kuhn: one tetrahedron per order of stepping along the three axes from corner (0,0,0) to (1,1,1).
            foreach (var (first, second) in AxisOrders)
            {
                var step = (i, j, k);
                for (var c = 0; c < 4; c++)
                {
                    if (c == 1) step = Advance(step, first);
                    else if (c == 2) step = Advance(step, second);
                    else if (c == 3) step = (i + 1, j + 1, k + 1);
                    var lattice = Index(step.Item1, step.Item2, step.Item3);
                    if (used[lattice] < 0)
                    {
                        used[lattice] = vertices.Count;
                        vertices.Add(origin + new Vector3(step.Item1, step.Item2, step.Item3) * cell);
                    }
                    corner[c] = used[lattice];
                }
                tets.AddRange(corner);
            }
        }
        if (tets.Count == 0) throw new ArgumentException("The shape is too small for its lattice; use more cells.");
        return new TetMesh(vertices.ToArray(), tets.ToArray());
    }

    private static readonly (int First, int Second)[] AxisOrders = [(0, 1), (0, 2), (1, 0), (1, 2), (2, 0), (2, 1)];

    private static (int, int, int) Advance((int I, int J, int K) p, int axis) => axis switch
    {
        0 => (p.I + 1, p.J, p.K),
        1 => (p.I, p.J + 1, p.K),
        _ => (p.I, p.J, p.K + 1),
    };
}
