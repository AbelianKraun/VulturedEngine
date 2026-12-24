using System.Numerics;

namespace Vultured;

/// <summary>Writes baseline JPEG files with full color resolution, for exported textures. Alpha is dropped.</summary>
public static class JpegEncoder
{
    // The quantization and Huffman tables of the JPEG standard, annex K.
    private static readonly byte[] LumaSteps =
    [
        16, 11, 10, 16, 24, 40, 51, 61, 12, 12, 14, 19, 26, 58, 60, 55, 14, 13, 16, 24, 40, 57, 69, 56, 14, 17, 22, 29, 51, 87, 80, 62,
        18, 22, 37, 56, 68, 109, 103, 77, 24, 35, 55, 64, 81, 104, 113, 92, 49, 64, 78, 87, 103, 121, 120, 101, 72, 92, 95, 98, 112, 100, 103, 99,
    ];
    private static readonly byte[] ChromaSteps =
    [
        17, 18, 24, 47, 99, 99, 99, 99, 18, 21, 26, 66, 99, 99, 99, 99, 24, 26, 56, 99, 99, 99, 99, 99, 47, 66, 99, 99, 99, 99, 99, 99,
        99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99, 99,
    ];
    private static readonly byte[] ZigZag =
    [
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    ];
    private static readonly byte[] DcSymbols = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    private static readonly byte[] LumaDcCounts = [0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0];
    private static readonly byte[] ChromaDcCounts = [0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0];
    private static readonly byte[] LumaAcCounts = [0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7D];
    private static readonly byte[] ChromaAcCounts = [0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 0x77];
    private static readonly byte[] LumaAcSymbols = Convert.FromHexString(
        "01020300041105122131410613516107227114328191A1082342B1C11552D1F02433627282090A161718191A25262728292A3435363738393A434445464748494A" +
        "535455565758595A636465666768696A737475767778797A838485868788898A92939495969798999AA2A3A4A5A6A7A8A9AAB2B3B4B5B6B7B8B9BAC2C3C4C5C6C7" +
        "C8C9CAD2D3D4D5D6D7D8D9DAE1E2E3E4E5E6E7E8E9EAF1F2F3F4F5F6F7F8F9FA");
    private static readonly byte[] ChromaAcSymbols = Convert.FromHexString(
        "000102031104052131061241510761711322328108144291A1B1C109233352F0156272D10A162434E125F11718191A262728292A35363738393A43444546474849" +
        "4A535455565758595A636465666768696A737475767778797A82838485868788898A92939495969798999AA2A3A4A5A6A7A8A9AAB2B3B4B5B6B7B8B9BAC2C3C4C5" +
        "C6C7C8C9CAD2D3D4D5D6D7D8D9DAE2E3E4E5E6E7E8E9EAF2F3F4F5F6F7F8F9FA");

    /// <param name="rgba">Tightly packed rows of R, G, B, A bytes, top row first.</param>
    /// <param name="quality">From 1 to 100.</param>
    public static void Write(Stream stream, int width, int height, ReadOnlySpan<byte> rgba, int quality = 90)
    {
        if (width is < 1 or > 65535 || height is < 1 or > 65535 || rgba.Length != (long)width * height * 4)
            throw new ArgumentException($"Expected the RGBA pixels of a {width}x{height} image of at most 65535 texels a side, got {rgba.Length} bytes.");
        ArgumentOutOfRangeException.ThrowIfLessThan(quality, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quality, 100);
        var (luma, chroma) = (Scale(LumaSteps, quality), Scale(ChromaSteps, quality));

        stream.Write([0xFF, 0xD8, 0xFF, 0xE0, 0, 16, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0]);
        Table(stream, 0xDB, [0, .. ZigZag.Select(at => luma[at])]);
        Table(stream, 0xDB, [1, .. ZigZag.Select(at => chroma[at])]);
        Table(stream, 0xC0, [8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3, 1, 0x11, 0, 2, 0x11, 1, 3, 0x11, 1]);
        Table(stream, 0xC4, [0x00, .. LumaDcCounts, .. DcSymbols]);
        Table(stream, 0xC4, [0x10, .. LumaAcCounts, .. LumaAcSymbols]);
        Table(stream, 0xC4, [0x01, .. ChromaDcCounts, .. DcSymbols]);
        Table(stream, 0xC4, [0x11, .. ChromaAcCounts, .. ChromaAcSymbols]);
        Table(stream, 0xDA, [3, 1, 0x00, 2, 0x11, 3, 0x11, 0, 63, 0]);

        var bits = new BitWriter(stream);
        var (lumaDc, lumaAc) = (Codes(LumaDcCounts, DcSymbols), Codes(LumaAcCounts, LumaAcSymbols));
        var (chromaDc, chromaAc) = (Codes(ChromaDcCounts, DcSymbols), Codes(ChromaAcCounts, ChromaAcSymbols));
        Span<float> y = stackalloc float[64], cb = stackalloc float[64], cr = stackalloc float[64];
        int lastY = 0, lastCb = 0, lastCr = 0;
        for (var top = 0; top < height; top += 8)
        for (var left = 0; left < width; left += 8)
        {
            for (var i = 0; i < 64; i++)
            {
                // The last row and column repeat into the part of a block outside the image.
                var at = (Math.Min(top + i / 8, height - 1) * width + Math.Min(left + i % 8, width - 1)) * 4;
                float r = rgba[at], g = rgba[at + 1], b = rgba[at + 2];
                y[i] = 0.299f * r + 0.587f * g + 0.114f * b - 128;
                cb[i] = -0.168736f * r - 0.331264f * g + 0.5f * b;
                cr[i] = 0.5f * r - 0.418688f * g - 0.081312f * b;
            }
            Block(bits, y, luma, lumaDc, lumaAc, ref lastY);
            Block(bits, cb, chroma, chromaDc, chromaAc, ref lastCb);
            Block(bits, cr, chroma, chromaDc, chromaAc, ref lastCr);
        }
        bits.Flush();
        stream.Write([0xFF, 0xD9]);
    }

