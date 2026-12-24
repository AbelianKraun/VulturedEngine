using System.Numerics;

namespace Vultured;

public enum GroundStampShape { Ellipse, Box, Foot }

/// <summary>A mark to press into the ground with <see cref="SceneGroundMarks.Stamp(GroundStamp)"/>.</summary>
/// <param name="Position">The middle of the mark, on the ground.</param>
/// <param name="Size">Metres across and along.</param>
public readonly record struct GroundStamp(Vector3 Position, Vector2 Size)
{
    public GroundStampShape Shape { get; init; }
    /// <summary>Radians the mark is turned around the Y axis. At 0 its length lies along Z and its toes point to -Z, as a node's do.</summary>
    public float Angle { get; init; }
    /// <summary>How deep it goes as a share of how soft the ground is, 0 to 1.</summary>
    public float Pressure { get; init; } = 1;
    /// <summary>Metres it goes in at most; null leaves it to the ground.</summary>
    public float? Depth { get; init; }
    /// <summary>The softness of the ground; null takes that of what lies at <see cref="Position"/>.</summary>
    public SurfaceMarks? Marks { get; init; }

    public GroundStamp() : this(default, Vector2.One) { }
}

/// <summary>The ground at a point: see <see cref="SceneGroundMarks.Read"/>.</summary>
/// <param name="Depth">Metres it is pressed in; negative on a raised rim.</param>
/// <param name="Age">Seconds since it was last pressed.</param>
/// <param name="Marks">The softness of the ground that took the mark.</param>
public readonly record struct GroundMark(float Depth, float Age, SurfaceMarks Marks);
