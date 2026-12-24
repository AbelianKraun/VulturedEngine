using System.Numerics;

namespace Vultured;

/// <summary>
/// CPU geometry of a chunked terrain, kept apart from Vulkan so it can be tested. Every chunk has the
/// same layout: a (cells + 1)^2 grid of vertices, then four rows of skirt vertices (copies of the
/// perimeter dropped downwards). Index lists for each level of detail are shared by all chunks.
/// Level L uses every 2^L-th grid vertex; the skirts hide the cracks between neighbours of different levels.
/// </summary>
internal sealed class TerrainGeometry
{
    public readonly record struct LodRange(int FirstIndex, int GridIndexCount, int TotalIndexCount);

    public readonly record struct ChunkInfo(int X, int Z, int VertexOffset, float MinY, float MaxY, BoundingSphere Bounds);

    public int ChunkCells { get; }
    public int ChunksPerSide { get; }
    public int VerticesPerChunk { get; }
    public int LodCount { get; }
    public Vertex[] Vertices { get; }
    public ushort[] Indices { get; }
    public LodRange[] Lods { get; }
    public ChunkInfo[] Chunks { get; }

    /// <summary>World-space height error of each level against the full-resolution grid, the largest over all chunks.</summary>
    public float[] LodErrors { get; }

    /// <summary>The same for each chunk, one after the other.</summary>
    private readonly float[] _chunkErrors;
    private readonly float[] _skirts;

    public TerrainGeometry(Heightfield field, int chunkCells)
    {
        if (chunkCells is < 8 or > 128 || (chunkCells & (chunkCells - 1)) != 0)
            throw new ArgumentException("Chunk size must be a power of two from 8 to 128 cells.", nameof(chunkCells));
        if ((field.Samples - 1) % chunkCells != 0)
            throw new ArgumentException(
                $"A heightfield of {field.Samples} samples does not divide into chunks of {chunkCells} cells: use a multiple of {chunkCells} plus one.");

        ChunkCells = chunkCells;
        ChunksPerSide = (field.Samples - 1) / chunkCells;
        var side = chunkCells + 1;
        VerticesPerChunk = side * side + 4 * side;
        LodCount = BitOperations.Log2((uint)chunkCells) - 2; // Coarsest level keeps 8 cells per side.

        LodErrors = new float[LodCount];
        _chunkErrors = new float[ChunksPerSide * ChunksPerSide * LodCount];
        _skirts = new float[ChunksPerSide * ChunksPerSide];
        Vertices = new Vertex[ChunksPerSide * ChunksPerSide * VerticesPerChunk];
        Chunks = new ChunkInfo[ChunksPerSide * ChunksPerSide];
        for (var cz = 0; cz < ChunksPerSide; cz++)
        for (var cx = 0; cx < ChunksPerSide; cx++)
            Chunks[cz * ChunksPerSide + cx] = BuildChunk(field, cx, cz);
        for (var i = 0; i < _chunkErrors.Length; i++) LodErrors[i % LodCount] = MathF.Max(LodErrors[i % LodCount], _chunkErrors[i]);
        SkirtDepth = LodErrors.Max() * 2f + 0.5f;
        for (var i = 0; i < Chunks.Length; i++) Finish(i, SkirtDepth);

        var indices = new List<ushort>();
        Lods = new LodRange[LodCount];
        for (var lod = 0; lod < LodCount; lod++)
        {
            var first = indices.Count;
            AddGrid(indices, 1 << lod);
            var grid = indices.Count - first;
            AddSkirts(indices, 1 << lod);
            Lods[lod] = new LodRange(first, grid, indices.Count - first);
        }
        Indices = [.. indices];
    }

    /// <summary>
    /// How far skirts hang below the surface: enough to cover the gap two neighbours can open. An edit can hang those around it
    /// deeper, which leaves the rest of a large terrain alone.
    /// </summary>
    public float SkirtDepth { get; }

    /// <summary>Follows changed heights. Returns the chunks whose vertices changed; their indices never do.</summary>
    internal List<int> Update(Heightfield field, TexelRect samples)
    {
        if (samples.IsEmpty) return [];
        // Normals look one sample further, and chunks share the samples on their edges.
        int x0 = Math.Max((samples.X - 2) / ChunkCells, 0), x1 = Math.Min((samples.X + samples.Width) / ChunkCells, ChunksPerSide - 1);
        int z0 = Math.Max((samples.Y - 2) / ChunkCells, 0), z1 = Math.Min((samples.Y + samples.Height) / ChunkCells, ChunksPerSide - 1);
        List<int> changed = [];
        for (var z = z0; z <= z1; z++)
        for (var x = x0; x <= x1; x++)
        {
            Chunks[z * ChunksPerSide + x] = BuildChunk(field, x, z);
            changed.Add(z * ChunksPerSide + x);
        }
        for (var lod = 0; lod < LodCount; lod++)
        {
            LodErrors[lod] = 0;
            for (var i = lod; i < _chunkErrors.Length; i += LodCount) LodErrors[lod] = MathF.Max(LodErrors[lod], _chunkErrors[i]);
        }
        for (var z = Math.Max(z0 - 1, 0); z <= Math.Min(z1 + 1, ChunksPerSide - 1); z++)
        for (var x = Math.Max(x0 - 1, 0); x <= Math.Min(x1 + 1, ChunksPerSide - 1); x++)
        {
            var chunk = z * ChunksPerSide + x;
            var rebuilt = x >= x0 && x <= x1 && z >= z0 && z <= z1;
            var depth = MathF.Max(_skirts[chunk], NeededSkirt(x, z));
            if (!rebuilt && depth == _skirts[chunk]) continue;
            Finish(chunk, depth);
            if (!rebuilt) changed.Add(chunk);
        }
        return changed;
    }

