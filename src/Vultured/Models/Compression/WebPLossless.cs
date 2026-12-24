namespace Vultured;

/// <summary>Decodes the lossless bitstream of WebP, RFC 9649. Pixels are 0xAARRGGBB while they are decoded.</summary>
internal sealed class WebPLossless
{
    private const int LengthCodes = 24;
    private static ReadOnlySpan<byte> LengthOrder => [17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

    private readonly record struct Transform(int Kind, int Bits, int Width, uint[] Data);
    private sealed record Codes(PrefixCode Green, PrefixCode Red, PrefixCode Blue, PrefixCode Alpha, PrefixCode Distance);

    private readonly BitReader _bits;

    private WebPLossless(ReadOnlyMemory<byte> data) => _bits = new(data);

    public static (int Width, int Height) ReadSize(ReadOnlySpan<byte> data)
    {
        if (data.Length < 5 || data[0] != 0x2f) throw new InvalidDataException("The WebP image has a damaged header.");
        var bits = data[1] | data[2] << 8 | data[3] << 16 | data[4] << 24;
        if ((bits >>> 29) != 0) throw new NotSupportedException("The WebP image uses a newer lossless format.");
        return ((bits & 0x3fff) + 1, (bits >> 14 & 0x3fff) + 1);
    }

    public static byte[] Decode(ReadOnlyMemory<byte> data)
    {
        var (width, height) = ReadSize(data.Span);
        var hasAlpha = (data.Span[4] & 0x10) != 0;
        var pixels = new WebPLossless(data[5..]).DecodeImage(width, height);
        var result = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            var pixel = pixels[i];
            result[i * 4] = (byte)(pixel >> 16);
            result[i * 4 + 1] = (byte)(pixel >> 8);
            result[i * 4 + 2] = (byte)pixel;
            result[i * 4 + 3] = hasAlpha ? (byte)(pixel >> 24) : (byte)255;
        }
        return result;
    }

    /// <summary>Decodes the alpha channel of a lossy image, which is the green channel of a lossless one without its header.</summary>
    public static void DecodeAlpha(ReadOnlyMemory<byte> data, int width, int height, byte[] alpha)
    {
        var pixels = new WebPLossless(data).DecodeImage(width, height);
        for (var i = 0; i < alpha.Length; i++) alpha[i] = (byte)(pixels[i] >> 8);
    }

    private static int Blocks(int size, int bits) => (size + (1 << bits) - 1) >> bits;

    private uint[] DecodeImage(int width, int height)
    {
        var transforms = new Stack<Transform>();
        var seen = 0;
        var packedWidth = width;
        while (_bits.Read(1) != 0)
        {
            var kind = (int)_bits.Read(2);
            if ((seen & 1 << kind) != 0) throw new InvalidDataException("The WebP image repeats a transform.");
            seen |= 1 << kind;
            switch (kind)
            {
                case 0 or 1:
                    var bits = (int)_bits.Read(3) + 2;
                    transforms.Push(new(kind, bits, packedWidth, DecodePixels(Blocks(packedWidth, bits), Blocks(height, bits), false)));
                    break;
                case 2: transforms.Push(new(kind, 0, packedWidth, [])); break;
                default:
                    var size = (int)_bits.Read(8) + 1;
                    var palette = DecodePixels(size, 1, false);
                    for (var i = 1; i < size; i++) palette[i] = Add(palette[i], palette[i - 1]);
                    var packing = size <= 2 ? 3 : size <= 4 ? 2 : size <= 16 ? 1 : 0;
                    transforms.Push(new(kind, packing, packedWidth, palette));
                    packedWidth = Blocks(packedWidth, packing);
                    break;
            }
        }
        var pixels = DecodePixels(packedWidth, height, true);
        foreach (var transform in transforms)
            switch (transform.Kind)
            {
                case 0: Predict(pixels, height, transform); break;
                case 1: UndoColorTransform(pixels, height, transform); break;
                case 2:
                    foreach (ref var pixel in pixels.AsSpan())
                    {
                        var green = pixel >> 8 & 255;
                        pixel = pixel & 0xff00ff00 | (pixel & 0xff00ff) + (green << 16 | green) & 0xff00ff;
                    }
                    break;
                default: pixels = UsePalette(pixels, height, transform); break;
            }
        return pixels;
    }

