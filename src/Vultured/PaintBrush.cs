using System.Numerics;

namespace Vultured;

public enum PaintBlendMode
{
    Normal,
    Additive,
    Multiply,
    Erase,
}

/// <summary>A round brush in texel units. Color is linear RGBA in 0..1.</summary>
public sealed class PaintBrush
{
    public float Radius { get; }
    public float Hardness { get; }
    public float Opacity { get; }
    public Vector4 Color { get; }
    public PaintBlendMode BlendMode { get; }

    /// <param name="radius">Radius in texels, at least one.</param>
    /// <param name="hardness">Fraction of the radius at full strength, from 0 to 1.</param>
    /// <param name="opacity">Opacity multiplier, from 0 to 1.</param>
    /// <param name="color">Linear RGBA, from 0 to 1.</param>
    /// <param name="blendMode">How the brush combines with existing texels.</param>
    public PaintBrush(float radius, float hardness, float opacity, Vector4 color,
        PaintBlendMode blendMode = PaintBlendMode.Normal)
    {
        if (!float.IsFinite(radius) || radius < 1) throw new ArgumentOutOfRangeException(nameof(radius));
        ValidateUnit(hardness, nameof(hardness));
        ValidateUnit(opacity, nameof(opacity));
        ValidateUnit(color.X, nameof(color));
        ValidateUnit(color.Y, nameof(color));
        ValidateUnit(color.Z, nameof(color));
        ValidateUnit(color.W, nameof(color));
        if (!Enum.IsDefined(blendMode)) throw new ArgumentOutOfRangeException(nameof(blendMode));
        (Radius, Hardness, Opacity, Color, BlendMode) = (radius, hardness, opacity, color, blendMode);
    }

    private static void ValidateUnit(float value, string name)
    {
        if (!float.IsFinite(value) || value < 0 || value > 1)
            throw new ArgumentOutOfRangeException(name);
    }

    internal float Coverage(float distance) => CoverageAt(distance / Radius);

    /// <summary>Strength at <paramref name="normalized"/> distance from the centre, where 1 is the edge.</summary>
    internal float CoverageAt(float normalized)
    {
        if (normalized > 1) return 0;
        if (normalized <= Hardness) return 1;
        var t = (normalized - Hardness) / (1 - Hardness);
        return 1 - t * t * (3 - 2 * t);
    }
}
