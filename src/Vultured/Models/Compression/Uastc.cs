namespace Vultured;

/// <summary>
/// Decodes the UASTC blocks of Basis Universal: a subset of 4x4 ASTC with a layout of its own, in the Khronos Data Format
/// Specification 1.3, section 25.
/// </summary>
internal static class Uastc
{
    private enum Values { Rgb = 3, Rgba = 4, LumaAlpha = 2 }

    /// <param name="CodeBits">Bits of the code that names the mode.</param>
    /// <param name="Hints">Bits that help transcoders to other formats, skipped here.</param>
    /// <param name="Weight">Bits of each weight.</param>
    /// <param name="Bits">Whole bits of an endpoint value, besides one of <paramref name="Digits"/> (3 or 5) or none (1).</param>
    private readonly record struct Mode(int Code, int CodeBits, int Hints, Values Values, int Subsets, int Planes, int Weight, int Bits, int Digits);

    private const int Solid = 8;

    private static readonly Mode[] Modes =
    [
        new(0x01, 4, 15, Values.Rgb, 1, 1, 4, 6, 3),
        new(0x35, 6, 15, Values.Rgb, 1, 1, 2, 8, 1),
        new(0x1d, 5, 15, Values.Rgb, 2, 1, 3, 4, 1),
        new(0x03, 5, 15, Values.Rgb, 3, 1, 2, 2, 3),
        new(0x13, 5, 15, Values.Rgb, 2, 1, 2, 3, 5),
        new(0x0b, 5, 15, Values.Rgb, 1, 1, 3, 8, 1),
        new(0x1b, 5, 15, Values.Rgb, 1, 2, 2, 5, 5),
        new(0x07, 5, 15, Values.Rgb, 2, 1, 2, 3, 5),
        new(0x17, 5, 0, Values.Rgba, 1, 1, 0, 8, 1),
        new(0x0f, 5, 23, Values.Rgba, 2, 1, 2, 4, 1),
        new(0x02, 3, 17, Values.Rgba, 1, 1, 4, 4, 3),
        new(0x00, 2, 17, Values.Rgba, 1, 2, 2, 4, 3),
        new(0x06, 3, 17, Values.Rgba, 1, 1, 3, 6, 3),
        new(0x1f, 5, 23, Values.Rgba, 1, 2, 1, 8, 1),
        new(0x0d, 5, 23, Values.Rgba, 1, 1, 2, 8, 1),
        new(0x05, 7, 23, Values.LumaAlpha, 1, 1, 4, 8, 1),
        new(0x15, 6, 23, Values.LumaAlpha, 2, 1, 2, 8, 1),
        new(0x25, 6, 23, Values.LumaAlpha, 1, 2, 2, 8, 1),
        new(0x09, 4, 15, Values.Rgb, 1, 1, 5, 5, 1),
    ];

    // The ASTC partition seeds of the patterns that ASTC and BC7 share.
    private static readonly byte[][] TwoSubsets = Patterns(2, [28, 20, 16, 29, 91, 9, 107, 72, 149, 204, 50, 114, 496, 17, 78, 39, 252, 828, 43, 156, 116, 210, 476, 273, 684, 359,
        246, 195, 694, 524]);
    private static readonly byte[][] ThreeSubsets = Patterns(3, [260, 74, 32, 156, 183, 15, 745, 0, 335, 902, 254]);
    private static readonly byte[][] TwoOfThreeSubsets = Patterns(2, [36, 48, 61, 137, 161, 183, 226, 281, 302, 307, 479, 495, 593, 594, 605, 799, 812, 988, 993]);

    private static readonly int[] ModeOfCode = [.. Enumerable.Range(0, 128).Select(code => Array.FindIndex(Modes, mode => (code & (1 << mode.CodeBits) - 1) == mode.Code))];

    /// <param name="rgba">Receives 16 pixels, row by row.</param>
    public static void Decode(ReadOnlySpan<byte> block, Span<byte> rgba)
    {
        var bits = new Bits(block);
        var index = ModeOfCode[block[0] & 127];
        if (index < 0) throw Invalid();
        var mode = Modes[index];
        bits.Read(mode.CodeBits);
        if (index == Solid)
        {
            for (var channel = 0; channel < 4; channel++)
            {
                var value = (byte)bits.Read(8);
                for (var texel = 0; texel < 16; texel++) rgba[texel * 4 + channel] = value;
            }
            return;
        }
        bits.Read(mode.Hints);

        byte[]? subsets = null;
        if (mode.Subsets > 1)
        {
            var patterns = mode.Subsets == 3 ? ThreeSubsets : index == 7 ? TwoOfThreeSubsets : TwoSubsets;
            var pattern = bits.Read(mode.Subsets == 3 ? 4 : 5);
            if (pattern >= patterns.Length) throw Invalid();
            subsets = patterns[pattern];
        }
        // The channel that the second plane of weights moves.
        var second = mode.Planes == 1 ? -1 : mode.Values == Values.LumaAlpha ? 3 : bits.Read(2);

        Span<byte> endpoints = stackalloc byte[18];
        endpoints = endpoints[..((int)mode.Values * 2 * mode.Subsets)];
        ReadEndpoints(ref bits, mode, endpoints);

        Span<byte> weights = stackalloc byte[32];
        var anchored = 0;
        for (var texel = 0; texel < 16; texel++)
        {
            // The first texel of each subset leaves out the highest bit of its weight, which is 0.
            var subset = subsets is null ? 0 : subsets[texel];
            var anchor = (anchored & 1 << subset) == 0;
            anchored |= 1 << subset;
            for (var plane = 0; plane < mode.Planes; plane++)
                weights[texel * mode.Planes + plane] = Weight(bits.Read(mode.Weight - (anchor ? 1 : 0)), mode.Weight);
        }

        var perSubset = (int)mode.Values * 2;
        for (var texel = 0; texel < 16; texel++)
        {
            var values = endpoints.Slice(subsets is null ? 0 : subsets[texel] * perSubset, perSubset);
            for (var channel = 0; channel < 4; channel++)
            {
                var pair = mode.Values == Values.LumaAlpha ? channel == 3 ? 2 : 0 : channel * 2;
                if (pair >= perSubset)
                {
                    rgba[texel * 4 + channel] = 255;
                    continue;
                }
                int weight = weights[texel * mode.Planes + (channel == second ? 1 : 0)];
                rgba[texel * 4 + channel] = (byte)(values[pair] * 257 * (64 - weight) + values[pair + 1] * 257 * weight + 32 >> 14);
            }
        }
    }

