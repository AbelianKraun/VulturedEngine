using System.Buffers.Binary;
using System.IO.Compression;

namespace Vultured;

/// <summary>Reads heightmaps from 16-bit RAW and grayscale PNG files into 0..1 floats.</summary>
public static class HeightmapLoader
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Little-endian unsigned 16-bit samples with no header. The file must hold a square grid.</summary>
    public static float[] LoadRaw16(string path, out int samples)
    {
        var bytes = File.ReadAllBytes(path);
        return DecodeRaw16(bytes, out samples);
    }

    public static float[] DecodeRaw16(ReadOnlySpan<byte> bytes, out int samples)
    {
        var count = bytes.Length / 2;
        samples = (int)MathF.Round(MathF.Sqrt(count));
        if (bytes.Length % 2 != 0 || samples * samples != count)
            throw new InvalidDataException($"A RAW heightmap must hold a square grid of 16-bit samples; got {bytes.Length} bytes.");

        var heights = new float[count];
        for (var i = 0; i < count; i++) heights[i] = BinaryPrimitives.ReadUInt16LittleEndian(bytes[(i * 2)..]) / 65535f;
        return heights;
    }

    /// <summary>A square, non-interlaced grayscale PNG with 8 or 16 bits per sample.</summary>
    public static float[] LoadPng(string path, out int samples) => DecodePng(File.ReadAllBytes(path), out samples);

    public static float[] DecodePng(ReadOnlySpan<byte> file, out int samples)
    {
        if (!file.StartsWith(PngSignature)) throw new InvalidDataException("Not a PNG file.");

        int width = 0, height = 0, bitDepth = 0;
        using var compressed = new MemoryStream();
        var offset = PngSignature.Length;
        while (offset + 8 <= file.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(file[offset..]);
            var type = System.Text.Encoding.ASCII.GetString(file.Slice(offset + 4, 4));
            var data = file.Slice(offset + 8, length);
            if (type == "IHDR")
            {
                width = (int)BinaryPrimitives.ReadUInt32BigEndian(data);
                height = (int)BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
                bitDepth = data[8];
                if (data[9] != 0) throw new InvalidDataException("Only grayscale PNG heightmaps are supported.");
                if (data[12] != 0) throw new InvalidDataException("Interlaced PNG heightmaps are not supported.");
                if (bitDepth is not (8 or 16)) throw new InvalidDataException("Only 8 and 16 bits per sample are supported.");
            }
            else if (type == "IDAT")
            {
                compressed.Write(data);
            }
            else if (type == "IEND")
            {
                break;
            }
            offset += 12 + length;
        }
        if (width == 0 || width != height)
            throw new InvalidDataException($"A PNG heightmap must be square; got {width}x{height}.");

        var bytesPerPixel = bitDepth / 8;
        var stride = width * bytesPerPixel;
        var raw = new byte[(stride + 1) * height];
        compressed.Position = 0;
        using (var inflate = new ZLibStream(compressed, CompressionMode.Decompress))
            inflate.ReadExactly(raw);

        var pixels = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            var filter = raw[y * (stride + 1)];
            var line = raw.AsSpan(y * (stride + 1) + 1, stride);
            var current = pixels.AsSpan(y * stride, stride);
            var above = y > 0 ? pixels.AsSpan((y - 1) * stride, stride) : new byte[stride];
            for (var i = 0; i < stride; i++)
            {
                var left = i >= bytesPerPixel ? current[i - bytesPerPixel] : (byte)0;
                var upLeft = i >= bytesPerPixel ? above[i - bytesPerPixel] : (byte)0;
                current[i] = (byte)(line[i] + filter switch
                {
                    0 => 0,
                    1 => left,
                    2 => above[i],
                    3 => (left + above[i]) / 2,
                    4 => Paeth(left, above[i], upLeft),
                    _ => throw new InvalidDataException($"Unknown PNG filter {filter}."),
                });
            }
        }

        samples = width;
        var heights = new float[width * height];
        for (var i = 0; i < heights.Length; i++)
        {
            heights[i] = bitDepth == 16
                ? BinaryPrimitives.ReadUInt16BigEndian(pixels.AsSpan(i * 2)) / 65535f
                : pixels[i] / 255f;
        }
        return heights;
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
