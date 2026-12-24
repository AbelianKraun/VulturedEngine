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

    /// <summary>
    /// Pixels per side of the layers' images on the GPU, 1 to 4096, which all layers share. 0 takes the largest image's
    /// side; smaller images are enlarged. Lower it when many layers have large images.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int LayerResolution { get; init; }
}
