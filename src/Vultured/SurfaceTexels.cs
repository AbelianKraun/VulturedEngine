using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>Which texture coordinates of a mesh a texel map follows.</summary>
public enum SurfaceUvSet
{
    /// <summary>
    /// UV0 when it is a unique unwrap (inside 0–1, no triangles overlapping), else the lightmap set (glTF TEXCOORD_1)
    /// when that one is, else charts unwrapped from the mesh (Dynamic layers only: the mesh is then drawn with them).
    /// </summary>
    Auto,
    /// <summary>The mesh's first texture coordinates, as they are.</summary>
    Uv0,
    /// <summary>The mesh's lightmap coordinates (glTF TEXCOORD_1), as they are.</summary>
    Lightmap,
}

/// <summary>Where the coordinates of a <see cref="SurfaceTexels"/> map came from.</summary>
public enum SurfaceUvSource { Uv0, Lightmap, Unwrapped }

/// <summary>
/// Which texels of a texture lie on a mesh, and where: for each texel the triangles cover in a UV set, its point and
/// normal in the mesh's object space. <see cref="DynamicTexture.PaintSphere(SurfaceTexels, System.Numerics.Vector3, float, PaintBrush, System.Numerics.Vector3?)"/>
/// uses it to stamp in 3D across UV seams, and <see cref="DynamicTexture.AverageAlpha"/> to average over the surface
/// only. Building one rasterises every triangle once; build it once per mesh, UV set and texture size and keep it.
/// Texels just outside each UV island (a gutter of a few texels) copy their nearest island texel on every stamp, so
/// bilinear filtering shows no seams.
/// </summary>
public sealed class SurfaceTexels
{
    private SurfaceTexels() { }

    /// <summary>How many rings of gutter texels copy the island border.</summary>
    internal const int GutterRings = 3;
    /// <summary>Texels between unwrapped charts: room for the gutters of both neighbours.</summary>
    private const int ChartPadding = GutterRings + 1;
    /// <summary>Texels of a grid cell side, along the surface.</summary>
    private const float TexelsPerCell = 8;

    /// <summary>Width of the texture this map is for, in texels.</summary>
    public int Width { get; private init; }
    /// <summary>Height of the texture this map is for, in texels.</summary>
    public int Height { get; private init; }
    /// <summary>The UV set the map follows.</summary>
    public SurfaceUvSource Source { get; private init; }
    /// <summary>The mesh the renderers draw with these coordinates when it differs from the node's: an unwrap splits vertices.</summary>
    internal MeshData? Remapped { get; private init; }
    /// <summary>Texture coordinates per vertex of the drawn mesh.</summary>
    internal Vector2[] Uvs { get; private init; } = [];
    /// <summary>Bounds of the texel points in the mesh's object space.</summary>
    public Aabb Bounds { get; private init; }

    /// <summary>Image index (y * Size + x) of each surface texel, ordered by grid cell.</summary>
    internal int[] Texels { get; private init; } = [];
    internal float[] X { get; private init; } = [];
    internal float[] Y { get; private init; } = [];
    internal float[] Z { get; private init; } = [];
    /// <summary>Object-space normals, scaled to ±127.</summary>
    internal sbyte[] Normals { get; private init; } = [];
    /// <summary>Index into <see cref="Texels"/> of each image texel, or −1 outside the surface.</summary>
    internal int[] SurfaceIndex { get; private init; } = [];
    /// <summary>Per surface texel, the range of <see cref="Gutter"/> that copies it (CSR).</summary>
    internal int[] GutterStart { get; private init; } = [];
    internal int[] Gutter { get; private init; } = [];

    internal Vector3 GridOrigin { get; private init; }
    internal float CellSize { get; private init; }
    internal int CellsX { get; private init; }
    internal int CellsY { get; private init; }
    internal int CellsZ { get; private init; }
    /// <summary>Per cell, the first surface texel; one past the last cell ends the array.</summary>
    internal int[] CellStart { get; private init; } = [];

    /// <summary>How many texels lie on the mesh.</summary>
    public int Count => Texels.Length;

    /// <summary>Column and row of surface texel <paramref name="index"/> (0 to <see cref="Count"/> − 1).</summary>
    public (int X, int Y) Texel(int index) => (Texels[index] % Width, Texels[index] / Width);

    /// <summary>Object-space point of surface texel <paramref name="index"/>.</summary>
    public Vector3 Position(int index) => new(X[index], Y[index], Z[index]);

