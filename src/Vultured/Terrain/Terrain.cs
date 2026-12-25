using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// Heightmap terrain split into square chunks. Each chunk is culled against the camera and the sun's
/// cascades, and drawn at a level of detail chosen from its distance (geomipmapping: level L takes every
/// 2^L-th vertex, and skirts hanging below the chunk edges hide the cracks between levels).
/// Give it to <see cref="Renderer.Terrain"/> to draw it; the terrain must outlive every frame drawn with it.
/// </summary>
public sealed class Terrain : ITerrainGround, IDisposable
{
    private readonly GpuBuffer _vertices;
    private readonly GpuBuffer _indices;
    private readonly GraphicsDevice _gd;
    private readonly List<VegetationSet> _vegetationSets = [];

    public Heightfield Heightfield { get; }
    public TerrainOptions Options { get; }

    /// <summary>Chunks touched by a hole, drawn at full detail from an index list without the missing cells.</summary>
    internal readonly record struct CutChunk(GpuBuffer? Indices, int GridCount, int TotalCount);
    private readonly Dictionary<int, CutChunk> _cutChunks = [];
    private int _holesVersion;
    private readonly TexelRegions _changedHeights = new();
    private readonly GpuPatch _vertexPatch;
    private readonly SortedSet<int> _staleChunks = [];

    /// <summary>Grows when chunks take new heights and with them new bounds.</summary>
    internal int ShapeVersion { get; private set; }

    /// <summary>Layer weights over the terrain. Change them through <see cref="Paint"/> and <see cref="AutoPaint"/> so the GPU copy follows.</summary>
    public SplatMap Splat { get; }

    public IReadOnlyList<TerrainLayer> Layers { get; }

    /// <summary>Grass grown on the terrain; null for none. Replace the object to change a setting.</summary>
    public GrassSettings? Grass { get; set; }

    internal SplatTexture SplatTexture { get; }
    /// <summary>The layers each patch of the splat map holds, one bit each: the shader reads only those.</summary>
    internal SplatTexture PatchTexture { get; }
    internal TerrainMaterial Material { get; }

    /// <summary>Raised with the texels that changed whenever the splat map is painted.</summary>
    internal event Action<TexelRect>? SplatChanged;

    /// <summary>Raised with the cells that changed once the drawn terrain has followed <see cref="Vultured.Heightfield.Holes"/>.</summary>
    internal event Action<TexelRect>? HolesChanged;

    /// <summary>Raised with the samples that changed once the drawn terrain has followed the heights.</summary>
    internal event Action<TexelRect>? HeightsChanged;
    private TexelRect _changedCells;

    IReadOnlyList<string> ITerrainGround.LayerNames => [.. Layers.Select(layer => layer.Name)];

    internal TerrainGeometry Geometry { get; }

    /// <summary>The scattered trees and bushes, or null. Set by <see cref="ScatterVegetation"/>.</summary>
    internal VegetationSet? Vegetation { get; private set; }

    /// <summary>Plants placed by the last <see cref="ScatterVegetation"/>.</summary>
    public int VegetationCount => Vegetation?.Count ?? 0;
    internal Silk.NET.Vulkan.Buffer VertexBuffer => _vertices.Handle;
    internal Silk.NET.Vulkan.Buffer IndexBuffer => _indices.Handle;

    public int ChunkCount => Geometry.Chunks.Length;

    /// <param name="layers">One to <see cref="SplatMap.MaxLayers"/> layers; defaults to grass, dirt, rock and snow.</param>
    public Terrain(GraphicsDevice gd, Heightfield heightfield, TerrainOptions? options = null,
        IReadOnlyList<TerrainLayer>? layers = null)
    {
        _gd = gd;
        Heightfield = heightfield;
        Options = options ?? new TerrainOptions();
        Geometry = new TerrainGeometry(heightfield, Options.ChunkCells);
        _vertices = GpuBuffer.CreateWithData<Vertex>(gd, Geometry.Vertices, BufferUsageFlags.VertexBufferBit);
        _indices = GpuBuffer.CreateWithData<ushort>(gd, Geometry.Indices, BufferUsageFlags.IndexBufferBit);

        Layers = layers ?? TerrainLayer.Defaults();
        if (Layers.Count is 0 or > SplatMap.MaxLayers)
            throw new ArgumentException($"A terrain needs 1 to {SplatMap.MaxLayers} layers, not {Layers.Count}.", nameof(layers));
        Material = new TerrainMaterial(gd, Layers, Options);
        Splat = new SplatMap(Options.SplatResolution, heightfield.Origin, heightfield.WorldSize, Layers.Count);
        SplatTexture = new SplatTexture(gd, Options.SplatResolution, Splat.SliceCount, Format.R8G8B8A8Unorm, 4, Filter.Linear, "Terrain splat map");
        PatchTexture = new SplatTexture(gd, Splat.PatchesPerSide, null, Format.R16Uint, 2, Filter.Nearest, "Terrain layer patches");
        Splat.TakeDirty();
        _vertexPatch = new GpuPatch(gd, "Terrain vertices");
        heightfield.Holes.Changed += OnHolesChanged;
        heightfield.HeightsChanged += OnHeightsChanged;
        heightfield.CoverChanged += OnCoverChanged;
        _changedCells = new(0, 0, heightfield.Samples - 1, heightfield.Samples - 1);
    }

    private void OnHolesChanged(TexelRect cells) => _changedCells = _changedCells.Union(cells);

    private void OnCoverChanged(TexelRect samples)
    {
        Splat.Follow(Heightfield, samples, cover: true);
        FlushSplat();
        Vegetation?.Follow(Heightfield, samples);
    }

