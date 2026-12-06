using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// Heightmap terrain split into square chunks. Each chunk is culled against the camera and the sun's
/// cascades, and drawn at a level of detail chosen from its distance (geomipmapping: level L takes every
/// 2^L-th vertex, and skirts hanging below the chunk edges hide the cracks between levels).
/// Give it to <see cref="Renderer.Terrain"/> to draw it; the terrain must outlive every frame drawn with it.
/// </summary>
public sealed class Terrain : IDisposable
{
    private readonly GpuBuffer _vertices;
    private readonly GpuBuffer _indices;
    private readonly Texture[] _layerTextures;
    private readonly GraphicsDevice _gd;
    private readonly List<VegetationSet> _vegetationSets = [];

    public Heightfield Heightfield { get; }
    public TerrainOptions Options { get; }

    /// <summary>Layer weights over the terrain. Change them through <see cref="Paint"/> and <see cref="AutoPaint"/> so the GPU copy follows.</summary>
    public SplatMap Splat { get; }

    public IReadOnlyList<TerrainLayer> Layers { get; }

    /// <summary>Grass grown on the terrain; null for none. Replace the object to change a setting.</summary>
    public GrassSettings? Grass { get; set; }

    internal SplatTexture SplatTexture { get; }
    internal IReadOnlyList<Texture> LayerTextures => _layerTextures;

    /// <summary>Raised with the texels that changed whenever the splat map is painted.</summary>
    internal event Action<TexelRect>? SplatChanged;

    internal TerrainGeometry Geometry { get; }

    /// <summary>The scattered trees and bushes, or null. Set by <see cref="ScatterVegetation"/>.</summary>
    internal VegetationSet? Vegetation { get; private set; }

    /// <summary>Plants placed by the last <see cref="ScatterVegetation"/>.</summary>
    public int VegetationCount => Vegetation?.Count ?? 0;
    internal Silk.NET.Vulkan.Buffer VertexBuffer => _vertices.Handle;
    internal Silk.NET.Vulkan.Buffer IndexBuffer => _indices.Handle;

    public int ChunkCount => Geometry.Chunks.Length;

    /// <param name="layers">Exactly four layers; defaults to grass, dirt, rock and snow.</param>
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
        if (Layers.Count != SplatMap.LayerCount)
            throw new ArgumentException($"A terrain needs exactly {SplatMap.LayerCount} layers.", nameof(layers));
        _layerTextures = [.. Layers.Select(l => new Texture(gd, l.Size, l.Size, l.Rgba, srgb: true))];
        Splat = new SplatMap(Options.SplatResolution, heightfield.Origin, heightfield.WorldSize);
        SplatTexture = new SplatTexture(gd, Options.SplatResolution);
        Splat.TakeDirty();
    }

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
        SplatChanged?.Invoke(dirty);
    }

    public void Dispose()
    {
        foreach (var set in _vegetationSets) set.Dispose();
        SplatTexture.Dispose();
        foreach (var texture in _layerTextures) texture.Dispose();
        _vertices.Dispose();
        _indices.Dispose();
    }
}
