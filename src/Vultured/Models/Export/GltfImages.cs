namespace Vultured;

/// <summary>Turns the images of a model into the PNG and JPEG files glTF takes.</summary>
internal static class GltfImages
{
    internal static bool IsPng(ReadOnlySpan<byte> bytes) => bytes.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']);
    internal static bool IsJpeg(ReadOnlySpan<byte> bytes) => bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]);

    internal static byte[] Png(int width, int height, ReadOnlySpan<byte> rgba)
    {
        using var output = new MemoryStream();
        PngEncoder.Write(output, width, height, rgba);
        return output.ToArray();
    }

    /// <param name="srgb">The image holds colors, which are averaged as light when it shrinks.</param>
    public static byte[] Encode(byte[] content, GltfExportSettings settings, bool srgb)
    {
        var (png, jpeg) = (IsPng(content), IsJpeg(content));
        var asIs = settings.TextureFormat switch { GltfTextureFormat.Png => png, GltfTextureFormat.Jpeg => jpeg, _ => png || jpeg };
        if (asIs && settings.MaxTextureSize == 0) return content;
        using var input = new MemoryStream(content, writable: false);
        var image = CookedTexture.ReadImage(input);
        var (width, height, pixels) = (image.Width, image.Height, image.Data);
        var shrinks = settings.MaxTextureSize > 0 && Math.Max(width, height) > settings.MaxTextureSize;
        if (asIs && !shrinks) return content;
        if (shrinks)
        {
            var ratio = settings.MaxTextureSize / (float)Math.Max(width, height);
            var (smallWidth, smallHeight) = (Math.Max(1, (int)MathF.Round(width * ratio)), Math.Max(1, (int)MathF.Round(height * ratio)));
            pixels = Shrink(pixels, width, height, smallWidth, smallHeight, srgb);
            (width, height) = (smallWidth, smallHeight);
        }
        var toJpeg = settings.TextureFormat == GltfTextureFormat.Jpeg || settings.TextureFormat == GltfTextureFormat.Keep && jpeg;
        if (!toJpeg || HasAlpha(pixels)) return Png(width, height, pixels);
        using var output = new MemoryStream();
        JpegEncoder.Write(output, width, height, pixels, settings.JpegQuality);
        return output.ToArray();
    }

    private static bool HasAlpha(byte[] rgba)
    {
        for (var i = 3; i < rgba.Length; i += 4)
            if (rgba[i] != 255) return true;
        return false;
    }

    private static readonly float[] Linear = [.. Enumerable.Range(0, 256).Select(value => ToLinear(value / 255f))];

    internal static float ToLinear(float value) => value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
    internal static float ToSrgb(float value) => value <= 0.0031308f ? 12.92f * value : 1.055f * MathF.Pow(value, 1 / 2.4f) - 0.055f;

    /// <summary>Averages the texels each smaller one covers.</summary>
    internal static byte[] Shrink(byte[] rgba, int width, int height, int toWidth, int toHeight, bool srgb)
    {
        var result = new byte[toWidth * toHeight * 4];
        for (var y = 0; y < toHeight; y++)
        {
            var (top, bottom) = (y * (float)height / toHeight, (y + 1) * (float)height / toHeight);
            for (var x = 0; x < toWidth; x++)
            {
                var (left, right) = (x * (float)width / toWidth, (x + 1) * (float)width / toWidth);
                float r = 0, g = 0, b = 0, a = 0, total = 0;
                for (var row = (int)top; row < Math.Min(height, (int)MathF.Ceiling(bottom)); row++)
                for (var column = (int)left; column < Math.Min(width, (int)MathF.Ceiling(right)); column++)
                {
                    var weight = (MathF.Min(bottom, row + 1) - MathF.Max(top, row)) * (MathF.Min(right, column + 1) - MathF.Max(left, column));
                    if (weight <= 0) continue;
                    var at = (row * width + column) * 4;
                    r += weight * (srgb ? Linear[rgba[at]] : rgba[at] / 255f);
                    g += weight * (srgb ? Linear[rgba[at + 1]] : rgba[at + 1] / 255f);
                    b += weight * (srgb ? Linear[rgba[at + 2]] : rgba[at + 2] / 255f);
                    a += weight * rgba[at + 3];
                    total += weight;
                }
                var to = (y * toWidth + x) * 4;
                result[to] = Byte(r / total);
                result[to + 1] = Byte(g / total);
                result[to + 2] = Byte(b / total);
                result[to + 3] = (byte)MathF.Round(a / total);
            }
        }
        return result;

        byte Byte(float value) => (byte)MathF.Round(Math.Clamp(srgb ? ToSrgb(value) : value, 0, 1) * 255);
    }
}
