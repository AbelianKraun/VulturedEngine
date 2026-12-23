using System.Numerics;

namespace Vultured;

/// <summary>
/// Pixels for <see cref="PostProcessSettings.LutTexture"/>: a strip of N tiles, N² pixels wide and N high, with one tile
/// per level of blue, red rising to the right and green downwards. Colours are the sRGB ones on the screen, after tone
/// mapping. Paint programs grade the picture of <see cref="Neutral"/> along with a screenshot.
/// </summary>
public static class ColorLut
{
    /// <summary>The largest table the renderer takes: 64 levels, 4096 pixels wide.</summary>
    public const int MaxSize = 64;

    internal const string Layout = "Use a strip of N tiles, N squared pixels wide and N high, with N from 2 to 64: 1024x32 for 32 levels.";

    /// <summary>The strip that changes no colour.</summary>
    public static byte[] Neutral(int size = 32) => Create(static color => color, size);

    /// <summary>The RGBA strip of <paramref name="grade"/>, which gets and returns sRGB colours from 0 to 1.</summary>
    public static byte[] Create(Func<Vector3, Vector3> grade, int size = 32)
    {
        ArgumentNullException.ThrowIfNull(grade);
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, MaxSize);
        var pixels = new byte[size * size * size * 4];
        for (var blue = 0; blue < size; blue++)
        for (var green = 0; green < size; green++)
        for (var red = 0; red < size; red++)
        {
            var color = Vector3.Clamp(grade(new Vector3(red, green, blue) / (size - 1)), Vector3.Zero, Vector3.One) * 255;
            var at = (green * size * size + blue * size + red) * 4;
            (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) =
                ((byte)MathF.Round(color.X), (byte)MathF.Round(color.Y), (byte)MathF.Round(color.Z), 255);
        }
        return pixels;
    }

    /// <summary>Levels per channel of a strip, or 0 when the image has another layout.</summary>
    internal static int Size(int width, int height) => height is >= 2 and <= MaxSize && width == height * height ? height : 0;
}
