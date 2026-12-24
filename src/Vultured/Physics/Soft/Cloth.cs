using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured.Physics.Soft;

/// <summary>
/// A rectangular cloth made by <see cref="Cloth.Create"/>. The grid lies in its local XZ plane with the front face
/// towards local +Y, centred on <see cref="Center"/>; columns run along local X and rows along local Z.
/// </summary>
public sealed record ClothOptions
{
    /// <summary>Size along local X, in metres.</summary>
    public float Width { get; init; } = 2f;

    /// <summary>Size along local Z, in metres.</summary>
    public float Length { get; init; } = 2f;

    /// <summary>Particles along local X, at least 2.</summary>
    public int Columns { get; init; } = 32;

    /// <summary>Particles along local Z, at least 2.</summary>
    public int Rows { get; init; } = 32;

    public Vector3 Center { get; init; }
    public Quaternion Rotation { get; init; } = Quaternion.Identity;

    /// <summary>Mass per square metre; 0.1 to 0.3 kg/m² for shirts and flags.</summary>
    public float Density { get; init; } = 0.2f;

    /// <summary>Edge compliance (m/N). 0 makes the cloth as inextensible as the substeps allow.</summary>
    public float StretchCompliance { get; init; }

    /// <summary>
    /// Bending compliance, the inverse of the bending stiffness in N·m; larger folds more easily. Fabric is about
    /// 1e3 (canvas) to 1e5 (silk). Much stiffer cloth (below about 1e2) jitters where it is held: one solver pass
    /// per substep cannot reconcile it with inextensible edges.
    /// </summary>
    public float BendCompliance { get; init; } = 1e3f;

    /// <summary>Pressure drag coefficient of the air on each triangle.</summary>
    public float Drag { get; init; } = 1f;

    /// <summary>Lift coefficient: the part of the air force perpendicular to the flow.</summary>
    public float Lift { get; init; } = 0.3f;
}

/// <summary>
/// Cloth on XPBD: distance constraints along every triangle edge, a dihedral-angle bending constraint across every
/// interior edge, and per-triangle aerodynamic drag and lift from <see cref="SoftWorld.Air"/> and <see cref="SoftWorld.Wind"/>. No self-collision.
/// Rendered two-sided by doubling the vertices.
/// </summary>
public sealed class Cloth : SoftObject
{
    private readonly uint[] _triangles;
    /// <summary>Four particles per hinge: the shared edge p→q, then the opposite corners (see <see cref="DihedralGradient"/>).</summary>
    private readonly int[] _bendParticles;
    private readonly float[] _bendRestAngle;
    private readonly float[] _bendScale;

    private readonly Vector2[] _uvs;
    private readonly Vector3[] _renderPositions;
    private readonly Vector3[] _normals;
    private readonly Vector4[] _tangents;
    private readonly Vector3[] _scratch;
    private readonly Vector3[] _airVelocityChanges;
    private Vector3[]? _air; // The wind at each triangle in this step.
    private bool _windy;

    private Cloth(ClothOptions options, Vector3[] positions, float[] masses, int[] edges, uint[] triangles, Vector2[] uvs)
        : base(positions, masses, edges)
    {
        Columns = options.Columns;
        Rows = options.Rows;
        BendCompliance = options.BendCompliance;
        EdgeCompliance = options.StretchCompliance;
        Drag = options.Drag;
        Lift = options.Lift;
        _triangles = triangles;
        _uvs = uvs;
        (_bendParticles, _bendRestAngle, _bendScale) = BuildBending(positions, triangles);
        _renderPositions = new Vector3[positions.Length];
        _normals = new Vector3[positions.Length];
        _tangents = new Vector4[positions.Length];
        _scratch = new Vector3[positions.Length];
        _airVelocityChanges = new Vector3[positions.Length];
    }

    public int Columns { get; }
    public int Rows { get; }
    public int BendCount => _bendRestAngle.Length;

    /// <inheritdoc cref="ClothOptions.BendCompliance"/>
    public float BendCompliance { get; set; }

    /// <inheritdoc cref="ClothOptions.Drag"/>
    public float Drag { get; set; }

    /// <inheritdoc cref="ClothOptions.Lift"/>
    public float Lift { get; set; }

