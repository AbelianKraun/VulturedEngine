namespace Vultured;

/// <summary>Rendering and surface displacement models for an ocean.</summary>
public enum WaterPreset { Gerstner, Realistic, Stylized }

/// <summary>Serializable settings for the optional ocean authored in a scene.</summary>
public sealed record OceanSettings
{
    internal const float DefaultSpeed = 14;
    internal const float DefaultDirection = 28;
    public WaterPreset Preset { get; init; }
    public float Elevation { get; init; }
    public float WindSpeed { get; init; } = DefaultSpeed;
    public float WindDirectionDegrees { get; init; } = DefaultDirection;
}
