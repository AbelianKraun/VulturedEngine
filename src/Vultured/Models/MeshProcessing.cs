using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>The geometry steps of a model import. Each returns a new primitive and leaves its input alone.</summary>
internal static class MeshProcessing
{
    /// <summary>
    /// Normals from the triangles of the whole mesh, smooth across edges up to <paramref name="angle"/> degrees and across the
    /// seams between materials and UV islands. Vertices split where the faces around them are further apart.
    /// </summary>
    public static ImportedMesh CalculateNormals(ImportedMesh mesh, float angle)
    {
        var limit = MathF.Cos(angle * MathF.PI / 180) - 1e-4f;
        var around = new Dictionary<Vector3, List<(Vector3 Unit, Vector3 Weighted)>>();
        var faces = mesh.Primitives.Select(primitive =>
        {
            var normals = new Vector3[primitive.Data.Indices.Count / 3];
            for (var face = 0; face < normals.Length; face++)
            {
                var (a, b, c) = Triangle(primitive.Data, face);
                var weighted = Vector3.Cross(b - a, c - a);
                if (weighted.LengthSquared() < 1e-24f) continue;
                normals[face] = Vector3.Normalize(weighted);
                foreach (var corner in (ReadOnlySpan<Vector3>)[a, b, c])
                {
                    if (!around.TryGetValue(corner, out var list)) around.Add(corner, list = []);
                    list.Add((normals[face], weighted));
                }
            }
            return normals;
        }).ToArray();

        return mesh with { Primitives = [.. mesh.Primitives.Select((primitive, index) => Split(primitive, faces[index]))] };

        ImportedPrimitive Split(ImportedPrimitive primitive, Vector3[] normals)
        {
            var source = new List<int>();
            var corners = new List<Vector3>();
            var made = new Dictionary<(uint, Vector3), uint>();
            var indices = new List<uint>(primitive.Data.Indices.Count);
            for (var corner = 0; corner < primitive.Data.Indices.Count; corner++)
            {
                var vertex = primitive.Data.Indices[corner];
                var own = normals[corner / 3];
                var sum = Vector3.Zero;
                if (own != Vector3.Zero)
                    foreach (var (unit, weighted) in around[primitive.Data.Vertices[(int)vertex].Position])
                        if (Vector3.Dot(unit, own) >= limit) sum += weighted;
                var normal = sum.LengthSquared() > 1e-24f ? Vector3.Normalize(sum) : own == Vector3.Zero ? Vector3.UnitY : own;
                // The faces around a corner add up in the same order, so equal normals are equal bit by bit.
                if (!made.TryGetValue((vertex, normal), out var target))
                {
                    made.Add((vertex, normal), target = (uint)source.Count);
                    source.Add((int)vertex);
                    corners.Add(normal);
                }
                indices.Add(target);
            }
            var result = Take(primitive, source, indices);
            var vertices = CollectionsMarshal.AsSpan(result.Data.Vertices);
            for (var i = 0; i < vertices.Length; i++) vertices[i] = vertices[i] with { Normal = corners[i] };
            // The deltas move the normals the file had.
            return result with { MorphTargets = [.. result.MorphTargets.Select(target => target with { Normals = [], Tangents = [] })] };
        }
    }

    public static ImportedPrimitive CalculateTangents(ImportedPrimitive primitive)
    {
        var result = Take(primitive, null, primitive.Data.Indices);
        result.Data.ComputeTangents();
        return result;
    }

    /// <summary>Joins vertices whose data is the same to within rounding, and drops the triangles that collapse.</summary>
    public static ImportedPrimitive Weld(ImportedPrimitive primitive)
    {
        var data = primitive.Data;
        var bounds = primitive.Bounds;
        var size = MathF.Max((bounds.Max - bounds.Min).Length(), 1e-6f);
        var source = new List<int>();
        var remap = new uint[data.Vertices.Count];
        var made = new Dictionary<VertexKey, uint>();
        for (var i = 0; i < remap.Length; i++)
        {
            var key = Key(i);
            if (!made.TryGetValue(key, out remap[i]))
            {
                made.Add(key, remap[i] = (uint)source.Count);
                source.Add(i);
            }
        }
        var indices = new List<uint>(data.Indices.Count);
        for (var i = 0; i < data.Indices.Count; i += 3)
        {
            var (a, b, c) = (remap[data.Indices[i]], remap[data.Indices[i + 1]], remap[data.Indices[i + 2]]);
            if (a != b && b != c && a != c) indices.AddRange([a, b, c]);
        }
        return Take(primitive, source, indices);

        VertexKey Key(int index)
        {
            var vertex = data.Vertices[index];
            var hash = new HashCode();
            // Morph streams are long, so equal hashes stand for equal deltas.
            foreach (var target in primitive.MorphTargets)
                foreach (var stream in (Vector3[][])[target.Positions, target.Normals, target.Tangents])
                    if (stream.Length > 0) hash.Add(stream[index]);
            return new(Round(vertex.Position / size, 1e6f), Round(vertex.Normal, 1e3f),
                Round(new(vertex.TexCoord, 0), 1e5f), Round(vertex.Tangent.AsVector3(), 1e2f), MathF.Sign(vertex.Tangent.W), vertex.Color,
                data.SkinWeights.Count > 0 ? data.SkinWeights[index] : default,
                data.LightmapUvs is { } uvs ? uvs[index] : default, hash.ToHashCode());
        }

        static (long, long, long) Round(Vector3 value, float steps) =>
            ((long)MathF.Round(value.X * steps), (long)MathF.Round(value.Y * steps), (long)MathF.Round(value.Z * steps));
    }

