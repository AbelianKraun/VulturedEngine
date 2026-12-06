using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured.Physics.Soft;

/// <summary>Placement and material of a <see cref="SoftBody"/>.</summary>
public sealed record SoftBodyOptions
{
    public Vector3 Position { get; init; }
    public Quaternion Rotation { get; init; } = Quaternion.Identity;

    /// <summary>Kilograms per cubic metre; each tetrahedron's mass is shared by its four corners.</summary>
    public float Density { get; init; } = 1000f;

    /// <summary>Edge compliance (m/N); larger is softer. 0 is as stiff as the substeps allow.</summary>
    public float EdgeCompliance { get; init; }

    /// <summary>Volume compliance (m³/N); 0 keeps each tetrahedron's volume as well as the substeps allow.</summary>
    public float VolumeCompliance { get; init; }
}

/// <summary>
/// A deformable solid on XPBD, after Müller's "Ten Minute Physics" soft bodies: a distance constraint on every
/// tetrahedron edge and a volume constraint on every tetrahedron. It renders through a skin: each vertex of a
/// visual mesh is bound to the tetrahedron that contains it (or the nearest one) by barycentric coordinates.
/// </summary>
public sealed class SoftBody : SoftObject
{
    private readonly int[] _tets;
    private readonly float[] _restVolume;

    private readonly int[] _skinTet;
    /// <summary>Barycentric weights of corners 1..3; corner 0 gets the rest.</summary>
    private readonly Vector3[] _skinWeights;
    private readonly uint[] _visualIndices;
    private readonly int[] _weld;
    private readonly Vector2[] _uvs;
    private readonly Vector3[] _renderPositions;
    private readonly Vector3[] _normals;
    private readonly Vector4[] _tangents;
    private readonly Vector3[] _scratch;

    private SoftBody(Vector3[] positions, float[] masses, int[] edges, int[] tets, SoftBodyOptions options, MeshData visual)
        : base(positions, masses, edges)
    {
        _tets = tets;
        _restVolume = new float[tets.Length / 4];
        for (var t = 0; t < _restVolume.Length; t++)
        {
            _restVolume[t] = TetMesh.Volume(positions, tets, 4 * t);
            RestVolume += _restVolume[t];
        }
        EdgeCompliance = options.EdgeCompliance;
        VolumeCompliance = options.VolumeCompliance;

        var count = visual.Vertices.Count;
        _visualIndices = visual.Indices.ToArray();
        _uvs = visual.Vertices.Select(v => v.TexCoord).ToArray();
        _weld = Weld(visual.Vertices);
        _skinTet = new int[count];
        _skinWeights = new Vector3[count];
        Embed(positions, tets, CollectionsMarshal.AsSpan(visual.Vertices), _skinTet, _skinWeights);
        _renderPositions = new Vector3[count];
        _normals = new Vector3[count];
        _tangents = new Vector4[count];
        _scratch = new Vector3[count];
    }

    public int TetrahedronCount => _tets.Length / 4;

    /// <summary>Sum of the tetrahedra's volumes when created, in cubic metres.</summary>
    public float RestVolume { get; }

    /// <inheritdoc cref="SoftBodyOptions.VolumeCompliance"/>
    public float VolumeCompliance { get; set; }

    /// <summary>Current total volume.</summary>
    public float Volume()
    {
        var sum = 0f;
        for (var t = 0; t < _tets.Length; t += 4) sum += TetMesh.Volume(X, _tets, t);
        return sum;
    }

