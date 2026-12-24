namespace Vultured;

/// <summary>Sizes of pictures: what fits the graphics card, and one shape inside another.</summary>
internal static class PictureLimits
{
    /// <summary>An 8K frame.</summary>
    private const long Most = 7680L * 4320;

    /// <summary>Pixels to draw at once with a graphics card of <paramref name="memory"/> bytes: its render targets may take a third.</summary>
    internal static long Pixels(ulong memory, int samples) => (long)Math.Min(Most, memory / 3 / (ulong)(100 + 12 * samples));

    /// <summary>Drops supersampling and then shrinks a picture until it fits.</summary>
    internal static (int Width, int Height, bool Supersampled) Fit(int width, int height, bool supersampled, int side, long pixels)
    {
        if (supersampled && (Math.Max(width, height) * 2 > side || (long)width * height * 4 > pixels)) supersampled = false;
        if (supersampled) return (width, height, true);
        var scale = Math.Min(1, Math.Min((double)side / Math.Max(width, height), Math.Sqrt(pixels / ((double)width * height))));
        return scale >= 1 ? (width, height, false) : (Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)), false);
    }

    /// <summary>The largest area of the source's shape in the middle of the target. A pixel of rounding is no bar.</summary>
    internal static (int X, int Y, int Width, int Height) Fit(int sourceWidth, int sourceHeight, int width, int height)
    {
        var (wide, high) = ((double)height * sourceWidth / sourceHeight, (double)width * sourceHeight / sourceWidth);
        if (Math.Abs(wide - width) <= 2 || Math.Abs(high - height) <= 2) return (0, 0, width, height);
        var (fitWidth, fitHeight) = wide < width ? ((int)Math.Round(wide), height) : (width, (int)Math.Round(high));
        return ((width - fitWidth) / 2, (height - fitHeight) / 2, fitWidth, fitHeight);
    }
}