    private readonly record struct VertexKey((long, long, long) Position, (long, long, long) Normal, (long, long, long) Uv,
        (long, long, long) Tangent, int Side, Vector4 Color, SkinWeights Skin, Vector2 LightmapUv, int Morphs);

    /// <summary>The vertex cache the order is made for. GPUs hold more, and an order for a small cache is good for a large one.</summary>
    private const int CacheSize = 16;

    /// <summary>
    /// Orders the triangles so that they reuse recently transformed vertices (Tipsify, Sander et al. 2007), then the vertices by first use.
    /// </summary>
    public static ImportedPrimitive OptimizeOrder(ImportedPrimitive primitive)
    {
        var data = primitive.Data;
        var count = data.Vertices.Count;
        var live = new int[count];
        foreach (var index in data.Indices) live[index]++;
        var first = new int[count + 1];
        for (var i = 0; i < count; i++) first[i + 1] = first[i] + live[i];
        var faces = new int[data.Indices.Count];
        var filled = new int[count];
        for (var i = 0; i < data.Indices.Count; i++)
        {
            var vertex = data.Indices[i];
            faces[first[vertex] + filled[vertex]++] = i / 3;
        }

        var stamps = new int[count];
        var emitted = new bool[data.Indices.Count / 3];
        var ordered = new List<uint>(data.Indices.Count);
        var recent = new Stack<uint>();
        var candidates = new List<uint>();
        var time = CacheSize + 1;
        var cursor = 0;
        for (var fan = count > 0 ? 0 : -1; fan >= 0; fan = Next())
        {
            candidates.Clear();
            for (var i = first[fan]; i < first[fan + 1]; i++)
            {
                var face = faces[i];
                if (emitted[face]) continue;
                emitted[face] = true;
                for (var corner = 0; corner < 3; corner++)
                {
                    var vertex = data.Indices[face * 3 + corner];
                    ordered.Add(vertex);
                    recent.Push(vertex);
                    candidates.Add(vertex);
                    live[vertex]--;
                    if (time - stamps[vertex] > CacheSize) stamps[vertex] = time++;
                }
            }
        }

        var remap = new uint[count];
        Array.Fill(remap, uint.MaxValue);
        var source = new List<int>();
        for (var i = 0; i < ordered.Count; i++)
        {
            ref var target = ref remap[ordered[i]];
            if (target == uint.MaxValue)
            {
                target = (uint)source.Count;
                source.Add((int)ordered[i]);
            }
            ordered[i] = target;
        }
        return Take(primitive, source, ordered);

        // The candidate that stays in the cache longest while its fan is drawn, or the last vertex with triangles left.
        int Next()
        {
            var (best, priority) = (-1, -1);
            foreach (var vertex in candidates)
            {
                if (live[vertex] == 0) continue;
                var age = time - stamps[vertex];
                var value = age + 2 * live[vertex] <= CacheSize ? age : 0;
                if (value > priority) (best, priority) = ((int)vertex, value);
            }
            if (best >= 0) return best;
            while (recent.TryPop(out var vertex))
                if (live[vertex] > 0) return (int)vertex;
            for (; cursor < count; cursor++)
                if (live[cursor] > 0) return cursor;
            return -1;
        }
    }