    private uint[] DecodePixels(int width, int height, bool main)
    {
        var cacheBits = _bits.Read(1) != 0 ? (int)_bits.Read(4) : 0;
        if (cacheBits > 11) throw new InvalidDataException("The WebP image has a color cache that is too large.");
        var groupBits = 0;
        uint[]? groups = null;
        var groupCount = 1;
        if (main && _bits.Read(1) != 0)
        {
            groupBits = (int)_bits.Read(3) + 2;
            groups = DecodePixels(Blocks(width, groupBits), Blocks(height, groupBits), false);
            foreach (ref var group in groups.AsSpan())
            {
                group = group >> 8 & 0xffff;
                groupCount = Math.Max(groupCount, (int)group + 1);
            }
        }
        var cacheSize = cacheBits > 0 ? 1 << cacheBits : 0;
        var codes = new Codes[groupCount];
        for (var i = 0; i < codes.Length; i++)
            codes[i] = new(ReadCode(256 + LengthCodes + cacheSize), ReadCode(256), ReadCode(256), ReadCode(256), ReadCode(40));

        var cache = new uint[cacheSize];
        var cached = 0;
        var pixels = new uint[width * height];
        for (var at = 0; at < pixels.Length;)
        {
            var code = codes[groups is null ? 0 : groups[(at / width >> groupBits) * Blocks(width, groupBits) + (at % width >> groupBits)]];
            var symbol = code.Green.Read(_bits);
            if (symbol < 256)
            {
                var red = code.Red.Read(_bits);
                var blue = code.Blue.Read(_bits);
                pixels[at++] = (uint)code.Alpha.Read(_bits) << 24 | (uint)(red << 16 | symbol << 8 | blue);
            }
            else if (symbol < 256 + LengthCodes)
            {
                var length = ReadLength(symbol - 256);
                var distance = ReadLength(code.Distance.Read(_bits));
                if (distance > 120) distance -= 120;
                else
                {
                    int near = WebPTables.NearPixels[distance - 1];
                    distance = Math.Max(1, (near >> 4) * width + 8 - (near & 15));
                }
                if (distance > at || length > pixels.Length - at) throw new InvalidDataException("The WebP image copies pixels from outside of it.");
                for (; length > 0; length--, at++) pixels[at] = pixels[at - distance];
            }
            else
            {
                for (; cached < at; cached++) cache[Hash(pixels[cached])] = pixels[cached];
                pixels[at++] = cache[symbol - 256 - LengthCodes];
            }
        }
        return pixels;

        uint Hash(uint pixel) => 0x1e35a7bd * pixel >> (32 - cacheBits);
    }

    private int ReadLength(int symbol)
    {
        if (symbol < 4) return symbol + 1;
        var extra = symbol - 2 >> 1;
        return (2 + (symbol & 1) << extra) + (int)_bits.Read(extra) + 1;
    }

    private PrefixCode ReadCode(int size)
    {
        var lengths = new byte[size];
        if (_bits.Read(1) != 0)
        {
            var two = _bits.Read(1) != 0;
            var first = (int)_bits.Read(_bits.Read(1) != 0 ? 8 : 1);
            var second = two ? (int)_bits.Read(8) : first;
            if (Math.Max(first, second) >= size) throw new InvalidDataException("The WebP image has an invalid prefix code.");
            lengths[first] = lengths[second] = 1;
            return new(lengths, emptySingle: true);
        }
        var lengthLengths = new byte[LengthOrder.Length];
        var count = (int)_bits.Read(4) + 4;
        for (var i = 0; i < count; i++) lengthLengths[LengthOrder[i]] = (byte)_bits.Read(3);
        var lengthCode = new PrefixCode(lengthLengths, emptySingle: true);
        var left = _bits.Read(1) != 0 ? 2 + (int)_bits.Read(2 + 2 * (int)_bits.Read(3)) : size;
        byte previous = 8;
        for (var symbol = 0; symbol < size && left-- > 0;)
        {
            var length = lengthCode.Read(_bits);
            if (length < 16)
            {
                lengths[symbol++] = (byte)length;
                if (length != 0) previous = (byte)length;
                continue;
            }
            var repeat = length switch { 16 => 3 + (int)_bits.Read(2), 17 => 3 + (int)_bits.Read(3), _ => 11 + (int)_bits.Read(7) };
            if (symbol + repeat > size) throw new InvalidDataException("The WebP image has an invalid prefix code.");
            lengths.AsSpan(symbol, repeat).Fill(length == 16 ? previous : (byte)0);
            symbol += repeat;
        }
        return new(lengths, emptySingle: true);
    }

