using System.Numerics;

namespace Vultured;

internal static class FogMath
{
    public const int Width = LightClusters.TilesX * 10;
    public const int Height = LightClusters.TilesY * 10;
    public const int Slices = LightClusters.Slices * 2;

    /// <summary>Cells across and down of a fog grid.</summary>
    public static (uint Width, uint Height) Size(FogDetail detail) => detail == FogDetail.Half ? (Width / 2u, Height / 2u) : (Width, Height);

    /// <summary>Most samples of one light's shadow map per cell. A half grid takes the lowest quality at most.</summary>
    public static int BeamSamples(FogBeamQuality quality, FogDetail detail) => quality switch
    {
        FogBeamQuality.Off => 0,
        FogBeamQuality.Low => 2,
        _ when detail == FogDetail.Half => 2,
        FogBeamQuality.High => 8,
        _ => 4,
    };

    public static float LogDepthRange(float near, float far) => MathF.Log(far / near);

    /// <summary>
    /// Extinction at the base height. Weather can only thicken the scene's own fog: an enabled scene fog keeps its
    /// density under a lighter preset, and the preset's density fills in when the scene fog is off or thinner.
    /// </summary>
    public static float Density(VolumetricFogSettings settings, WeatherState? weather) =>
        MathF.Max(settings.Enabled ? settings.Density : 0, weather?.FogDensity ?? 0);

    /// <summary>
    /// CPU reference for extinctionAt in fog_inject.comp before the noise: height fog at <paramref name="baseDensity"/>
    /// plus the added volumes, scaled by what every clear volume leaves.
    /// </summary>
    public static float LocalDensity(VolumetricFogSettings settings, float baseDensity, Vector3 p)
    {
        var density = baseDensity * MathF.Exp(-settings.HeightFalloff * MathF.Max(p.Y - settings.BaseHeight, 0));
        var kept = 1f;
        foreach (var volume in settings.Volumes)
        {
            if (volume.Amount <= 0) continue;
            var q = Vector3.Abs(p - volume.Center) / volume.HalfExtents;
            var distance = volume.IsSphere ? q.Length() : MathF.Max(q.X, MathF.Max(q.Y, q.Z));
            var t = Math.Clamp((distance - 0.75f) / 0.25f, 0, 1);
            var weight = volume.Amount * (1 - t * t * (3 - 2 * t));
            if (volume.Blend == FogVolumeBlend.Clear) kept *= 1 - weight;
            else density += weight;
        }
        return density * kept;
    }

    // CPU reference for fog_grid.glsl and fog_integrate.comp.
    public static float SliceDepth(float slice, float near, float logDepthRange) =>
        near * MathF.Exp(logDepthRange * (slice / Slices));

    public static float SliceCoordinate(float depth, float near, float logDepthRange) =>
        Math.Clamp(MathF.Log(MathF.Max(depth, near) / near) * (Slices / logDepthRange), 0, Slices);

    public static float Phase(float cosine, float anisotropy)
    {
        var g2 = anisotropy * anisotropy;
        var denominator = 1 + g2 - 2 * anisotropy * Math.Clamp(cosine, -1, 1);
        return (1 - g2) / (4 * MathF.PI * denominator * MathF.Sqrt(denominator));
    }

    public static Vector4 Integrate(Vector4 accumulated, Vector3 scattering, float extinction, float distance)
    {
        var thickness = extinction * distance;
        var transmission = MathF.Exp(-thickness);
        var weight = thickness < 1e-3f ? distance * (1 - thickness * 0.5f) : (1 - transmission) / extinction;
        var radiance = new Vector3(accumulated.X, accumulated.Y, accumulated.Z);
        radiance += accumulated.W * weight * scattering;
        return new Vector4(radiance, accumulated.W * transmission);
    }

    public static Vector3 Jitter(uint frame)
    {
        var index = frame % 1024 + 1;
        return new Vector3(RadicalInverse(index, 2), RadicalInverse(index, 3), RadicalInverse(index, 5));
    }

    private static float RadicalInverse(uint index, uint radix)
    {
        var result = 0f;
        var scale = 1f / radix;
        while (index != 0)
        {
            result += (index % radix) * scale;
            index /= radix;
            scale /= radix;
        }
        return result;
    }
}