    private static InvalidDataException Invalid() => new("The Basis texture has a damaged UASTC block.");

    private ref struct Bits(ReadOnlySpan<byte> block)
    {
        private UInt128 _value = System.Buffers.Binary.BinaryPrimitives.ReadUInt128LittleEndian(block);

        public int Read(int count)
        {
            var value = (int)(uint)(_value & (UInt128)((1u << count) - 1));
            _value >>= count;
            return value;
        }
    }

    private static void ReadEndpoints(ref Bits bits, in Mode mode, scoped Span<byte> values)
    {
        Span<int> digits = stackalloc int[values.Length];
        digits.Clear();
        if (mode.Digits > 1)
        {
            // Five base-3 digits share 8 bits, or three base-5 digits 7 bits. A shorter last group has fewer.
            var perGroup = mode.Digits == 3 ? 5 : 3;
            for (var start = 0; start < digits.Length; start += perGroup)
            {
                var count = Math.Min(perGroup, digits.Length - start);
                var packed = bits.Read(mode.Digits == 3 ? count switch { 1 => 2, 2 => 4, 3 => 5, 4 => 7, _ => 8 } : count switch { 1 => 3, 2 => 5, _ => 7 });
                for (var i = 0; i < count; i++, packed /= mode.Digits) digits[start + i] = packed % mode.Digits;
            }
        }
        for (var i = 0; i < values.Length; i++) values[i] = Endpoint(bits.Read(mode.Bits), digits[i], mode);
    }

    /// <summary>The value from 0 to 255 of an endpoint, as section C.2.13 of the ASTC specification expands it.</summary>
    private static byte Endpoint(int bits, int digit, in Mode mode)
    {
        if (mode.Digits == 1)
        {
            var wide = bits << 8 - mode.Bits;
            for (var filled = mode.Bits; filled < 8; filled += mode.Bits) wide |= wide >> filled;
            return (byte)wide;
        }
        var low = (bits & 1) != 0 ? 0x1ff : 0;
        // The bits above the lowest, from b up, spread over nine as the specification's table lists.
        var high = bits >> 1;
        var (scale, spread) = (mode.Digits, mode.Bits) switch
        {
            (3, 2) => (93, high * 0b100010110),
            (3, 4) => (22, high << 6 | high),
            (3, 6) => (5, high << 4 | high >> 4),
            (5, 3) => (26, high << 7 | high << 1 | high >> 1),
            (5, 5) => (6, high << 5 | high >> 3),
            _ => throw Invalid(),
        };
        var value = digit * scale + spread ^ low;
        return (byte)(low & 0x80 | value >> 2);
    }

    private static byte Weight(int value, int bits)
    {
        var wide = bits switch
        {
            1 => value * 63,
            2 => value * 21,
            3 => value * 9,
            4 => value << 2 | value >> 2,
            _ => value << 1 | value >> 4,
        };
        return (byte)(wide > 32 ? wide + 1 : wide);
    }

    private static byte[][] Patterns(int subsets, int[] seeds) =>
        [.. seeds.Select(seed => Enumerable.Range(0, 16).Select(texel => (byte)Subset(seed, texel % 4, texel / 4, subsets)).ToArray())];

    /// <summary>The subset of a texel in a 4x4 block: the hash of section C.2.21 of the ASTC specification.</summary>
    private static int Subset(int seed, int x, int y, int subsets)
    {
        (x, y) = (x << 1, y << 1);
        seed += (subsets - 1) * 1024;
        var hash = (uint)seed;
        hash ^= hash >> 15;
        hash -= hash << 17;
        hash += hash << 7;
        hash += hash << 4;
        hash ^= hash >> 5;
        hash += hash << 16;
        hash ^= hash >> 7;
        hash ^= hash >> 3;
        hash ^= hash << 6;
        hash ^= hash >> 17;
        Span<int> seeds = stackalloc int[8];
        for (var i = 0; i < 8; i++)
        {
            var part = (int)(hash >> i * 4 & 15);
            seeds[i] = part * part;
        }
        var (fine, coarse) = ((seed & 2) != 0 ? 4 : 5, subsets == 3 ? 6 : 5);
        var (first, second) = (seed & 1) != 0 ? (fine, coarse) : (coarse, fine);
        for (var i = 0; i < 8; i++) seeds[i] >>= (i & 1) == 0 ? first : second;
        var a = seeds[0] * x + seeds[1] * y + (int)(hash >> 14) & 63;
        var b = seeds[2] * x + seeds[3] * y + (int)(hash >> 10) & 63;
        var c = subsets < 3 ? 0 : seeds[4] * x + seeds[5] * y + (int)(hash >> 6) & 63;
        return a >= b && a >= c ? 0 : b >= c ? 1 : 2;
    }
}