    /// <summary>Share of the speed of <see cref="SoftWorld.Air"/> that reaches the cloth: 0 leaves it to <see cref="SoftWorld.Wind"/> alone.</summary>
    public float WindInfluence { get; set; } = 1;

    /// <summary>Whether the global wind of <see cref="SoftWorld.Air"/> blows the cloth too, or only its Wind zones.</summary>
    public bool GlobalWind { get; set; }

    /// <summary>Layers the cloth is on for Wind zones. A Cloth component takes its node's.</summary>
    public uint LayerMask { get; set; } = 1;

    /// <summary>Front-face triangles, three particle indices each.</summary>
    public ReadOnlySpan<uint> Triangles => _triangles;

    public int ParticleAt(int column, int row)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)column, (uint)Columns, nameof(column));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)row, (uint)Rows, nameof(row));
        return row * Columns + column;
    }

    /// <summary>Builds the grid. Add it to a <see cref="SoftWorld"/> to simulate it.</summary>
    public static Cloth Create(ClothOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Columns, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Rows, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.Width, 0f);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.Length, 0f);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.Density, 0f);

        int columns = options.Columns, rows = options.Rows;
        var positions = new Vector3[columns * rows];
        var uvs = new Vector2[positions.Length];
        var rotation = Quaternion.Normalize(options.Rotation);
        for (var row = 0; row < rows; row++)
        for (var column = 0; column < columns; column++)
        {
            var u = (float)column / (columns - 1);
            var v = (float)row / (rows - 1);
            var local = new Vector3((u - 0.5f) * options.Width, 0, (v - 0.5f) * options.Length);
            positions[row * columns + column] = options.Center + Vector3.Transform(local, rotation);
            uvs[row * columns + column] = new Vector2(u, v);
        }

        // Diagonals alternate in a checkerboard so the cloth has no preferred shear direction.
        var triangles = new uint[(columns - 1) * (rows - 1) * 6];
        var next = 0;
        for (var row = 0; row + 1 < rows; row++)
        for (var column = 0; column + 1 < columns; column++)
        {
            var a = (uint)(row * columns + column);
            var b = a + 1;
            var c = a + (uint)columns;
            var d = c + 1;
            ReadOnlySpan<uint> quad = ((row + column) & 1) == 0 ? [a, c, b, b, c, d] : [a, c, d, a, d, b];
            quad.CopyTo(triangles.AsSpan(next));
            next += 6;
        }

        var masses = new float[positions.Length];
        for (var i = 0; i < triangles.Length; i += 3)
        {
            var area = TriangleArea(positions, triangles, i);
            for (var k = 0; k < 3; k++) masses[triangles[i + k]] += area * options.Density / 3;
        }

        var order = ConstraintOrder.ByColor(triangles.Select(i => (int)i).ToArray(), 3, positions.Length);
        triangles = ConstraintOrder.Apply(triangles, 3, order);
        return new Cloth(options, positions, masses, UniqueEdges(triangles), triangles, uvs);
    }

    public override MeshData CreateMeshData()
    {
        var data = new MeshData();
        var count = X.Length;
        CollectionsMarshal.SetCount(data.Vertices, 2 * count);
        WriteVertices(CollectionsMarshal.AsSpan(data.Vertices), 1f);
        foreach (var index in _triangles) data.Indices.Add(index);
        // The back copy winds the other way and gets flipped normals, so back-face culling keeps exactly one side.
        for (var i = 0; i < _triangles.Length; i += 3)
            data.Indices.AddRange([_triangles[i] + (uint)count, _triangles[i + 2] + (uint)count, _triangles[i + 1] + (uint)count]);
        return data;
    }

    public override void WriteVertices(Span<Vertex> vertices, float alpha)
    {
        var count = X.Length;
        if (vertices.Length != 2 * count) throw new ArgumentException($"Expected {2 * count} vertices, got {vertices.Length}.", nameof(vertices));
        for (var i = 0; i < count; i++) _renderPositions[i] = Interpolated(i, alpha);
        SurfaceFrames.Compute(_renderPositions, _uvs, _triangles, _normals, _tangents, _scratch);
        for (var i = 0; i < count; i++)
        {
            var t = _tangents[i];
            vertices[i] = new Vertex(_renderPositions[i], _normals[i], _uvs[i], t);
            vertices[count + i] = new Vertex(_renderPositions[i], -_normals[i], _uvs[i], new Vector4(t.X, t.Y, t.Z, -t.W));
        }
    }

    internal override void SampleAir(IWind? air)
    {
        _windy = air is not null && WindInfluence > 0;
        if (!_windy) return;
        _air ??= new Vector3[_triangles.Length / 3];
        for (var i = 0; i < _air.Length; i++)
        {
            var center = (X[(int)_triangles[3 * i]] + X[(int)_triangles[3 * i + 1]] + X[(int)_triangles[3 * i + 2]]) * (1f / 3);
            _air[i] = air!.At(center, LayerMask, GlobalWind) * WindInfluence;
        }
    }

    /// <summary>
    /// Air force on each triangle from its velocity relative to the wind: a pressure force along the normal,
    /// split into drag along the flow and lift across it (thin-plate model), shared equally by the corners.
    /// </summary>
    internal override void ApplyForces(float h, SoftWorld world)
    {
        if (world.AirDensity == 0 || (Drag == 0 && Lift == 0)) return;
        var wind = world.Wind;
        var air = _windy ? _air : null;
        var halfRho = 0.5f * world.AirDensity;
        var x = X;
        var v = V;
        var w = W;
        var triangles = _triangles;
        var changes = _airVelocityChanges;
        // Adjacent triangles sample the same velocity state throughout this substep.
        Array.Clear(changes);
        for (var i = 0; i < triangles.Length; i += 3)
        {
            int a = (int)triangles[i], b = (int)triangles[i + 1], c = (int)triangles[i + 2];
            var flow = wind + (air is null ? Vector3.Zero : air[i / 3]) - (v[a] + v[b] + v[c]) * (1f / 3);
            var speedSquared = flow.LengthSquared();
            if (speedSquared < 1e-8f) continue;
            var doubleNormal = Vector3.Cross(x[b] - x[a], x[c] - x[a]);
            var doubleArea = doubleNormal.Length();
            if (doubleArea < 1e-12f) continue;
            var normal = doubleNormal / doubleArea;
            var speed = MathF.Sqrt(speedSquared);
            var direction = flow / speed;
            var cosine = Vector3.Dot(normal, direction);
            if (cosine < 0)
            {
                normal = -normal; // Face the side the air leaves from, so the pressure pushes downstream.
                cosine = -cosine;
            }
            var across = normal - direction * cosine;
            var pressure = halfRho * speedSquared * (0.5f * doubleArea) * cosine;
            var force = direction * (pressure * Drag) + across * (pressure * Lift);
            var dv = force * (h / 3);
            changes[a] += dv;
            changes[b] += dv;
            changes[c] += dv;
        }
        for (var i = 0; i < v.Length; i++) v[i] += changes[i] * w[i];
    }

    internal override void SolveConstraints(float h)
    {
        SolveEdges(h);
        SolveBending(h);
    }

    private void SolveBending(float h)
    {
        var alphaTilde = BendCompliance / (h * h);
        var x = X;
        var w = W;
        var ids = _bendParticles;
        for (var e = 0; e < _bendRestAngle.Length; e++)
        {
            int ip = ids[4 * e], iq = ids[4 * e + 1], i1 = ids[4 * e + 2], i2 = ids[4 * e + 3];
            float wp = w[ip], wq = w[iq], w1 = w[i1], w2 = w[i2];
            if (wp + wq + w1 + w2 == 0) continue;
            if (!DihedralGradient(x[ip], x[iq], x[i1], x[i2], out var theta, out var gp, out var gq, out var g1, out var g2)) continue;
            var wSum = wp * gp.LengthSquared() + wq * gq.LengthSquared() + w1 * g1.LengthSquared() + w2 * g2.LengthSquared();
            if (wSum < 1e-20f) continue;
            var c = theta - _bendRestAngle[e];
            if (c > MathF.PI) c -= MathF.Tau;
            else if (c < -MathF.PI) c += MathF.Tau;
            var lambda = -c / (wSum + alphaTilde / _bendScale[e]);
            x[ip] += gp * (lambda * wp);
            x[iq] += gq * (lambda * wq);
            x[i1] += g1 * (lambda * w1);
            x[i2] += g2 * (lambda * w2);
        }
    }

    /// <summary>
    /// Signed dihedral angle across hinge p→q, with o1 opposite in the triangle wound p, q, o1 and o2 opposite in
    /// the triangle wound q, p, o2 (zero when flat), and its gradient for each corner (Bridson, Marino and Fedkiw,
    /// "Simulation of Clothing with Folds and Wrinkles", 2003). Edge lengths do not enter the angle, so stretching
    /// never reads as bending.
    /// </summary>
    internal static bool DihedralGradient(Vector3 p, Vector3 q, Vector3 o1, Vector3 o2,
        out float theta, out Vector3 gp, out Vector3 gq, out Vector3 g1, out Vector3 g2)
    {
        theta = 0;
        gp = gq = g1 = g2 = default;
        var edge = q - p;
        var edgeLength = edge.Length();
        if (edgeLength < 1e-9f) return false;
        var n1 = Vector3.Cross(o1 - p, o1 - q);
        var n2 = Vector3.Cross(o2 - q, o2 - p);
        var n1Squared = n1.LengthSquared();
        var n2Squared = n2.LengthSquared();
        if (n1Squared < 1e-20f || n2Squared < 1e-20f) return false;
        var axis = edge / edgeLength;
        theta = MathF.Atan2(Vector3.Dot(Vector3.Cross(n2, n1), axis), Vector3.Dot(n1, n2));
        n1 /= n1Squared; // N/|N|²: the unit normal over twice the area.
        n2 /= n2Squared;
        g1 = n1 * edgeLength;
        g2 = n2 * edgeLength;
        gp = n1 * Vector3.Dot(o1 - q, axis) + n2 * Vector3.Dot(o2 - q, axis);
        gq = -(n1 * Vector3.Dot(o1 - p, axis) + n2 * Vector3.Dot(o2 - p, axis));
        return true;
    }

    /// <summary>
    /// One hinge per interior edge: its corners, rest angle and stiffness scale 3|e|²/(A1+A2), the discrete-shells
    /// weight (Grinspun, Hirani, Desbrun and Schröder, "Discrete Shells", 2003) that makes the same compliance bend
    /// the same at any grid resolution.
    /// </summary>
    private static (int[] Particles, float[] RestAngle, float[] Scale) BuildBending(Vector3[] positions, uint[] triangles)
    {
        var opposite = new Dictionary<long, int>();
        var particles = new List<int>();
        var rest = new List<float>();
        var scale = new List<float>();
        for (var t = 0; t < triangles.Length; t += 3)
        for (var k = 0; k < 3; k++)
        {
            int a = (int)triangles[t + k], b = (int)triangles[t + (k + 1) % 3], c = (int)triangles[t + (k + 2) % 3];
            var key = EdgeKey(a, b);
            // The first triangle met holds the edge as b→a with its own opposite corner d.
            if (!opposite.Remove(key, out var d))
            {
                opposite[key] = c;
                continue;
            }
            if (!DihedralGradient(positions[a], positions[b], positions[c], positions[d], out var theta, out _, out _, out _, out _)) continue;
            var area = 0.5f * (Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]).Length()
                + Vector3.Cross(positions[a] - positions[b], positions[d] - positions[b]).Length());
            particles.AddRange([a, b, c, d]);
            rest.Add(theta);
            scale.Add(3 * Vector3.DistanceSquared(positions[a], positions[b]) / area);
        }
        var order = ConstraintOrder.ByColor(particles.ToArray(), 4, positions.Length);
        return (ConstraintOrder.Apply(particles.ToArray(), 4, order), ConstraintOrder.Apply(rest.ToArray(), 1, order),
            ConstraintOrder.Apply(scale.ToArray(), 1, order));
    }
    private static float TriangleArea(Vector3[] positions, uint[] triangles, int first) =>
        0.5f * Vector3.Cross(positions[triangles[first + 1]] - positions[triangles[first]],
            positions[triangles[first + 2]] - positions[triangles[first]]).Length();

    internal static long EdgeKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

    private static int[] UniqueEdges(uint[] triangles)
    {
        var seen = new HashSet<long>();
        var edges = new List<int>();
        for (var t = 0; t < triangles.Length; t += 3)
        for (var k = 0; k < 3; k++)
        {
            int a = (int)triangles[t + k], b = (int)triangles[t + (k + 1) % 3];
            if (seen.Add(EdgeKey(a, b))) edges.AddRange([a, b]);
        }
        return edges.ToArray();
    }
}