    /// <summary>
    /// Builds a soft body from <paramref name="mesh"/>, moved and turned by the options. <paramref name="visual"/>
    /// is the render mesh in the tet mesh's own space (for example <c>MeshData.Sphere</c> over
    /// <see cref="TetMesh.Sphere"/>); without one the tet mesh's own surface is drawn.
    /// </summary>
    public static SoftBody Create(TetMesh mesh, SoftBodyOptions? options = null, MeshData? visual = null)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        options ??= new SoftBodyOptions();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.Density, 0f);
        visual ??= mesh.SurfaceMeshData();
        var rotation = Quaternion.Normalize(options.Rotation);

        var positions = new Vector3[mesh.Vertices.Length];
        for (var i = 0; i < positions.Length; i++) positions[i] = options.Position + Vector3.Transform(mesh.Vertices[i], rotation);
        var placed = new MeshData();
        foreach (var v in visual.Vertices)
            placed.Vertices.Add(v with { Position = options.Position + Vector3.Transform(v.Position, rotation) });
        placed.Indices.AddRange(visual.Indices);

        var tets = ConstraintOrder.Apply(mesh.Tetrahedra.ToArray(), 4, ConstraintOrder.ByColor(mesh.Tetrahedra, 4, positions.Length));
        var masses = new float[positions.Length];
        var edges = new List<int>();
        var seen = new HashSet<long>();
        for (var t = 0; t < tets.Length; t += 4)
        {
            var share = TetMesh.Volume(positions, tets, t) * options.Density / 4;
            for (var a = 0; a < 4; a++)
            {
                masses[tets[t + a]] += share;
                for (var b = a + 1; b < 4; b++)
                    if (seen.Add(Cloth.EdgeKey(tets[t + a], tets[t + b]))) edges.AddRange([tets[t + a], tets[t + b]]);
            }
        }
        return new SoftBody(positions, masses, edges.ToArray(), tets, options, placed);
    }

    public override MeshData CreateMeshData()
    {
        var data = new MeshData();
        CollectionsMarshal.SetCount(data.Vertices, _skinTet.Length);
        WriteVertices(CollectionsMarshal.AsSpan(data.Vertices), 1f);
        data.Indices.AddRange(_visualIndices);
        return data;
    }

    public override void WriteVertices(Span<Vertex> vertices, float alpha)
    {
        if (vertices.Length != _skinTet.Length)
            throw new ArgumentException($"Expected {_skinTet.Length} vertices, got {vertices.Length}.", nameof(vertices));
        for (var i = 0; i < _skinTet.Length; i++)
        {
            var t = 4 * _skinTet[i];
            var b = _skinWeights[i];
            _renderPositions[i] = Interpolated(_tets[t], alpha) * (1 - b.X - b.Y - b.Z)
                + Interpolated(_tets[t + 1], alpha) * b.X
                + Interpolated(_tets[t + 2], alpha) * b.Y
                + Interpolated(_tets[t + 3], alpha) * b.Z;
        }
        SurfaceFrames.Compute(_renderPositions, _uvs, _visualIndices, _normals, _tangents, _scratch, _weld);
        for (var i = 0; i < vertices.Length; i++)
            vertices[i] = new Vertex(_renderPositions[i], _normals[i], _uvs[i], _tangents[i]);
    }

    internal override void SolveConstraints(float h)
    {
        SolveEdges(h);
        SolveVolumes(h);
    }

    /// <summary>C = V − V₀ per tetrahedron; ∇ₓ₃V = (x₁−x₀)×(x₂−x₀)/6 and its cyclic versions, ∇ₓ₀V = −(the other three).</summary>
    private void SolveVolumes(float h)
    {
        var alphaTilde = VolumeCompliance / (h * h);
        var x = X;
        var w = W;
        var tets = _tets;
        for (var t = 0; t < _restVolume.Length; t++)
        {
            int i0 = tets[4 * t], i1 = tets[4 * t + 1], i2 = tets[4 * t + 2], i3 = tets[4 * t + 3];
            var x0 = x[i0];
            Vector3 d1 = x[i1] - x0, d2 = x[i2] - x0, d3 = x[i3] - x0;
            var g1 = Vector3.Cross(d2, d3) * (1f / 6);
            var g2 = Vector3.Cross(d3, d1) * (1f / 6);
            var g3 = Vector3.Cross(d1, d2) * (1f / 6);
            var g0 = -(g1 + g2 + g3);
            float w0 = w[i0], w1 = w[i1], w2 = w[i2], w3 = w[i3];
            var wSum = w0 * g0.LengthSquared() + w1 * g1.LengthSquared() + w2 * g2.LengthSquared() + w3 * g3.LengthSquared();
            if (wSum == 0) continue;
            var volume = Vector3.Dot(g3, d3);
            var lambda = -(volume - _restVolume[t]) / (wSum + alphaTilde);
            x[i0] += g0 * (lambda * w0);
            x[i1] += g1 * (lambda * w1);
            x[i2] += g2 * (lambda * w2);
            x[i3] += g3 * (lambda * w3);
        }
    }

    /// <summary>Maps each vertex to the first one at the same place with the same normal: copies made for texture seams and poles.</summary>
    private static int[] Weld(List<Vertex> vertices)
    {
        var first = new Dictionary<(Vector3, Vector3), int>();
        var weld = new int[vertices.Count];
        for (var i = 0; i < weld.Length; i++)
        {
            // Rounded, since generators place seam and pole copies with float noise (sin π is not 0).
            var key = (Vector3.Round(vertices[i].Position * 1e5f), Vector3.Round(vertices[i].Normal * 1e3f));
            weld[i] = first.TryAdd(key, i) ? i : first[key];
        }
        return weld;
    }

    /// <summary>
    /// Binds each point to the tetrahedron whose barycentric coordinates are least negative: the one containing
    /// it, or the nearest by that measure for points just outside (a stepped lattice under a smooth skin).
    /// </summary>
    private static void Embed(Vector3[] x, int[] tets, ReadOnlySpan<Vertex> points, int[] tetOf, Vector3[] weights)
    {
        var count = tets.Length / 4;
        var inverse = new Matrix4x4[count];
        for (var t = 0; t < count; t++)
        {
            var x0 = x[tets[4 * t]];
            Vector3 c1 = x[tets[4 * t + 1]] - x0, c2 = x[tets[4 * t + 2]] - x0, c3 = x[tets[4 * t + 3]] - x0;
            // Rows hold the edge vectors, so p · M = Σ bₖcₖ with System.Numerics' row-vector convention.
            var basis = new Matrix4x4(c1.X, c1.Y, c1.Z, 0, c2.X, c2.Y, c2.Z, 0, c3.X, c3.Y, c3.Z, 0, 0, 0, 0, 1);
            Matrix4x4.Invert(basis, out inverse[t]);
        }
        for (var i = 0; i < points.Length; i++)
        {
            var p = points[i].Position;
            var best = float.MinValue;
            for (var t = 0; t < count; t++)
            {
                var b = Vector3.Transform(p - x[tets[4 * t]], inverse[t]);
                var worst = MathF.Min(MathF.Min(b.X, b.Y), MathF.Min(b.Z, 1 - b.X - b.Y - b.Z));
                if (worst <= best) continue;
                best = worst;
                tetOf[i] = t;
                weights[i] = b;
                if (worst >= 0) break;
            }
        }
    }
}
