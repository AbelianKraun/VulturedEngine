using System.Numerics;
using System.Text.Json.Serialization;

namespace Vultured;

public sealed record LandscapeSettings
{
    public string? Heightmap { get; init; }
    public int Samples { get; init; } = 129;
    public int Seed { get; init; } = 7;
    public float Size { get; init; } = 64;
    public float Height { get; init; } = 8;
    public float BaseHeight { get; init; } = -1;
    public ErosionSettings? Erosion { get; init; }
    /// <summary>World height where snow starts. Null uses three quarters of the landscape height range.</summary>
    public float? SnowLine { get; init; }
    public float SnowMaxSlopeDegrees { get; init; } = 90;
    public ScatterBrush? Scatter { get; init; }
    public TerrainOptions Options { get; init; } = new() { ChunkCells = 32, SplatResolution = 256 };
    public GrassSettings? Grass { get; init; }
    public bool Conifers { get; init; }
    public bool Broadleaves { get; init; }
    public bool Bushes { get; init; }
    public bool Collision { get; init; }
    public LandscapeLayer[]? Layers { get; init; }
    public LandscapeBrush[]? Brushes { get; init; }
}

public sealed record LandscapeLayer(string? Texture, float Tiling, float Roughness)
{
    /// <summary>What the ground is made of where this layer covers most: the asset key of a <see cref="SurfaceType"/>, or a name a script registered.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Surface { get; init; }

    /// <summary>The surface of the layer with the most weight.</summary>
    internal static string? SurfaceOf(LandscapeLayer[] layers, Vector4 weights)
    {
        var best = 0;
        for (var index = 1; index < 4; index++)
            if (weights[index] > weights[best]) best = index;
        return best < layers.Length ? layers[best].Surface : null;
    }
}
public sealed record LandscapeBrush(int Layer, Vector2 Center, float Radius, float Strength, float Falloff);
