using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// The per-frame values of the post chain (bloom, tone mapping with grading, FXAA), packed once for both backends:
/// the desktop pushes all but <see cref="Effects"/> to tonemap.frag, the web player sends every
/// vector to the matching passes in mesh.wgsl.
/// </summary>
/// <param name="Grade">Contrast, saturation, temperature, exposure.</param>
/// <param name="Finish">Vignette, film grain, frame number for the grain, <see cref="ToneMapping"/>.</param>
/// <param name="Effects">Strength of each bloom level added to the HDR image, 1 with FXAA on, 1 to meter the picture, unused.</param>
/// <param name="Lift">Lift, green-magenta tint.</param>
/// <param name="Gamma">Gamma, levels per channel of the colour table (0 without one).</param>
/// <param name="Gain">Gain, strength of the colour table.</param>
/// <param name="FilterRedGreen">What the player's colour filter adds to red, then to green (<see cref="ColorFilterShift"/>).</param>
/// <param name="FilterBlue">What it adds to blue, two unused.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct PostUniforms(Vector4 Grade, Vector4 Finish, Vector4 Effects, Vector4 Lift, Vector4 Gamma, Vector4 Gain,
    Vector4 FilterRedGreen, Vector4 FilterBlue)
{
    /// <summary>The bloom chain halves the image this many times.</summary>
    internal const int BloomLevels = 5;

    /// <summary>The grain pattern repeats after this many frames, which keeps the frame number exact in a float.</summary>
    internal const int GrainPeriod = 1024;

    internal static PostUniforms Create(PostProcessSettings settings, float exposure, float bloomStrength, ulong frame, int lutSize = 0) =>
        new(new Vector4(settings.Contrast, settings.Saturation, settings.Temperature, exposure),
            new Vector4(settings.Vignette, settings.FilmGrain, frame % GrainPeriod, (float)settings.ToneMapping),
            // Every level contributes, so dividing keeps the strength independent of the level count.
            new Vector4(bloomStrength / BloomLevels, settings.Fxaa ? 1 : 0, settings.AutoExposure ? 1 : 0, 0),
            new Vector4(settings.Lift, settings.Tint),
            new Vector4(settings.Gamma, settings.LutStrength > 0 ? lutSize : 0),
            new Vector4(settings.Gain, settings.LutStrength),
            new Vector4(settings.Filter.Red, settings.Filter.Green.X, settings.Filter.Green.Y), new Vector4(settings.Filter.Blue, 0, 0));
}

/// <summary>
/// Where the sun lands on screen and how strongly its effects show. The strengths already include
/// the fade for a sun that is behind the camera or off screen.
/// </summary>
/// <param name="Uv">Position in 0..1 texture space, origin top left.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct SunScreen(Vector2 Uv, float AspectRatio, float GodRays, float LensFlare)
{
    /// <summary>
    /// Finds the sun on screen and scales the effects down as it leaves the view. <paramref name="yUp"/> is true for
    /// WebGPU clip space, whose Y points up, and false for Vulkan's.
    /// </summary>
    internal static SunScreen Project(Matrix4x4 viewProjection, Vector3 towardSun, float irradianceFade, float aspectRatio,
        float godRays, float lensFlare, bool yUp)
    {
        if ((godRays <= 0 && lensFlare <= 0) || irradianceFade <= 0) return default;
        // The sun is infinitely far, so project its direction with w = 0 (no camera translation).
        var clip = Vector4.Transform(new Vector4(towardSun, 0), viewProjection);
        if (clip.W <= 1e-4f) return default; // Behind the camera.
        var ndc = new Vector2(clip.X, clip.Y) / clip.W;
        var offscreen = Math.Max(Math.Abs(ndc.X), Math.Abs(ndc.Y));
        // Full strength on screen, gone by 1.6x the screen's half-extent: shafts and ghosts still read just past the edge.
        var t = Math.Clamp((1.6f - offscreen) / 0.6f, 0f, 1f);
        var fade = t * t * (3 - 2 * t);
        if (yUp) ndc.Y = -ndc.Y;
        return new SunScreen(ndc * 0.5f + new Vector2(0.5f), aspectRatio, godRays * fade * irradianceFade, lensFlare * fade * irradianceFade);
    }
}
