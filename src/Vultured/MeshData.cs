using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <param name="Tangent">
/// xyz points along increasing U. w is +1 or -1: the bitangent is cross(Normal, Tangent.xyz) * w,
/// and points towards decreasing V (up in the texture image), as in glTF.
/// </param>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector2 TexCoord, Vector4 Tangent)
{
    // RGBA8 of one minus the colour, so a vertex made without one is white. The shaders read it the same way.
    private readonly uint _darkening;

    /// <summary>
    /// Linear colour and alpha, multiplied into the albedo of a material that has <see cref="Material.VertexColors"/> on.
    /// White unless set; stored with 8 bits per channel from 0 to 1.
    /// </summary>
    public Vector4 Color
    {
        get => Vector4.One - new Vector4(_darkening & 255, _darkening >> 8 & 255, _darkening >> 16 & 255, _darkening >> 24) / 255;
        init
        {
            var dark = (Vector4.One - Vector4.Clamp(value, Vector4.Zero, Vector4.One)) * 255 + new Vector4(0.5f);
            _darkening = (uint)dark.X | (uint)dark.Y << 8 | (uint)dark.Z << 16 | (uint)dark.W << 24;
        }
    }

    internal bool HasColor => _darkening != 0;
}

/// <summary>CPU-side geometry and the generators for built-in shapes.</summary>
public sealed class MeshData
{
    public Vector2[]? LightmapUvs { get; set; }
    public List<Vertex> Vertices { get; private init; } = [];
    public List<uint> Indices { get; private init; } = [];
    /// <summary>Optional skin influences, with one entry per vertex when present.</summary>
    public List<SkinWeights> SkinWeights { get; private init; } = [];
    /// <summary>
    /// Simplified versions of the mesh, each with fewer triangles than the one before. The renderer draws one of them while
    /// the mesh is small in the picture. Empty unless the import settings or <see cref="GenerateLods"/> made some.
    /// </summary>
    public List<MeshLod> Lods { get; private init; } = [];

    /// <summary>
    /// Replaces <see cref="Lods"/> with levels simplified from the current triangles. Takes a good part of a second for
    /// 100,000 triangles. A mesh whose triangles share no vertices, such as a faceted one, hardly simplifies.
    /// </summary>
    /// <param name="settings">Null for three levels, each with half the triangles.</param>
    public void GenerateLods(MeshLodSettings? settings = null) => GenerateLods(settings ?? new(), null);

    internal void GenerateLods(MeshLodSettings settings, IReadOnlySet<Vector3>? locked)
    {
        var lods = MeshSimplifier.Generate(this, settings, locked);
        Lods.Clear();
        Lods.AddRange(lods);
    }

    /// <summary>The shapes the mesh can take, blended by weight; see <see cref="Vultured.MorphTargets"/>. <see cref="AddMorphTarget"/> makes one.</summary>
    public IReadOnlyList<ImportedMorphTarget> MorphTargets { get; set; } = [];

    /// <summary>The same geometry with other morph targets.</summary>
    internal MeshData WithMorphTargets(IReadOnlyList<ImportedMorphTarget> targets) => new()
    {
        LightmapUvs = LightmapUvs, Vertices = Vertices, Indices = Indices, SkinWeights = SkinWeights, MorphTargets = targets, Lods = Lods,
    };

    /// <summary>
    /// Adds a morph target that moves each vertex to where <paramref name="move"/> puts it with a weight of 1. The normals
    /// follow the moved triangles, smooth where vertices in the same place share a normal. Call it once the geometry is complete.
    /// </summary>
    public void AddMorphTarget(string name, Func<Vertex, Vector3> move)
    {
        ArgumentNullException.ThrowIfNull(move);
        Vector3[] rest = [.. Vertices.Select(vertex => vertex.Position)];
        Vector3[] moved = [.. Vertices.Select(move)];
        var (before, after) = (FaceNormals(rest), FaceNormals(moved));
        MorphTargets = [.. MorphTargets, new([.. moved.Select((position, index) => position - rest[index])],
            [.. after.Select((normal, index) => normal - before[index])], []) { Name = name }];

        Vector3[] FaceNormals(Vector3[] positions)
        {
            var sums = new Dictionary<(Vector3, Vector3), Vector3>();
            for (var i = 0; i + 2 < Indices.Count; i += 3)
            {
                var (a, b, c) = ((int)Indices[i], (int)Indices[i + 1], (int)Indices[i + 2]);
                var face = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                foreach (var corner in (ReadOnlySpan<int>)[a, b, c])
                {
                    var key = (rest[corner], Vertices[corner].Normal);
                    sums[key] = sums.GetValueOrDefault(key) + face;
                }
            }
            return [.. Vertices.Select(vertex => sums.GetValueOrDefault((vertex.Position, vertex.Normal)) is var sum && sum.LengthSquared() > 1e-20f ? Vector3.Normalize(sum) : Vector3.Zero)];
        }
    }