    private void OnHeightsChanged(HeightChange change)
    {
        _changedHeights.Add(change.Rect);
        // Scripts read the layers right after an edit, and so do the surfaces under wheels and feet.
        Splat.Follow(Heightfield, change.Rect);
        FlushSplat();
        Vegetation?.Follow(Heightfield, change.Rect);
    }

    /// <summary>Makes what is drawn follow the heights and holes. The renderer calls it before it uses the terrain in a frame.</summary>
    internal void Refresh()
    {
        RefreshHeights();
        RefreshHoles();
    }

    private void RefreshHeights()
    {
        if (_changedHeights.IsEmpty) return;
        ShapeVersion++;
        foreach (var changed in _changedHeights.Take())
        {
            _staleChunks.UnionWith(Geometry.Update(Heightfield, changed));
            HeightsChanged?.Invoke(changed);
        }
    }

    /// <summary>Copies the chunks that changed since the last upload.</summary>
    internal void RecordUploads(CommandBuffer cmd, int frameIndex)
    {
        if (_staleChunks.Count == 0) return;
        var vertices = System.Runtime.InteropServices.MemoryMarshal.AsBytes(Geometry.Vertices.AsSpan());
        var size = vertices.Length / Geometry.Chunks.Length;
        _vertexPatch.Begin(frameIndex, _staleChunks.Count * size);
        foreach (var chunk in _staleChunks) _vertexPatch.Add(vertices.Slice(chunk * size, size), (ulong)chunk * (ulong)size);
        _vertexPatch.Record(cmd, VertexBuffer, PipelineStageFlags2.VertexInputBit, AccessFlags2.VertexAttributeReadBit);
        _staleChunks.Clear();
    }

    private void RefreshHoles()
    {
        if (_holesVersion == Heightfield.Holes.Version) return;
        _holesVersion = Heightfield.Holes.Version;
        var changed = _changedCells;
        _changedCells = default;
        var size = Geometry.ChunkCells;
        var last = Geometry.ChunksPerSide - 1;
        // A cut chunk also decides which skirts its neighbours need, so the ring around the change is made again as well.
        int x0 = Math.Max(changed.X / size - 2, 0), x1 = Math.Min((changed.X + changed.Width) / size + 2, last);
        int z0 = Math.Max(changed.Y / size - 2, 0), z1 = Math.Min((changed.Y + changed.Height) / size + 2, last);
        for (var z = z0; z <= z1; z++)
        for (var x = x0; x <= x1; x++)
        {
            var chunk = z * Geometry.ChunksPerSide + x;
            if (_cutChunks.Remove(chunk, out var old)) old.Indices?.Dispose();
            if (!Geometry.IsCut(Heightfield.Holes, x, z)) continue;
            var (indices, grid) = Geometry.CutIndices(Heightfield.Holes, x, z);
            _cutChunks[chunk] = new(indices.Length == 0 ? null
                : GpuBuffer.CreateWithData<ushort>(_gd, indices, BufferUsageFlags.IndexBufferBit, "Terrain chunk with a hole"), grid, indices.Length);
        }
        Vegetation?.HideInHoles(Heightfield);
        HolesChanged?.Invoke(changed);
    }

    internal bool TryGetCut(int chunk, out CutChunk cut) => _cutChunks.TryGetValue(chunk, out cut);

    public float GetHeight(float x, float z) => Heightfield.GetHeight(x, z);

    public Vector3 GetNormal(float x, float z) => Heightfield.GetNormal(x, z);

    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out float distance) =>
        Heightfield.Raycast(origin, direction, maxDistance, out distance);

    /// <summary>
    /// Replaces the terrain's trees and bushes with a fresh scatter that follows each kind's rules against the
    /// terrain's current heights, slopes and layers. Call it again after repainting to regrow them.
    /// </summary>
    public void ScatterVegetation(IReadOnlyList<VegetationKind> kinds, int seed = 1)
    {
        // The previous set may still be in flight on the GPU, so it lives until the terrain is disposed.
        Vegetation = new VegetationSet(_gd, Heightfield, Splat, kinds, seed);
        _vegetationSets.Add(Vegetation);
        Vegetation.HideInHoles(Heightfield);
    }

    /// <summary>
    /// Paints a layer on the CPU immediately and schedules a GPU update for the next rendered frame. See <see cref="SplatMap.Paint"/>.
    /// </summary>
    /// <param name="center">World X and Z.</param>
    public void Paint(int layer, Vector2 center, float radius, float strength, float falloff)
    {
        Splat.Paint(layer, center, radius, strength, falloff);
        FlushSplat();
    }

    /// <summary>Fills the splat map from height and slope rules. See <see cref="SplatMap.AutoPaint"/>.</summary>
    public void AutoPaint(ReadOnlySpan<SplatRule> rules, int fallbackLayer = 0)
    {
        Splat.AutoPaint(Heightfield, rules, fallbackLayer);
        FlushSplat();
    }

    private void FlushSplat()
    {
        var dirty = Splat.TakeDirty();
        if (dirty.IsEmpty) return;
        SplatTexture.MarkDirty(dirty);
        PatchTexture.MarkDirty(Splat.PatchesOf(dirty));
        SplatChanged?.Invoke(dirty);
    }

    public void Dispose()
    {
        Heightfield.Holes.Changed -= OnHolesChanged;
        Heightfield.HeightsChanged -= OnHeightsChanged;
        Heightfield.CoverChanged -= OnCoverChanged;
        _vertexPatch.Dispose();
        foreach (var cut in _cutChunks.Values) cut.Indices?.Dispose();
        foreach (var set in _vegetationSets) set.Dispose();
        SplatTexture.Dispose();
        PatchTexture.Dispose();
        Material.Dispose();
        _vertices.Dispose();
        _indices.Dispose();
    }
}
