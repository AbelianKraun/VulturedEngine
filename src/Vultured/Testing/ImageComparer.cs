using StbImageSharp;

namespace Vultured.Testing;

/// <summary>An RGBA8 picture, top row first.</summary>
public sealed record Picture(int Width, int Height, byte[] Rgba)
{
    public static Picture Load(string path)
    {
        using var stream = File.OpenRead(path);
        var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
        return new Picture(image.Width, image.Height, image.Data);
    }
}

/// <param name="DifferingPixels">Pixels where some colour channel differs by more than the threshold.</param>
/// <param name="TotalPixels">Pixels compared.</param>
/// <param name="MaxChannelDifference">Largest single-channel difference anywhere, 0-255.</param>
/// <param name="Psnr">Peak signal-to-noise ratio over RGB in dB; infinity for identical pictures.</param>
public readonly record struct ComparisonResult(
    long DifferingPixels, long TotalPixels, int MaxChannelDifference, double Psnr)
{
    public double DifferingFraction => TotalPixels == 0 ? 0 : (double)DifferingPixels / TotalPixels;
}

public static class ImageComparer
{
    /// <summary>Compares two same-size pictures. A pixel differs when any of its R, G, B channels is off by more than <paramref name="threshold"/>.</summary>
    /// <param name="diff">With <paramref name="makeDiff"/>, receives a picture with differing pixels in red over a dimmed copy of the reference.</param>
    public static ComparisonResult Compare(Picture reference, Picture actual, int threshold, out Picture? diff, bool makeDiff = false)
    {
        if (reference.Width != actual.Width || reference.Height != actual.Height)
            throw new ArgumentException(
                $"Size differs: reference {reference.Width}x{reference.Height}, actual {actual.Width}x{actual.Height}.");

        var pixels = reference.Width * reference.Height;
        var diffRgba = makeDiff ? new byte[pixels * 4] : null;
        long differing = 0;
        var maxDifference = 0;
        double squareSum = 0;
        for (var p = 0; p < pixels; p++)
        {
            var i = p * 4;
            var pixelMax = 0;
            for (var c = 0; c < 3; c++)
            {
                var d = Math.Abs(reference.Rgba[i + c] - actual.Rgba[i + c]);
                squareSum += d * d;
                if (d > pixelMax) pixelMax = d;
            }
            if (pixelMax > maxDifference) maxDifference = pixelMax;
            var isDifferent = pixelMax > threshold;
            if (isDifferent) differing++;
            if (diffRgba is null) continue;
            if (isDifferent)
            {
                // Brighter red for bigger errors, so a faint smear and a missing object read differently.
                diffRgba[i] = (byte)Math.Min(255, 128 + pixelMax);
            }
            else
            {
                for (var c = 0; c < 3; c++) diffRgba[i + c] = (byte)(reference.Rgba[i + c] / 3);
            }
            diffRgba[i + 3] = 255;
        }

        var mse = squareSum / (pixels * 3.0);
        var psnr = mse == 0 ? double.PositiveInfinity : 10 * Math.Log10(255.0 * 255.0 / mse);
        diff = diffRgba is null ? null : new Picture(reference.Width, reference.Height, diffRgba);
        return new ComparisonResult(differing, pixels, maxDifference, psnr);
    }
}