    /// <summary>Cube of the given edge length centred on the origin.</summary>
    public static MeshData Cube(float size = 1f)
    {
        var data = new MeshData();
        var h = size / 2;
        data.AddQuad(Vector3.UnitZ * h, Vector3.UnitX * h, Vector3.UnitY * h, Vector2.One);
        data.AddQuad(-Vector3.UnitZ * h, -Vector3.UnitX * h, Vector3.UnitY * h, Vector2.One);
        data.AddQuad(Vector3.UnitX * h, -Vector3.UnitZ * h, Vector3.UnitY * h, Vector2.One);
        data.AddQuad(-Vector3.UnitX * h, Vector3.UnitZ * h, Vector3.UnitY * h, Vector2.One);
        data.AddQuad(Vector3.UnitY * h, Vector3.UnitX * h, -Vector3.UnitZ * h, Vector2.One);
        data.AddQuad(-Vector3.UnitY * h, Vector3.UnitX * h, Vector3.UnitZ * h, Vector2.One);
        return data;
    }

    /// <summary>Horizontal square facing +Y, centred on the origin.</summary>
    /// <param name="uvRepeat">How many times the texture repeats across the plane.</param>
    public static MeshData Plane(float size = 1f, float uvRepeat = 1f)
    {
        var data = new MeshData();
        var h = size / 2;
        data.AddQuad(Vector3.Zero, Vector3.UnitX * h, -Vector3.UnitZ * h, new Vector2(uvRepeat));
        return data;
    }

    /// <summary>UV sphere centred on the origin.</summary>
    public static MeshData Sphere(float radius = 0.5f, int segments = 32, int rings = 16)
    {
        var data = new MeshData();
        for (var ring = 0; ring <= rings; ring++)
        {
            var v = (float)ring / rings;
            var polar = v * MathF.PI;
            for (var segment = 0; segment <= segments; segment++)
            {
                var u = (float)segment / segments;
                var azimuth = u * MathF.Tau;
                var normal = new Vector3(
                    MathF.Sin(polar) * MathF.Sin(azimuth),
                    MathF.Cos(polar),
                    MathF.Sin(polar) * MathF.Cos(azimuth));
                var tangent = new Vector4(MathF.Cos(azimuth), 0, -MathF.Sin(azimuth), 1);
                data.Vertices.Add(new Vertex(normal * radius, normal, new Vector2(u, v), tangent));
            }
        }
        var stride = (uint)segments + 1;
        for (uint ring = 0; ring < rings; ring++)
        for (uint segment = 0; segment < segments; segment++)
        {
            var a = ring * stride + segment;
            var b = a + stride;
            data.Indices.AddRange([a, b, a + 1, a + 1, b, b + 1]);
        }
        return data;
    }

    /// <summary>Cylinder centred on the origin with its axis along Y, closed by flat caps.</summary>
    public static MeshData Cylinder(float radius = 0.5f, float height = 1f, int segments = 32)
    {
        ValidateRound(radius, height, segments);
        var data = new MeshData();
        var half = height / 2;
        data.AddRevolved([new(radius, half, Vector2.UnitX, 0), new(radius, -half, Vector2.UnitX, 1)], segments);
        data.AddCap(half, radius, up: true, segments);
        data.AddCap(-half, radius, up: false, segments);
        return data;
    }

    /// <summary>Cone centred on the origin with its apex at +Y and a flat base at -Y.</summary>
    public static MeshData Cone(float radius = 0.5f, float height = 1f, int segments = 32)
    {
        ValidateRound(radius, height, segments);
        var data = new MeshData();
        var half = height / 2;
        // The side normal is perpendicular to the slant from the base rim to the apex.
        var normal = Vector2.Normalize(new Vector2(height, radius));
        data.AddRevolved([new(0, half, normal, 0), new(radius, -half, normal, 1)], segments);
        data.AddCap(-half, radius, up: false, segments);
        return data;
    }