    private static byte[] Scale(byte[] steps, int quality)
    {
        var scale = quality < 50 ? 5000 / quality : 200 - quality * 2;
        return [.. steps.Select(step => (byte)Math.Clamp((step * scale + 50) / 100, 1, 255))];
    }

    private static void Table(Stream stream, byte marker, byte[] content)
    {
        stream.Write([0xFF, marker, (byte)(content.Length + 2 >> 8), (byte)(content.Length + 2)]);
        stream.Write(content);
    }

    private static (int Code, int Length)[] Codes(byte[] counts, byte[] symbols)
    {
        var codes = new (int, int)[256];
        var (code, next) = (0, 0);
        for (var length = 1; length <= 16; length++, code <<= 1)
            for (var i = 0; i < counts[length - 1]; i++) codes[symbols[next++]] = (code++, length);
        return codes;
    }

    private static readonly float[] Cosines = [.. Enumerable.Range(0, 64).Select(i =>
        (i / 8 == 0 ? MathF.Sqrt(0.125f) : 0.5f) * MathF.Cos((2 * (i % 8) + 1) * (i / 8) * MathF.PI / 16))];

    private static void Block(BitWriter bits, Span<float> samples, byte[] steps, (int, int)[] dc, (int, int)[] ac, ref int last)
    {
        Span<float> rows = stackalloc float[64];
        Span<int> values = stackalloc int[64];
        for (var row = 0; row < 8; row++)
        for (var u = 0; u < 8; u++)
        {
            var sum = 0f;
            for (var x = 0; x < 8; x++) sum += samples[row * 8 + x] * Cosines[u * 8 + x];
            rows[row * 8 + u] = sum;
        }
        for (var i = 0; i < 64; i++)
        {
            var (v, u) = (ZigZag[i] / 8, ZigZag[i] % 8);
            var sum = 0f;
            for (var x = 0; x < 8; x++) sum += rows[x * 8 + u] * Cosines[v * 8 + x];
            values[i] = (int)MathF.Round(sum / steps[ZigZag[i]]);
        }

        Number(bits, dc, 0, values[0] - last);
        last = values[0];
        var zeros = 0;
        for (var i = 1; i < 64; i++)
        {
            if (values[i] == 0)
            {
                zeros++;
                continue;
            }
            for (; zeros > 15; zeros -= 16) bits.Write(ac[0xF0]);
            Number(bits, ac, zeros, values[i]);
            zeros = 0;
        }
        if (zeros > 0) bits.Write(ac[0]);
    }

    /// <summary>Writes the size of a number with the zeros before it, then its bits. A negative number is stored one lower.</summary>
    private static void Number(BitWriter bits, (int, int)[] codes, int zeros, int value)
    {
        var size = 32 - BitOperations.LeadingZeroCount((uint)Math.Abs(value));
        bits.Write(codes[zeros << 4 | size]);
        bits.Write((value < 0 ? value - 1 & (1 << size) - 1 : value, size));
    }

    private sealed class BitWriter(Stream stream)
    {
        private int _bits, _count;

        public void Write((int Bits, int Count) code)
        {
            _bits = _bits << code.Count | code.Bits;
            _count += code.Count;
            for (; _count >= 8; _count -= 8)
            {
                var value = (byte)(_bits >> _count - 8);
                stream.WriteByte(value);
                // A zero keeps a data byte of 255 from reading as a marker.
                if (value == 0xFF) stream.WriteByte(0);
            }
            _bits &= (1 << _count) - 1;
        }

        public void Flush()
        {
            if (_count > 0) Write((0x7F, 7));
        }
    }
}
