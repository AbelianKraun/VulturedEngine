namespace Vultured;

public sealed record TerrainOptions
{
    /// <summary>Cells per chunk side: a power of two from 8 to 128. The heightfield must be a multiple of it plus one.</summary>
    public int ChunkCells { get; init; } = 64;

    /// <summary>
    /// Distance from the camera to a chunk within which it uses full detail. Each further doubling of the
    /// distance halves the chunk's resolution.
    /// </summary>
    public float LodDistance { get; init; } = 100f;

    /// <summary>Texels per side of the layer weight map.</summary>
    public int SplatResolution { get; init; } = 1024;

    /// <summary>Blend talus and sheltered snow, with broad triplanar texture detail on exposed rock.</summary>
    public bool AlpineMaterials { get; init; }
}