    /// <summary>Cylinder capped by two hemispheres, centred on the origin along Y.</summary>
    /// <param name="height">Total height including both hemispheres, at least twice the radius.</param>
    /// <param name="rings">Latitude rings in each hemisphere.</param>
    public static MeshData Capsule(float radius = 0.5f, float height = 2f, int segments = 32, int rings = 8)
    {
        ValidateRound(radius, height, segments);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 2 * radius);
        ArgumentOutOfRangeException.ThrowIfLessThan(rings, 1);
        var data = new MeshData();
        var shaft = height - 2 * radius;
        var arc = MathF.PI / 2 * radius;
        var total = 2 * arc + shaft;
        var profile = new List<ProfilePoint>();
        for (var hemisphere = 0; hemisphere < 2; hemisphere++)
        for (var ring = 0; ring <= rings; ring++)
        {
            var polar = (hemisphere + (float)ring / rings) * MathF.PI / 2;
            var normal = new Vector2(MathF.Sin(polar), MathF.Cos(polar));
            var y = normal.Y * radius + (hemisphere == 0 ? shaft / 2 : -shaft / 2);
            var along = polar * radius + (hemisphere == 0 ? 0 : shaft);
            profile.Add(new ProfilePoint(normal.X * radius, y, normal, along / total));
        }
        data.AddRevolved(CollectionsMarshal.AsSpan(profile), segments);
        return data;
    }

    private static void ValidateRound(float radius, float height, int segments)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(radius, 0f);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(height, 0f);
        ArgumentOutOfRangeException.ThrowIfLessThan(segments, 3);
    }

    /// <summary>One row of a surface of revolution. Normal is (outward from the axis, up).</summary>
    private readonly record struct ProfilePoint(float Radius, float Y, Vector2 Normal, float V);

    /// <summary>
    /// Sweeps the profile (listed top to bottom) around Y, sharing the sphere's
    /// azimuth, UV and winding conventions. Rows of radius zero emit no degenerate triangles.
    /// </summary>
    private void AddRevolved(ReadOnlySpan<ProfilePoint> profile, int segments)
    {
        var first = (uint)Vertices.Count;
        foreach (var point in profile)
        for (var segment = 0; segment <= segments; segment++)
        {
            var u = (float)segment / segments;
            var azimuth = u * MathF.Tau;
            var (sin, cos) = MathF.SinCos(azimuth);
            var normal = new Vector3(point.Normal.X * sin, point.Normal.Y, point.Normal.X * cos);
            var position = new Vector3(point.Radius * sin, point.Y, point.Radius * cos);
            Vertices.Add(new Vertex(position, normal, new Vector2(u, point.V), new Vector4(cos, 0, -sin, 1)));
        }
        var stride = (uint)segments + 1;
        for (var row = 0; row + 1 < profile.Length; row++)
        for (uint segment = 0; segment < segments; segment++)
        {
            var a = first + (uint)row * stride + segment;
            var b = a + stride;
            if (profile[row].Radius > 0) Indices.AddRange([a, b, a + 1]);
            if (profile[row + 1].Radius > 0) Indices.AddRange([a + 1, b, b + 1]);
        }
    }

    /// <summary>Adds a flat disc at height y, facing +Y when up and -Y otherwise.</summary>
    private void AddCap(float y, float radius, bool up, int segments)
    {
        var normal = up ? Vector3.UnitY : -Vector3.UnitY;
        var tangent = new Vector4(Vector3.UnitX, 1);
        var sign = up ? 1f : -1f; // V grows towards +Z on the top cap and -Z on the bottom cap.
        var center = (uint)Vertices.Count;
        Vertices.Add(new Vertex(new Vector3(0, y, 0), normal, new Vector2(0.5f), tangent));
        for (var segment = 0; segment < segments; segment++)
        {
            var (sin, cos) = MathF.SinCos((float)segment / segments * MathF.Tau);
            var uv = new Vector2(0.5f + 0.5f * sin, 0.5f + 0.5f * sign * cos);
            Vertices.Add(new Vertex(new Vector3(radius * sin, y, radius * cos), normal, uv, tangent));
        }
        for (uint segment = 0; segment < segments; segment++)
        {
            var current = center + 1 + segment;
            var next = center + 1 + (segment + 1) % (uint)segments;
            Indices.AddRange(up ? [center, current, next] : [center, next, current]);
        }
    }

    /// <summary>Replaces every normal with the area-weighted average of the faces around its vertex.</summary>
    public void ComputeNormals()
    {
        var sums = new Vector3[Vertices.Count];
        for (var i = 0; i + 2 < Indices.Count; i += 3)
        {
            int a = (int)Indices[i], b = (int)Indices[i + 1], c = (int)Indices[i + 2];
            var face = Vector3.Cross(Vertices[b].Position - Vertices[a].Position, Vertices[c].Position - Vertices[a].Position);
            sums[a] += face;
            sums[b] += face;
            sums[c] += face;
        }
        for (var i = 0; i < sums.Length; i++)
        {
            var normal = sums[i].LengthSquared() > 0 ? Vector3.Normalize(sums[i]) : Vector3.UnitY;
            Vertices[i] = Vertices[i] with { Normal = normal };
        }
    }

    /// <summary>Derives every tangent from the positions, normals and texture coordinates.</summary>
    public void ComputeTangents()
    {
        var tangents = new Vector3[Vertices.Count];
        var alongV = new Vector3[Vertices.Count];
        for (var i = 0; i + 2 < Indices.Count; i += 3)
        {
            int a = (int)Indices[i], b = (int)Indices[i + 1], c = (int)Indices[i + 2];
            var edge1 = Vertices[b].Position - Vertices[a].Position;
            var edge2 = Vertices[c].Position - Vertices[a].Position;
            var uv1 = Vertices[b].TexCoord - Vertices[a].TexCoord;
            var uv2 = Vertices[c].TexCoord - Vertices[a].TexCoord;
            var determinant = uv1.X * uv2.Y - uv2.X * uv1.Y;
            if (MathF.Abs(determinant) < 1e-12f) continue; // No usable texture mapping on this triangle.

            var tangent = (edge1 * uv2.Y - edge2 * uv1.Y) / determinant;
            var increasingV = (edge2 * uv1.X - edge1 * uv2.X) / determinant;
            foreach (var index in (ReadOnlySpan<int>)[a, b, c])
            {
                tangents[index] += tangent;
                alongV[index] += increasingV;
            }
        }

        for (var i = 0; i < tangents.Length; i++)
        {
            var normal = Vertices[i].Normal;
            var tangent = tangents[i] - normal * Vector3.Dot(normal, tangents[i]);
            if (tangent.LengthSquared() < 1e-12f)
            {
                // No texture mapping here: any direction perpendicular to the normal will do.
                var axis = MathF.Abs(normal.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX;
                Vertices[i] = Vertices[i] with { Tangent = new Vector4(Vector3.Normalize(Vector3.Cross(axis, normal)), 1) };
                continue;
            }
            tangent = Vector3.Normalize(tangent);
            // The bitangent points towards decreasing V, so it opposes the accumulated +V direction.
            var handedness = Vector3.Dot(Vector3.Cross(normal, tangent), -alongV[i]) < 0 ? -1f : 1f;
            Vertices[i] = Vertices[i] with { Tangent = new Vector4(tangent, handedness) };
        }
    }

    /// <summary>
    /// Adds a quad spanning centre ± u ± v. Its normal is u × v, so u, v and the
    /// outward direction must form a right-handed set for the quad to face outward.
    /// </summary>
    private void AddQuad(Vector3 center, Vector3 u, Vector3 v, Vector2 uvScale)
    {
        var normal = Vector3.Normalize(Vector3.Cross(u, v));
        var tangent = new Vector4(Vector3.Normalize(u), 1);
        var first = (uint)Vertices.Count;
        Vertices.Add(new Vertex(center - u - v, normal, new Vector2(0, 1) * uvScale, tangent));
        Vertices.Add(new Vertex(center + u - v, normal, new Vector2(1, 1) * uvScale, tangent));
        Vertices.Add(new Vertex(center + u + v, normal, new Vector2(1, 0) * uvScale, tangent));
        Vertices.Add(new Vertex(center - u + v, normal, new Vector2(0, 0) * uvScale, tangent));
        Indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
    }
}