    /// <summary>True when texel (<paramref name="x"/>, <paramref name="y"/>) lies on the mesh.</summary>
    public bool Contains(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height && SurfaceIndex[y * Width + x] >= 0;

    /// <summary>
    /// Maps <paramref name="mesh"/> onto a <paramref name="width"/> × <paramref name="height"/> texture through its UV0
    /// or lightmap coordinates, as they are. Overlapping triangles share texels: give a mesh with a unique unwrap.
    /// </summary>
    public static SurfaceTexels Create(MeshData mesh, int width, int height, SurfaceUvSet uv = SurfaceUvSet.Uv0)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (uv == SurfaceUvSet.Auto) throw new ArgumentException("Choose Uv0 or Lightmap: an unwrap needs a mesh drawn with its own coordinates.", nameof(uv));
        if (uv == SurfaceUvSet.Lightmap && mesh.LightmapUvs?.Length != mesh.Vertices.Count)
            throw new ArgumentException("The mesh has no lightmap coordinates.", nameof(mesh));
        var vertices = CollectionsMarshal.AsSpan(mesh.Vertices);
        var uvs = uv == SurfaceUvSet.Lightmap ? mesh.LightmapUvs! : Uv0(vertices);
        var raster = Raster.Run(vertices, CollectionsMarshal.AsSpan(mesh.Indices), uvs, width, height);
        return Finish(raster, mesh, null, uvs, uv == SurfaceUvSet.Lightmap ? SurfaceUvSource.Lightmap : SurfaceUvSource.Uv0, width, height);
    }

    private static Vector2[] Uv0(ReadOnlySpan<Vertex> vertices)
    {
        var uv0 = new Vector2[vertices.Length];
        for (var i = 0; i < uv0.Length; i++) uv0[i] = vertices[i].TexCoord;
        return uv0;
    }

    /// <summary>The map for a square layer texture, choosing or unwrapping coordinates as <paramref name="set"/> says.</summary>
    internal static SurfaceTexels Build(MeshData mesh, SurfaceUvSet set, int size)
    {
        var vertices = CollectionsMarshal.AsSpan(mesh.Vertices);
        var indices = CollectionsMarshal.AsSpan(mesh.Indices);
        if (set != SurfaceUvSet.Lightmap)
        {
            var uv0 = Uv0(vertices);
            var raster = Raster.Run(vertices, indices, uv0, size, size);
            if (set == SurfaceUvSet.Uv0 || raster.IsUnique(uv0)) return Finish(raster, mesh, null, uv0, SurfaceUvSource.Uv0, size, size);
        }
        if (mesh.LightmapUvs is { } uv1 && uv1.Length == vertices.Length)
        {
            var raster = Raster.Run(vertices, indices, uv1, size, size);
            if (set == SurfaceUvSet.Lightmap || raster.IsUnique(uv1)) return Finish(raster, mesh, null, uv1, SurfaceUvSource.Lightmap, size, size);
        }
        var (remapped, uvs) = Unwrap(mesh, size);
        var unwrapped = Raster.Run(CollectionsMarshal.AsSpan(remapped.Vertices), CollectionsMarshal.AsSpan(remapped.Indices), uvs, size, size);
        return Finish(unwrapped, remapped, remapped, uvs, SurfaceUvSource.Unwrapped, size, size);
    }

