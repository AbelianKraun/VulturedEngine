using System.Numerics;

namespace Vultured;

internal static class ToonWaves
{
    // kx, kz, amplitude, angular frequency. Shared with both surface shader stages.
    internal static readonly Vector4[] Waves =
    [
        new(0.48f, 0.24f, 0.28f, 1.8f),
        new(-0.27f, 0.72f, 0.15f, 2.4f),
        new(1.10f, -0.36f, 0.07f, 3.1f),
    ];

    internal static float Height(Vector2 position, float seconds)
    {
        var height = 0f;
        foreach (var wave in Waves)
            height += wave.Z * MathF.Sin(Vector2.Dot(position, new Vector2(wave.X, wave.Y)) - wave.W * seconds);
        return height;
    }
}
