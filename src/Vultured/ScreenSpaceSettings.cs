using System.Numerics;

namespace Vultured;

/// <summary>Optional screen-space indirect lighting. Distances are in world units.</summary>
public sealed class ScreenSpaceSettings
{
    public bool AmbientOcclusion { get; set; }
    public bool Reflections { get; set; }
    public float OcclusionRadius { get; set; } = 1.5f;
    public float OcclusionStrength { get; set; } = 1f;
    public float ReflectionDistance { get; set; } = 25f;
    public float ReflectionThickness { get; set; } = 0.18f;

    /// <summary>These settings without the effects that are not allowed.</summary>
    internal ScreenSpaceSettings Limit(bool occlusion, bool reflections)
    {
        if ((occlusion || !AmbientOcclusion) && (reflections || !Reflections)) return this;
        var limited = (ScreenSpaceSettings)MemberwiseClone();
        (limited.AmbientOcclusion, limited.Reflections) = (AmbientOcclusion && occlusion, Reflections && reflections);
        return limited;
    }

    internal Vector4 Parameters => new(
        Clamp(OcclusionRadius, 0.05f, 20f, 1.5f), Clamp(ReflectionDistance, 1f, 100f, 25f),
        Clamp(ReflectionThickness, 0.01f, 2f, 0.18f), Clamp(OcclusionStrength, 0f, 1f, 1f));

    private static float Clamp(float value, float min, float max, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}

internal static class ScreenSpaceMath
{
    public const float ReflectionEdgeWidth = 0.08f;
    public const float ReflectionFadeStart = 0.35f;
    public const float ReflectionFadeEnd = 0.65f;

    // CPU reference for the analytic cosine-weighted slice in screen_gtao.frag.
    public static float HorizonIntegral(float horizon, float normalAngle) =>
        (MathF.Cos(normalAngle) + 2f * horizon * MathF.Sin(normalAngle) - MathF.Cos(2f * horizon - normalAngle)) * 0.25f;

    public static int MipCount(uint width, uint height) => BitOperations.Log2(Math.Max(width, height)) + 1;
    public static uint MipSize(uint size, int level) => Math.Max(1u, size >> level);

    // CPU reference for screen_reduce.frag, including texels overlapping an odd-sized footprint.
    public static (uint Start, uint End) MipFootprint(uint index, uint sourceSize, uint destinationSize) =>
        (index * sourceSize / destinationSize, ((index + 1) * sourceSize + destinationSize - 1) / destinationSize);

    public static float ReflectionEdgeFade(Vector2 uv) =>
        SmoothStep(0f, ReflectionEdgeWidth, Math.Min(Math.Min(uv.X, 1f - uv.X), Math.Min(uv.Y, 1f - uv.Y)));

    public static float ReflectionRoughnessFade(float roughness) =>
        1f - SmoothStep(ReflectionFadeStart, ReflectionFadeEnd, roughness);

    private static float SmoothStep(float start, float end, float value)
    {
        var t = Math.Clamp((value - start) / (end - start), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