    private static SurfaceTexels Finish(Raster raster, MeshData drawn, MeshData? remapped, Vector2[] uvs, SurfaceUvSource source, int width, int height)
    {
        var count = raster.Count;
        var texelPositions = raster.Positions;
        var bounds = Aabb.Empty;
        for (var i = 0; i < count; i++) bounds = bounds.Encapsulate(texelPositions[i]);
        if (count == 0) bounds = new Aabb(Vector3.Zero, Vector3.Zero);

        // Cells about TexelsPerCell texels wide along the surface, so a stamp reads few texels outside its sphere.
        var area = 0f;
        var vertices = CollectionsMarshal.AsSpan(drawn.Vertices);
        var indices = CollectionsMarshal.AsSpan(drawn.Indices);
        for (var i = 0; i + 2 < indices.Length; i += 3)
            area += Vector3.Cross(vertices[(int)indices[i + 1]].Position - vertices[(int)indices[i]].Position,
                vertices[(int)indices[i + 2]].Position - vertices[(int)indices[i]].Position).Length() * 0.5f;
        var texel = count == 0 ? 1 : MathF.Sqrt(MathF.Max(area, 1e-12f) / count);
        var extent = bounds.Size;
        var cell = MathF.Max(texel * TexelsPerCell, MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z)) / 128);
        if (!(cell > 0)) cell = 1;
        int Cells(float length) => Math.Clamp((int)(length / cell) + 1, 1, 128);
        var (cx, cy, cz) = (Cells(extent.X), Cells(extent.Y), Cells(extent.Z));
        var origin = bounds.Min;

        var cellOf = new int[count];
        var cellStart = new int[cx * cy * cz + 1];
        for (var i = 0; i < count; i++)
        {
            var p = (texelPositions[i] - origin) / cell;
            var c = (Math.Min((int)p.Z, cz - 1) * cy + Math.Min((int)p.Y, cy - 1)) * cx + Math.Min((int)p.X, cx - 1);
            cellOf[i] = c;
            cellStart[c + 1]++;
        }
        for (var c = 0; c < cellStart.Length - 1; c++) cellStart[c + 1] += cellStart[c];
        var next = cellStart.AsSpan(0, cellStart.Length - 1).ToArray();
        var texels = new int[count];
        var x = new float[count];
        var y = new float[count];
        var z = new float[count];
        var normals = new sbyte[count * 3];
        var surfaceIndex = new int[width * height];
        Array.Fill(surfaceIndex, -1);
        for (var i = 0; i < count; i++)
        {
            var slot = next[cellOf[i]]++;
            var image = raster.Texels[i];
            texels[slot] = image;
            surfaceIndex[image] = slot;
            (x[slot], y[slot], z[slot]) = (texelPositions[i].X, texelPositions[i].Y, texelPositions[i].Z);
            var n = raster.Normals[i];
            normals[slot * 3] = (sbyte)MathF.Round(n.X * 127);
            normals[slot * 3 + 1] = (sbyte)MathF.Round(n.Y * 127);
            normals[slot * 3 + 2] = (sbyte)MathF.Round(n.Z * 127);
        }

        var (gutterStart, gutter) = Gutters(surfaceIndex, texels, width, height);
        return new SurfaceTexels
        {
            Width = width, Height = height, Source = source, Remapped = remapped, Uvs = uvs, Bounds = bounds,
            Texels = texels, X = x, Y = y, Z = z, Normals = normals, SurfaceIndex = surfaceIndex,
            GutterStart = gutterStart, Gutter = gutter,
            GridOrigin = origin, CellSize = cell, CellsX = cx, CellsY = cy, CellsZ = cz, CellStart = cellStart,
        };
    }

    /// <summary>Grows each island by <see cref="GutterRings"/> rings; every gutter texel copies the island texel that reached it first.</summary>
    private static (int[] Start, int[] Gutter) Gutters(int[] surfaceIndex, int[] texels, int width, int height)
    {
        var source = (int[])surfaceIndex.Clone();
        List<int> frontier = [.. texels];
        List<int> grown = [];
        List<(int Source, int Texel)> pairs = [];
        for (var ring = 0; ring < GutterRings; ring++)
        {
            grown.Clear();
            foreach (var texel in frontier)
            {
                int tx = texel % width, ty = texel / width;
                for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    int nx = tx + dx, ny = ty + dy;
                    if ((uint)nx >= (uint)width || (uint)ny >= (uint)height) continue;
                    var neighbour = ny * width + nx;
                    if (source[neighbour] >= 0) continue;
                    source[neighbour] = source[texel];
                    pairs.Add((source[texel], neighbour));
                    grown.Add(neighbour);
                }
            }
            (frontier, grown) = (grown, frontier);
        }
        var start = new int[texels.Length + 1];
        foreach (var (owner, _) in pairs) start[owner + 1]++;
        for (var i = 0; i < texels.Length; i++) start[i + 1] += start[i];
        var fill = start.AsSpan(0, texels.Length).ToArray();
        var gutter = new int[pairs.Count];
        foreach (var (owner, texel) in pairs) gutter[fill[owner]++] = texel;
        return (start, gutter);
    }

    /// <summary>
    /// Unwraps the mesh into charts: triangles facing the same of the six axis directions and sharing edges form a chart,
    /// projected along that axis and shelf-packed into the texture with padding. Vertices on chart borders are split.
    /// </summary>
    private static (MeshData Mesh, Vector2[] Uvs) Unwrap(MeshData mesh, int size)
    {
        var vertices = mesh.Vertices;
        var indices = mesh.Indices;
        var triangles = indices.Count / 3;
        var welded = new int[vertices.Count];
        var ids = new Dictionary<Vector3, int>();
        for (var i = 0; i < vertices.Count; i++)
        {
            if (!ids.TryGetValue(vertices[i].Position, out var id)) ids.Add(vertices[i].Position, id = ids.Count);
            welded[i] = id;
        }
        var axis = new int[triangles];
        for (var t = 0; t < triangles; t++)
        {
            var a = vertices[(int)indices[t * 3]].Position;
            var n = Vector3.Cross(vertices[(int)indices[t * 3 + 1]].Position - a, vertices[(int)indices[t * 3 + 2]].Position - a);
            var m = Vector3.Abs(n);
            axis[t] = m.X >= m.Y && m.X >= m.Z ? (n.X >= 0 ? 0 : 1) : m.Y >= m.Z ? (n.Y >= 0 ? 2 : 3) : (n.Z >= 0 ? 4 : 5);
        }
        var parent = new int[triangles];
        for (var t = 0; t < triangles; t++) parent[t] = t;
        int Find(int t)
        {
            while (parent[t] != t) t = parent[t] = parent[parent[t]];
            return t;
        }
        var edges = new Dictionary<long, int>();
        for (var t = 0; t < triangles; t++)
        for (var e = 0; e < 3; e++)
        {
            int a = welded[indices[t * 3 + e]], b = welded[indices[t * 3 + (e + 1) % 3]];
            var key = ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
            if (!edges.TryGetValue(key, out var other)) edges[key] = t;
            else if (axis[other] == axis[t]) parent[Find(t)] = Find(other);
        }

        var chartOf = new int[triangles];
        var roots = new Dictionary<int, int>();
        for (var t = 0; t < triangles; t++)
        {
            var root = Find(t);
            if (!roots.TryGetValue(root, out var chart)) roots.Add(root, chart = roots.Count);
            chartOf[t] = chart;
        }
        var charts = roots.Count;
        var min = new Vector2[charts];
        var max = new Vector2[charts];
        Array.Fill(min, new Vector2(float.PositiveInfinity));
        Array.Fill(max, new Vector2(float.NegativeInfinity));
        static Vector2 Project(Vector3 p, int direction) => direction switch
        {
            0 => new(-p.Z, -p.Y), 1 => new(p.Z, -p.Y), 2 => new(p.X, p.Z), 3 => new(p.X, -p.Z), 4 => new(p.X, -p.Y), _ => new(-p.X, -p.Y),
        };
        for (var t = 0; t < triangles; t++)
        for (var k = 0; k < 3; k++)
        {
            var q = Project(vertices[(int)indices[t * 3 + k]].Position, axis[t]);
            min[chartOf[t]] = Vector2.Min(min[chartOf[t]], q);
            max[chartOf[t]] = Vector2.Max(max[chartOf[t]], q);
        }
        var area = 0.0;
        for (var c = 0; c < charts; c++) area += Math.Max(max[c].X - min[c].X, 1e-6) * Math.Max(max[c].Y - min[c].Y, 1e-6);

        // Shelf packing at the largest scale (texels per unit) that fits, shrinking until every chart has a place.
        var order = Enumerable.Range(0, charts).OrderByDescending(c => max[c].Y - min[c].Y).ToArray();
        var corner = new Vector2[charts];
        var scale = (float)Math.Sqrt(size * (double)size * 0.8 / Math.Max(area, 1e-12));
        while (!TryPack(scale)) scale *= 0.92f;
        bool TryPack(float s)
        {
            int x = 0, y = 0, row = 0;
            foreach (var c in order)
            {
                var w = (int)MathF.Ceiling((max[c].X - min[c].X) * s) + 2 * ChartPadding;
                var h = (int)MathF.Ceiling((max[c].Y - min[c].Y) * s) + 2 * ChartPadding;
                if (w > size || h > size) return false;
                if (x + w > size) (x, y, row) = (0, y + row, 0);
                if (y + h > size) return false;
                corner[c] = new Vector2(x + ChartPadding, y + ChartPadding);
                x += w;
                row = Math.Max(row, h);
            }
            return true;
        }

        var result = new MeshData();
        var skinned = mesh.SkinWeights.Count == vertices.Count;
        var lightmap = mesh.LightmapUvs is { } uv1 && uv1.Length == vertices.Count ? uv1 : null;
        List<Vector2> uvs = [];
        List<Vector2> lightmapUvs = [];
        List<int> sources = [];
        var split = new Dictionary<long, uint>();
        for (var t = 0; t < triangles; t++)
        for (var k = 0; k < 3; k++)
        {
            var source = (int)indices[t * 3 + k];
            var chart = chartOf[t];
            var key = ((long)source << 32) | (uint)chart;
            if (!split.TryGetValue(key, out var index))
            {
                split.Add(key, index = (uint)result.Vertices.Count);
                result.Vertices.Add(vertices[source]);
                sources.Add(source);
                if (skinned) result.SkinWeights.Add(mesh.SkinWeights[source]);
                if (lightmap is not null) lightmapUvs.Add(lightmap[source]);
                var q = Project(vertices[source].Position, axis[t]);
                uvs.Add((corner[chart] + (q - min[chart]) * scale) / size);
            }
            result.Indices.Add(index);
        }
        if (lightmap is not null) result.LightmapUvs = [.. lightmapUvs];
        result.MorphTargets = [.. mesh.MorphTargets.Select(target => new ImportedMorphTarget(Split(target.Positions), Split(target.Normals), Split(target.Tangents)) { Name = target.Name })];
        return (result, [.. uvs]);

        Vector3[] Split(Vector3[] offsets) => offsets.Length == 0 ? [] : [.. sources.Select(source => offsets[source])];
    }

    /// <summary>Which texels each triangle covers in layer space, and what lies there.</summary>
    private sealed class Raster
    {
        public int Count;
        public int Overlaps;
        public int[] Texels = [];
        public Vector3[] Positions = [];
        public Vector3[] Normals = [];

        /// <summary>
        /// A unique unwrap: coordinates inside 0–1 and almost no texel centre strictly inside two triangles. A tiny share
        /// is allowed for centres that fall on shared edges in floating point.
        /// </summary>
        public bool IsUnique(Vector2[] uvs)
        {
            if (Count == 0) return false;
            foreach (var uv in uvs)
                if (!(uv.X >= -1e-3f && uv.X <= 1.001f && uv.Y >= -1e-3f && uv.Y <= 1.001f)) return false;
            return Overlaps <= Count / 200;
        }

        public static Raster Run(ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices, Vector2[] uvs, int width, int height)
        {
            var owned = new bool[width * height];
            var strict = new bool[width * height];
            var scale = new Vector2(width, height);
            var raster = new Raster();
            List<int> texels = [];
            List<Vector3> positions = [];
            List<Vector3> normals = [];
            for (var i = 0; i + 2 < indices.Length; i += 3)
            {
                int ia = (int)indices[i], ib = (int)indices[i + 1], ic = (int)indices[i + 2];
                if ((uint)ia >= (uint)vertices.Length || (uint)ib >= (uint)vertices.Length || (uint)ic >= (uint)vertices.Length) continue;
                var a = uvs[ia] * scale - new Vector2(0.5f);
                var b = uvs[ib] * scale - new Vector2(0.5f);
                var c = uvs[ic] * scale - new Vector2(0.5f);
                if (!float.IsFinite(a.X + a.Y + b.X + b.Y + c.X + c.Y)) continue;
                var doubled = Cross(b - a, c - a);
                if (MathF.Abs(doubled) < 1e-9f) continue;
                var inverse = 1 / doubled;
                var x0 = Math.Max(0, (int)MathF.Ceiling(MathF.Min(a.X, MathF.Min(b.X, c.X)) - 1e-4f));
                var x1 = Math.Min(width - 1, (int)MathF.Floor(MathF.Max(a.X, MathF.Max(b.X, c.X)) + 1e-4f));
                var y0 = Math.Max(0, (int)MathF.Ceiling(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) - 1e-4f));
                var y1 = Math.Min(height - 1, (int)MathF.Floor(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) + 1e-4f));
                for (var y = y0; y <= y1; y++)
                for (var x = x0; x <= x1; x++)
                {
                    var p = new Vector2(x, y);
                    var wa = Cross(c - b, p - b) * inverse;
                    var wb = Cross(a - c, p - c) * inverse;
                    var wc = 1 - wa - wb;
                    const float edge = 1e-4f;
                    if (wa < -edge || wb < -edge || wc < -edge) continue;
                    var image = y * width + x;
                    var inside = wa > edge && wb > edge && wc > edge;
                    if (owned[image])
                    {
                        if (inside && strict[image]) raster.Overlaps++;
                        continue;
                    }
                    owned[image] = true;
                    strict[image] = inside;
                    texels.Add(image);
                    positions.Add(vertices[ia].Position * wa + vertices[ib].Position * wb + vertices[ic].Position * wc);
                    var n = vertices[ia].Normal * wa + vertices[ib].Normal * wb + vertices[ic].Normal * wc;
                    normals.Add(n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.Zero);
                }
            }
            raster.Count = texels.Count;
            raster.Texels = [.. texels];
            raster.Positions = [.. positions];
            raster.Normals = [.. normals];
            return raster;
        }

        private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    }
}
