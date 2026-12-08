using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// The per-frame values of the post chain (bloom, tone mapping with grading, FXAA), packed once for both backends:
/// the desktop pushes <see cref="Grade"/> and <see cref="Finish"/> to tonemap.frag, the web player sends all three
/// vectors to the matching passes in mesh.wgsl.
/// </summary>
/// <param name="Grade">Contrast, saturation, temperature, exposure.</param>
/// <param name="Finish">Vignette, film grain, frame number for the grain, unused.</param>
/// <param name="Effects">Strength of each bloom level added to the HDR image, 1 with FXAA on, unused, unused.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct PostUniforms(Vector4 Grade, Vector4 Finish, Vector4 Effects)
{
    /// <summary>The bloom chain halves the image this many times.</summary>
    internal const int BloomLevels = 5;

    /// <summary>The grain pattern repeats after this many frames, which keeps the frame number exact in a float.</summary>
    internal const int GrainPeriod = 1024;

    internal static PostUniforms Create(PostProcessSettings settings, float exposure, float bloomStrength, ulong frame) =>
        new(new Vector4(settings.Contrast, settings.Saturation, settings.Temperature, exposure),
            new Vector4(settings.Vignette, settings.FilmGrain, frame % GrainPeriod, 0),
            // Every level contributes, so dividing keeps the strength independent of the level count.
            new Vector4(bloomStrength / BloomLevels, settings.Fxaa ? 1 : 0, 0, 0));
}
