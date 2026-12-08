using System.Numerics;

namespace Vultured;

/// <summary>
/// What the scene's weather does to a frame, shared by the desktop renderer and the web player: the lighting it dims,
/// the top-down depth map that tells where rain and snow reach, and the values the sky, surfaces and precipitation read.
/// </summary>
internal static class WeatherRendering
{
    /// <summary>Side in texels, side in metres and depth range in metres of the precipitation occlusion map.</summary>
    internal const int DepthSize = 512;
    internal const float DepthWidth = 64;
    internal const float DepthRange = 256;

    /// <summary>Instances drawn at full intensity: rain streaks, snowflakes, splash rings (each with four droplets).</summary>
    internal const int RainDrops = 9500, Snowflakes = 6500, Splashes = 650;

    /// <summary>Clouds thicken and darken, the sun and sky dim, and the clouds drift with the weather's wind.</summary>
    internal static FrameLighting Apply(in FrameLighting lighting, WeatherState weather) => lighting with
    {
        CloudCoverage = weather.CloudCoverage,
        CloudDensity = lighting.CloudDensity * float.Lerp(0.8f, 1.65f, weather.CloudDarkness),
        WindVelocity = weather.Wind,
        SunColor = lighting.SunColor * weather.SunIntensity,
        SkyZenith = lighting.SkyZenith * (1 - 0.38f * weather.CloudDarkness),
        SkyHorizon = lighting.SkyHorizon * (1 - 0.38f * weather.CloudDarkness),
    };

    /// <summary>
    /// The occlusion map's view: straight down from above the camera, snapped to whole texels and metres so the map
    /// does not shimmer as the camera moves. <paramref name="vulkan"/> flips Y for the Vulkan viewport; WebGPU keeps it.
    /// </summary>
    internal static Matrix4x4 Projection(Vector3 position, bool vulkan, out float top)
    {
        const float texel = DepthWidth / DepthSize;
        top = MathF.Floor(position.Y) + 112;
        var origin = new Vector3(MathF.Round(position.X / texel) * texel, top, MathF.Round(position.Z / texel) * texel);
        var ortho = Matrix4x4.CreateOrthographic(DepthWidth, DepthWidth, 0, DepthRange);
        if (vulkan) ortho.M22 = -ortho.M22;
        return Matrix4x4.CreateLookAt(origin, origin - Vector3.UnitY, -Vector3.UnitZ) * ortho;
    }

    /// <summary>Integrated wind, the cloud noise scale for the layer's thickness, and the cloud darkness.</summary>
    internal static Vector4 Drift(WeatherSystem weather, float cloudThickness) =>
        // Smaller authored cloud layers use finer noise so the cloud silhouettes still have detail.
        new(weather.WindOffset, Math.Clamp(1500 / Math.Max(1, cloudThickness), 1, 8), weather.Current.CloudDarkness);

    /// <summary>Rain, snow, wetness and snow cover: the occlusion map is drawn while any of them is above zero.</summary>
    internal static Vector4 Intensities(WeatherState weather) => new(weather.Rain, weather.Snow, weather.Wetness, weather.SnowCover);

    internal static bool Reaches(WeatherState weather) =>
        weather.Rain > 0 || weather.Snow > 0 || weather.Wetness > 0 || weather.SnowCover > 0;

    /// <summary>Instances of each precipitation kind this frame: rain streaks, snowflakes, splash rings, splash droplets.</summary>
    internal static int[] PrecipitationCounts(WeatherState weather)
    {
        var splashes = Count(weather.Rain, Splashes);
        return [Count(weather.Rain, RainDrops), Count(weather.Snow, Snowflakes), splashes, splashes * 4];
    }

    private static int Count(float intensity, int capacity) => Math.Clamp((int)MathF.Ceiling(intensity * capacity), 0, capacity);

    /// <summary>The strike position and flash of a storm's lightning, zero between strikes.</summary>
    internal static Vector4 Lightning(WeatherSystem? weather) =>
        weather is { Flash: > 0 } storm ? new Vector4(storm.StrikePosition, storm.Flash) : Vector4.Zero;

    /// <summary>The light a lightning flash casts on the scene from just above the strike, or null between strikes.</summary>
    internal static PointLight? FlashLight(WeatherSystem? weather) => weather is { Flash: > 0 } storm
        ? new PointLight(storm.StrikePosition + new Vector3(0, 7, 0), new Vector3(0.67f, 0.79f, 1) * (storm.Flash * 32000), 250)
        : null;
}
