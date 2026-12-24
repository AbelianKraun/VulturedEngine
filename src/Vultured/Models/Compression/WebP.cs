using System.Buffers.Binary;
using StbImageSharp;

namespace Vultured;

/// <summary>Decodes still WebP images, lossy and lossless, with or without alpha.</summary>
internal static class WebP
{
    private const int MaxSide = 16384;

    public static bool Is(ReadOnlySpan<byte> bytes) => bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8);

    public static (int Width, int Height, bool Lossless) ReadSize(byte[] file)
    {
        var parts = Parse(file);
        var (width, height) = parts.Lossless ? WebPLossless.ReadSize(parts.Image.Span) : WebPLossy.ReadSize(parts.Image.Span);
        if (width is 0 or > MaxSide || height is 0 or > MaxSide) throw new InvalidDataException($"The WebP image has the unsupported size {width} x {height}.");
        return (width, height, parts.Lossless);
    }

    public static ImageResult Decode(byte[] file)
    {
        var (width, height, _) = ReadSize(file);
        var parts = Parse(file);
        byte[] pixels;
        if (parts.Lossless) pixels = WebPLossless.Decode(parts.Image);
        else
        {
            pixels = new WebPLossy(parts.Image).Decode();
            if (!parts.Alpha.IsEmpty) ApplyAlpha(parts.Alpha, pixels, width, height);
        }
        return new() { Width = width, Height = height, Data = pixels, Comp = ColorComponents.RedGreenBlueAlpha, SourceComp = ColorComponents.RedGreenBlueAlpha };
    }

    private static (ReadOnlyMemory<byte> Image, bool Lossless, ReadOnlyMemory<byte> Alpha) Parse(byte[] file)
    {
        if (!Is(file)) throw new InvalidDataException("Expected a WebP image.");
        ReadOnlyMemory<byte> alpha = default;
        for (var at = 12; at + 8 <= file.Length;)
        {
            var name = file.AsSpan(at, 4);
            var length = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at + 4)), file.Length - at - 8);
            var chunk = file.AsMemory(at + 8, length);
            if (name.SequenceEqual("VP8L"u8)) return (chunk, true, default);
            if (name.SequenceEqual("VP8 "u8)) return (chunk, false, alpha);
            if (name.SequenceEqual("ALPH"u8)) alpha = chunk;
            if (name.SequenceEqual("ANMF"u8)) throw new NotSupportedException("Animated WebP images are not read.");
            at += 8 + length + (length & 1);
        }
        throw new InvalidDataException("The WebP file holds no image.");
    }

    private static void ApplyAlpha(ReadOnlyMemory<byte> chunk, byte[] pixels, int width, int height)
    {
        int header = chunk.Span[0];
        var data = chunk[1..];
        var alpha = new byte[width * height];
        switch (header & 3)
        {
            case 0 when data.Length >= alpha.Length: data.Span[..alpha.Length].CopyTo(alpha); break;
            case 1: WebPLossless.DecodeAlpha(data, width, height, alpha); break;
            default: throw new InvalidDataException("The WebP image has a damaged alpha channel.");
        }
        var filter = header >> 2 & 3;
        for (var y = 0; filter != 0 && y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var at = y * width + x;
                var left = x > 0 ? alpha[at - 1] : 0;
                var above = y > 0 ? alpha[at - width] : 0;
                var guess = y == 0 ? left : x == 0 ? above : filter switch
                {
                    1 => left,
                    2 => above,
                    _ => Math.Clamp(left + above - alpha[at - width - 1], 0, 255),
                };
                alpha[at] = (byte)(alpha[at] + guess);
            }
        for (var i = 0; i < alpha.Length; i++) pixels[i * 4 + 3] = alpha[i];
    }
}
