using System.Numerics;

namespace Vultured;

public enum DisplacementMode { None, Parallax, Tessellation }

/// <summary>Relief on the red channel of a linear height texture, in world metres.</summary>
public readonly record struct DisplacementSettings
{
    internal const int HardwareMaxFactor = 64;
    public DisplacementMode Mode { get; init; }
    public float HeightScale { get; init; } = 0.08f;
    public float MidLevel { get; init; } = 0.5f;
    public bool ParallaxDepthWrite { get; init; }
    public int MaxTessellationFactor { get; init; } = 24;

    public DisplacementSettings() { }
    public static DisplacementSettings Default => new();

    internal Vector4 Pack(bool hasHeightMap, bool supportsTessellation)
    {
        if (!hasHeightMap || !float.IsFinite(HeightScale) || HeightScale <= 0) return default;
        var mode = Mode switch
        {
            DisplacementMode.Tessellation when supportsTessellation => 3,
            DisplacementMode.Parallax or DisplacementMode.Tessellation => ParallaxDepthWrite ? 2 : 1,
            _ => 0,
        };
        if (mode == 0) return default;
        return new(HeightScale, float.IsFinite(MidLevel) ? Math.Clamp(MidLevel, 0, 1) : 0.5f,
            Math.Clamp(MaxTessellationFactor, 1, HardwareMaxFactor), mode);
    }
}

internal static class DisplacementMath
{
    // Match displacement_fragment.glsl and displacement.tesc.
    public static int ParallaxSteps(float cosine) => (int)MathF.Ceiling(32 - 24 * Math.Clamp(cosine, 0, 1));

    public static float Refine(float before, float after) =>
        Math.Clamp(before / MathF.Max(before - after, 1e-6f), 0, 1);

    public static float EdgeFactor(Vector4 a, Vector4 b, Vector3 worldA, Vector3 worldB, Vector3 camera, Vector2 viewport, float maximum)
    {
        if (a.W <= 1e-4f || b.W <= 1e-4f) return maximum;
        var edge = new Vector2(a.X / a.W - b.X / b.W, a.Y / a.W - b.Y / b.W) * viewport * 0.5f;
        var distance = Vector3.Distance((worldA + worldB) * 0.5f, camera);
        return Math.Clamp(edge.Length() / (3 * MathF.Max(1, distance / 16)), 1, maximum);
    }
}