    /// <summary>
    /// Unwraps the second UV set: triangles joined by an edge that face the same way form a chart, seen along that axis, and
    /// the charts are packed in rows. Vertices split between charts. Triangles with no area go, as they have no place in a lightmap.
    /// </summary>
    public static ImportedPrimitive GenerateLightmapUvs(ImportedPrimitive primitive)
    {
        var data = primitive.Data;
        var faces = new List<int>();
        var axes = new List<int>();
        for (var face = 0; face < data.Indices.Count / 3; face++)
        {
            var (a, b, c) = Triangle(data, face);
            var normal = Vector3.Cross(b - a, c - a);
            if (normal.LengthSquared() < 1e-20f) continue;
            var size = Vector3.Abs(normal);
            var axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
            faces.Add(face);
            axes.Add(axis * 2 + (normal[axis] < 0 ? 1 : 0));
        }
        if (faces.Count == 0) return primitive;

        var edges = new Dictionary<(Vector3, Vector3, int), int>();
        var parent = Enumerable.Range(0, faces.Count).ToArray();
        for (var i = 0; i < faces.Count; i++)
        {
            var (a, b, c) = Triangle(data, faces[i]);
            Join(i, a, b);
            Join(i, b, c);
            Join(i, c, a);
        }
        var charts = Enumerable.Range(0, faces.Count).GroupBy(Root).Select(group => group.ToArray()).ToArray();
        var layouts = charts.Select(chart =>
        {
            var points = chart.SelectMany(i => Enumerable.Range(0, 3).Select(corner => Flat(i, corner))).ToArray();
            var minimum = points.Aggregate(Vector2.Min);
            return (Chart: chart, Minimum: minimum, Size: points.Aggregate(Vector2.Max) - minimum);
        }).OrderByDescending(layout => layout.Size.Y).ToArray();

        // A margin of about 1/256 of the atlas, two texels of the smallest useful lightmap of one mesh.
        var side = MathF.Max(MathF.Sqrt(layouts.Sum(layout => layout.Size.X * layout.Size.Y)) * 1.15f, layouts.Max(layout => layout.Size.X));
        var margin = side / 256;
        var width = side + 2 * margin;
        var pen = new Vector2(margin);
        var row = 0f;
        var placed = new Dictionary<int, (Vector2 Minimum, Vector2 Offset)>();
        foreach (var (chart, minimum, size) in layouts)
        {
            if (pen.X > margin && pen.X + size.X + margin > width) (pen, row) = (new(margin, pen.Y + row + margin), 0);
            placed.Add(Root(chart[0]), (minimum, pen));
            pen.X += size.X + margin;
            row = MathF.Max(row, size.Y);
        }
        var extent = MathF.Max(width, pen.Y + row + margin);

        var source = new List<int>();
        var uvs = new List<Vector2>();
        var indices = new List<uint>(faces.Count * 3);
        var made = new Dictionary<(uint, int), uint>();
        for (var i = 0; i < faces.Count; i++)
        {
            var chart = Root(i);
            for (var corner = 0; corner < 3; corner++)
            {
                var vertex = data.Indices[faces[i] * 3 + corner];
                if (!made.TryGetValue((vertex, chart), out var target))
                {
                    made.Add((vertex, chart), target = (uint)source.Count);
                    source.Add((int)vertex);
                    var (minimum, offset) = placed[chart];
                    uvs.Add((Flat(i, corner) - minimum + offset) / extent);
                }
                indices.Add(target);
            }
        }
        var result = Take(primitive, source, indices);
        result.Data.LightmapUvs = [.. uvs];
        return result;

        Vector2 Flat(int face, int corner)
        {
            var position = data.Vertices[(int)data.Indices[faces[face] * 3 + corner]].Position;
            return (axes[face] / 2) switch { 0 => new(position.Y, position.Z), 1 => new(position.X, position.Z), _ => new(position.X, position.Y) };
        }

        void Join(int face, Vector3 a, Vector3 b)
        {
            var key = Order(a, b) <= 0 ? (a, b, axes[face]) : (b, a, axes[face]);
            if (!edges.TryAdd(key, face)) parent[Root(face)] = Root(edges[key]);
        }

        int Root(int face)
        {
            while (parent[face] != face) face = parent[face] = parent[parent[face]];
            return face;
        }

        static int Order(Vector3 a, Vector3 b) => (a.X, a.Y, a.Z).CompareTo((b.X, b.Y, b.Z));
    }

    /// <summary>The primitive with the vertices named by <paramref name="source"/>, or all of them for null, and new indices.</summary>
    private static ImportedPrimitive Take(ImportedPrimitive primitive, List<int>? source, List<uint> indices)
    {
        var from = primitive.Data;
        source ??= [.. Enumerable.Range(0, from.Vertices.Count)];
        var data = new MeshData { LightmapUvs = Pick(from.LightmapUvs) };
        data.Vertices.EnsureCapacity(source.Count);
        foreach (var index in source) data.Vertices.Add(from.Vertices[index]);
        if (from.SkinWeights.Count > 0)
            foreach (var index in source) data.SkinWeights.Add(from.SkinWeights[index]);
        data.Indices.AddRange(indices);
        return primitive with
        {
            Data = data,
            MorphTargets = [.. primitive.MorphTargets.Select(target => new ImportedMorphTarget(Pick(target.Positions)!, Pick(target.Normals)!, Pick(target.Tangents)!))],
        };

        T[]? Pick<T>(T[]? values) => values is not { Length: > 0 } ? values : [.. source.Select(index => values[index])];
    }

    private static (Vector3 A, Vector3 B, Vector3 C) Triangle(MeshData data, int face) => (
        data.Vertices[(int)data.Indices[face * 3]].Position,
        data.Vertices[(int)data.Indices[face * 3 + 1]].Position,
        data.Vertices[(int)data.Indices[face * 3 + 2]].Position);
}
