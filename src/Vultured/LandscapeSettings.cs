using System.Numerics;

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

public sealed record LandscapeLayer(string? Texture, float Tiling, float Roughness);
public sealed record LandscapeBrush(int Layer, Vector2 Center, float Radius, float Strength, float Falloff);