    private float NeededSkirt(int cx, int cz)
    {
        var error = 0f;
        for (var z = Math.Max(cz - 1, 0); z <= Math.Min(cz + 1, ChunksPerSide - 1); z++)
        for (var x = Math.Max(cx - 1, 0); x <= Math.Min(cx + 1, ChunksPerSide - 1); x++)
            foreach (var e in _chunkErrors.AsSpan((z * ChunksPerSide + x) * LodCount, LodCount)) error = MathF.Max(error, e);
        return error * 2f + 0.5f;
    }

    internal static (int Level, float Morph) SelectLod(float distance, float firstSwitch, int lodCount)
    {
        var level = 0;
        var start = 0f;
        var end = firstSwitch;
        while (level < lodCount - 1 && distance >= end)
        {
            level++;
            start = end;
            end *= 2f;
        }
        return (level, level == lodCount - 1 ? 0f : MorphFactor(distance, start, end));
    }

    internal static float MorphFactor(float distance, float lodStart, float switchDistance)
    {
        if (distance >= switchDistance) return 1f;
        if (float.IsPositiveInfinity(switchDistance)) return 0f;
        var band = (switchDistance - lodStart) * 0.25f;
        var t = Math.Clamp(1f - (switchDistance - distance) / band, 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private ChunkInfo BuildChunk(Heightfield field, int cx, int cz)
    {
        var side = ChunkCells + 1;
        var offset = (cz * ChunksPerSide + cx) * VerticesPerChunk;
        float minY = float.MaxValue, maxY = float.MinValue;
        var world = field.WorldSize;
        for (var z = 0; z < side; z++)
        for (var x = 0; x < side; x++)
        {
            var gx = cx * ChunkCells + x;
            var gz = cz * ChunkCells + z;
            var wx = field.Origin.X + gx * field.CellSize;
            var wz = field.Origin.Y + gz * field.CellSize;
            var y = field[gx, gz];
            minY = MathF.Min(minY, y);
            maxY = MathF.Max(maxY, y);
            var uv = new Vector2((wx - field.Origin.X) / world, (wz - field.Origin.Y) / world);
            Vertices[offset + z * side + x] = new Vertex(new Vector3(wx, y, wz), field.GetNormal(wx, wz), uv, Vector4.Zero);
        }

        // Each vertex drops out at the first level where either grid coordinate is odd.
        // Store the height and normal at its midpoint on the next grid's edge.
        for (var z = 0; z < side; z++)
        for (var x = 0; x < side; x++)
        {
            var level = BitOperations.TrailingZeroCount(x | z);
            if (level >= LodCount - 1) continue;
            var stride = 1 << level;
            var oddX = (x & stride) != 0 ? stride : 0;
            var oddZ = (z & stride) != 0 ? stride : 0;
            // Both odd: the shared diagonal runs from (x0, z1) to (x1, z0).
            var a = Vertices[offset + (z + oddZ) * side + x - oddX];
            var b = Vertices[offset + (z - oddZ) * side + x + oddX];
            var index = offset + z * side + x;
            Vertices[index] = Vertices[index] with
            {
                Tangent = new Vector4((a.Normal + b.Normal) * 0.5f, (a.Position.Y + b.Position.Y) * 0.5f)
            };
        }

        // Error of each coarser triangle mesh at this chunk's full-resolution vertices.
        var errors = _chunkErrors.AsSpan((cz * ChunksPerSide + cx) * LodCount, LodCount);
        errors.Clear();
        for (var lod = 1; lod < LodCount; lod++)
        {
            var stride = 1 << lod;
            for (var z = 0; z < side; z++)
            for (var x = 0; x < side; x++)
            {
                int x0 = x / stride * stride, z0 = z / stride * stride;
                int x1 = Math.Min(x0 + stride, ChunkCells), z1 = Math.Min(z0 + stride, ChunkCells);
                float fx = x1 == x0 ? 0 : (float)(x - x0) / (x1 - x0), fz = z1 == z0 ? 0 : (float)(z - z0) / (z1 - z0);
                float H(int ix, int iz) => Vertices[offset + iz * side + ix].Position.Y;
                var approx = fx + fz <= 1f
                    ? H(x0, z0) * (1f - fx - fz) + H(x1, z0) * fx + H(x0, z1) * fz
                    : H(x1, z1) * (fx + fz - 1f) + H(x1, z0) * (1f - fz) + H(x0, z1) * (1f - fx);
                errors[lod] = MathF.Max(errors[lod], MathF.Abs(approx - H(x, z)));
            }
        }
        return new ChunkInfo(cx, cz, offset, minY, maxY, default);
    }

    /// <summary>Fills in a chunk's skirt vertices and bounds.</summary>
    private void Finish(int index, float depth)
    {
        _skirts[index] = depth;
        var side = ChunkCells + 1;
        var chunk = Chunks[index];
        var skirt = chunk.VertexOffset + side * side;
        for (var k = 0; k < side; k++)
        {
            // Order must match SkirtVertex: north (z = 0), south, west (x = 0), east.
            Drop(skirt + 0 * side + k, chunk.VertexOffset + k, depth);
            Drop(skirt + 1 * side + k, chunk.VertexOffset + ChunkCells * side + k, depth);
            Drop(skirt + 2 * side + k, chunk.VertexOffset + k * side, depth);
            Drop(skirt + 3 * side + k, chunk.VertexOffset + k * side + ChunkCells, depth);
        }
        var first = Vertices[chunk.VertexOffset].Position;
        var last = Vertices[chunk.VertexOffset + side * side - 1].Position;
        var min = new Vector3(first.X, chunk.MinY - depth, first.Z);
        var max = new Vector3(last.X, chunk.MaxY, last.Z);
        var center = (min + max) / 2;
        Chunks[index] = chunk with { Bounds = new BoundingSphere(center, Vector3.Distance(center, max)) };
    }

    private void Drop(int target, int source, float depth)
    {
        var v = Vertices[source];
        Vertices[target] = v with
        {
            Position = v.Position - new Vector3(0, depth, 0),
            Tangent = v.Tangent - new Vector4(0, 0, 0, depth)
        };
    }

    private void AddGrid(List<ushort> indices, int stride, Func<int, int, bool>? hasCell = null)
    {
        var side = ChunkCells + 1;
        for (var z = 0; z < ChunkCells; z += stride)
        for (var x = 0; x < ChunkCells; x += stride)
        {
            if (hasCell?.Invoke(x, z) == false) continue;
            var a = (ushort)(z * side + x);
            var b = (ushort)((z + stride) * side + x);
            var c = (ushort)(z * side + x + stride);
            var d = (ushort)((z + stride) * side + x + stride);
            indices.AddRange([a, b, c, c, b, d]); // Counter-clockwise seen from above.
        }
    }

    /// <summary>Whether a chunk has a hole in it or right next to it.</summary>
    internal bool IsCut(TerrainHoles holes, int cx, int cz) =>
        holes.AnyIn(new TexelRect(cx * ChunkCells - 1, cz * ChunkCells - 1, ChunkCells + 2, ChunkCells + 2));

    /// <summary>
    /// Triangles of a cut chunk at full detail: the grid without the missing cells, then the skirts. No skirt hangs beside a
    /// hole, where it would show, nor towards another cut chunk, which has the same detail and leaves no crack to hide.
    /// </summary>
    internal (ushort[] Indices, int GridCount) CutIndices(TerrainHoles holes, int cx, int cz)
    {
        var (left, top) = (cx * ChunkCells, cz * ChunkCells);
        var indices = new List<ushort>(ChunkCells * ChunkCells * 6);
        AddGrid(indices, 1, (x, z) => !holes[left + x, top + z]);
        var grid = indices.Count;
        AddSkirts(indices, 1, side => side switch
        {
            0 => cz == 0 || !IsCut(holes, cx, cz - 1),
            1 => cz == ChunksPerSide - 1 || !IsCut(holes, cx, cz + 1),
            2 => cx == 0 || !IsCut(holes, cx - 1, cz),
            _ => cx == ChunksPerSide - 1 || !IsCut(holes, cx + 1, cz),
        }, (side, k) => side switch
        {
            0 => !holes[left + k, top],
            1 => !holes[left + k, top + ChunkCells - 1],
            2 => !holes[left, top + k],
            _ => !holes[left + ChunkCells - 1, top + k],
        });
        return ([.. indices], grid);
    }

    private void AddSkirts(List<ushort> indices, int stride, Func<int, bool>? hasSide = null, Func<int, int, bool>? hasCell = null)
    {
        var side = ChunkCells + 1;
        var skirt = side * side;
        for (var s = 0; s < 4; s++)
        for (var k = 0; k < ChunkCells; k += stride)
        {
            int EdgeVertex(int i) => s switch { 0 => i, 1 => ChunkCells * side + i, 2 => i * side, _ => i * side + ChunkCells };
            if (hasSide?.Invoke(s) == false || hasCell?.Invoke(s, k) == false) continue;
            var t0 = (ushort)EdgeVertex(k);
            var t1 = (ushort)EdgeVertex(k + stride);
            var b0 = (ushort)(skirt + s * side + k);
            var b1 = (ushort)(skirt + s * side + k + stride);
            // North and west edges face the lower coordinates; south and east the higher ones.
            if (s is 0 or 3) indices.AddRange([t0, t1, b0, b0, t1, b1]);
            else indices.AddRange([t0, b0, t1, t1, b0, b1]);
        }
    }
}