    private static uint Add(uint a, uint b) => (a & 0xff00ff00) + (b & 0xff00ff00) & 0xff00ff00 | (a & 0xff00ff) + (b & 0xff00ff) & 0xff00ff;
    private static uint Average(uint a, uint b) => ((a ^ b) & 0xfefefefe) / 2 + (a & b);
    private static int Channel(uint pixel, int shift) => (int)(pixel >> shift & 255);

    private static void Predict(uint[] pixels, int height, Transform transform)
    {
        var width = transform.Width;
        var blocks = Blocks(width, transform.Bits);
        for (var at = 0; at < width * height; at++)
        {
            var (x, y) = (at % width, at / width);
            var guess = y == 0 ? x == 0 ? 0xff000000 : pixels[at - 1] : x == 0 ? pixels[at - width]
                : Guess((int)(transform.Data[(y >> transform.Bits) * blocks + (x >> transform.Bits)] >> 8 & 15),
                    pixels[at - 1], pixels[at - width], pixels[at - width + 1], pixels[at - width - 1]);
            pixels[at] = Add(pixels[at], guess);
        }
    }

    private static uint Guess(int mode, uint left, uint top, uint topRight, uint topLeft) => mode switch
    {
        1 => left,
        2 => top,
        3 => topRight,
        4 => topLeft,
        5 => Average(Average(left, topRight), top),
        6 => Average(left, topLeft),
        7 => Average(left, top),
        8 => Average(topLeft, top),
        9 => Average(top, topRight),
        10 => Average(Average(left, topLeft), Average(top, topRight)),
        11 => Difference(top, topLeft) < Difference(left, topLeft) ? left : top,
        12 => Combine(left, top, topLeft, static (a, b, c) => a + b - c),
        13 => Combine(Average(left, top), topLeft, 0, static (a, b, _) => a + (a - b) / 2),
        _ => 0xff000000,
    };

    private static int Difference(uint a, uint b)
    {
        var sum = 0;
        for (var shift = 0; shift < 32; shift += 8) sum += Math.Abs(Channel(a, shift) - Channel(b, shift));
        return sum;
    }

    private static uint Combine(uint a, uint b, uint c, Func<int, int, int, int> blend)
    {
        uint result = 0;
        for (var shift = 0; shift < 32; shift += 8)
            result |= (uint)Math.Clamp(blend(Channel(a, shift), Channel(b, shift), Channel(c, shift)), 0, 255) << shift;
        return result;
    }

    private static void UndoColorTransform(uint[] pixels, int height, Transform transform)
    {
        var width = transform.Width;
        var blocks = Blocks(width, transform.Bits);
        for (var at = 0; at < width * height; at++)
        {
            var factors = transform.Data[(at / width >> transform.Bits) * blocks + (at % width >> transform.Bits)];
            var pixel = pixels[at];
            var green = (sbyte)(pixel >> 8);
            var red = Channel(pixel, 16) + Scale(factors, green) & 255;
            var blue = Channel(pixel, 0) + Scale(factors >> 8, green) + Scale(factors >> 16, (sbyte)red) & 255;
            pixels[at] = pixel & 0xff00ff00 | (uint)(red << 16 | blue);
        }

        static int Scale(uint factor, sbyte color) => (sbyte)factor * color >> 5;
    }

    private static uint[] UsePalette(uint[] packed, int height, Transform transform)
    {
        var width = transform.Width;
        var packedWidth = Blocks(width, transform.Bits);
        var bits = 8 >> transform.Bits;
        var result = new uint[width * height];
        for (var at = 0; at < result.Length; at++)
        {
            var (x, y) = (at % width, at / width);
            var index = packed[y * packedWidth + (x >> transform.Bits)] >> 8 & 255;
            index = index >> (x & (1 << transform.Bits) - 1) * bits & (1u << bits) - 1;
            result[at] = index < transform.Data.Length ? transform.Data[index] : 0;
        }
        return result;
    }
}
