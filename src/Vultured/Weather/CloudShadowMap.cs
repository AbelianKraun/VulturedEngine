using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vultured;

/// <summary>Where the map of the cloud shadows lies and how dark they are, shared by the desktop renderer and the web player.</summary>
/// <param name="Map">Strength (0 when off), metres that map to half of an axis, and the map's centre on the base of the clouds.</param>
/// <param name="Sun">Metres towards the sun per metre up, softness in metres, and the share of the sun the weather lets through.</param>
internal readonly record struct CloudShadowMap(Vector4 Map, Vector4 Sun)
{
    /// <summary>Side in texels.</summary>
    internal const int Size = 512;

    /// <param name="shape">Coverage, density, base altitude and thickness of the clouds.</param>
    /// <param name="noiseScale">How much finer than usual the noise of the clouds is, or 0.</param>
    /// <param name="toSun">Unit vector towards the sun.</param>
    /// <param name="sunShare">Share of the sunlight the weather lets through.</param>
    internal static CloudShadowMap Create(in Lighting lighting, Vector4 shape, float noiseScale, Vector3 toSun, float sunShare, Vector3 camera)
    {
        // Towards the horizon the shadows would stretch without end, so they fade first.
        var strength = lighting.CloudShadowStrength * Math.Clamp((toSun.Y - 0.05f) / 0.1f, 0, 1);
        if (strength <= 0 || !CloudHistory.Visible(shape)) return default;
        var slope = new Vector2(toSun.X, toSun.Z) / toSun.Y;
        var center = new Vector2(camera.X, camera.Z) + slope * (shape.Z - camera.Y);
        return new(new(strength, 1500 / Math.Max(1, noiseScale), center.X, center.Y),
            new(slope, lighting.CloudShadowSoftness, Math.Max(0.01f, sunShare)));
    }
}

/// <summary>The regions in the layout of the shaders' Frame.</summary>
[InlineArray(WeatherRendering.MaxRegions)]
internal struct WeatherRegionArray
{
    private GpuWeatherRegion _first;
}
