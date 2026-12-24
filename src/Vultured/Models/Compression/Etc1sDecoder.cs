using System.Buffers.Binary;

namespace Vultured;

/// <summary>Decodes the slices of a BasisLZ texture: codebooks of endpoints and selectors, and per block an index into each.</summary>
internal sealed class Etc1sDecoder
{
    private const int GlobalHeader = 20, ImageDescription = 20;
    private const int RepeatLastPrediction = 256;
    private const int RunThreshold = 3, RunSymbols = 64;

    private static ReadOnlySpan<byte> LengthOrder => [17, 18, 19, 20, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15, 16];

    private static readonly int[][] Modifiers =
    [
        [-8, -2, 2, 8], [-17, -5, 5, 17], [-29, -9, 9, 29], [-42, -13, 13, 42], [-60, -18, 18, 60], [-80, -24, 24, 80], [-106, -33, 33, 106], [-183, -47, 47, 183],
    ];

    private readonly byte[] _images;
    /// <summary>Red, green, blue in 5 bits and the modifier table, four per endpoint.</summary>
    private readonly byte[] _endpoints;
    /// <summary>Four rows of four 2-bit selectors, the leftmost lowest, one byte per row.</summary>
    private readonly byte[] _selectors;
    private readonly PrefixCode _predictionCode, _endpointCode, _selectorCode, _runCode;
    private readonly int _historySize;

    public Etc1sDecoder(ReadOnlySpan<byte> global, int levels)
    {
        if (global.Length < GlobalHeader + levels * ImageDescription) throw Invalid();
        int endpoints = BinaryPrimitives.ReadUInt16LittleEndian(global), selectors = BinaryPrimitives.ReadUInt16LittleEndian(global[2..]);
        var at = (long)(GlobalHeader + levels * ImageDescription);
        var endpointBits = Section(global, 4);
        var selectorBits = Section(global, 8);
        var tables = Section(global, 12);
        _images = global.Slice(GlobalHeader, levels * ImageDescription).ToArray();
        _endpoints = ReadEndpoints(endpointBits, endpoints);
        _selectors = ReadSelectors(selectorBits, selectors);
        _predictionCode = ReadCode(tables);
        _endpointCode = ReadCode(tables);
        _selectorCode = ReadCode(tables);
        _runCode = ReadCode(tables);
        _historySize = (int)tables.Read(13);

        BitReader Section(ReadOnlySpan<byte> global, int lengthAt)
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(global[lengthAt..]);
            var section = BasisTexture.Slice(global, at, length).ToArray();
            at += length;
            return new(section);
        }
    }

    private static InvalidDataException Invalid() => new("The Basis texture has damaged ETC1S data.");

    private static PrefixCode ReadCode(BitReader bits)
    {
        var lengths = new byte[(int)bits.Read(14)];
        if (lengths.Length == 0) return new(lengths, emptySingle: false);
        var count = (int)bits.Read(5);
        if (count is 0 or > 21) throw Invalid();
        var lengthLengths = new byte[21];
        for (var i = 0; i < count; i++) lengthLengths[LengthOrder[i]] = (byte)bits.Read(3);
        var code = new PrefixCode(lengthLengths, emptySingle: false);
        for (var symbol = 0; symbol < lengths.Length;)
        {
            var length = code.Read(bits);
            if (length <= 16)
            {
                lengths[symbol++] = (byte)length;
                continue;
            }
            var repeat = length switch { 17 => 3 + (int)bits.Read(3), 18 => 11 + (int)bits.Read(7), 19 => 3 + (int)bits.Read(2), _ => 7 + (int)bits.Read(7) };
            if (symbol + repeat > lengths.Length || length >= 19 && symbol == 0) throw Invalid();
            lengths.AsSpan(symbol, repeat).Fill(length >= 19 ? lengths[symbol - 1] : (byte)0);
            symbol += repeat;
        }
        return new(lengths, emptySingle: false);
    }

    private static byte[] ReadEndpoints(BitReader bits, int count)
    {
        // The code of a color difference depends on how bright the previous color is.
        PrefixCode[] colors = [ReadCode(bits), ReadCode(bits), ReadCode(bits)];
        var tables = ReadCode(bits);
        var gray = bits.Read(1) != 0;
        var result = new byte[count * 4];
        Span<byte> last = [16, 16, 16, 0];
        for (var i = 0; i < count; i++)
        {
            last[3] = (byte)(tables.Read(bits) + last[3] & 7);
            for (var channel = 0; channel < (gray ? 1 : 3); channel++)
                last[channel] = (byte)(last[channel] + colors[last[channel] <= 9 ? 0 : last[channel] <= 21 ? 1 : 2].Read(bits) & 31);
            if (gray) last[1] = last[2] = last[0];
            last.CopyTo(result.AsSpan(i * 4));
        }
        return result;
    }

    private static byte[] ReadSelectors(BitReader bits, int count)
    {
        if (bits.Read(2) != 0) throw new NotSupportedException("The Basis texture uses a shared selector codebook, which no current tool writes.");
        var result = new byte[count * 4];
        if (bits.Read(1) != 0)
        {
            for (var i = 0; i < result.Length; i++) result[i] = (byte)bits.Read(8);
            return result;
        }
        var code = ReadCode(bits);
        for (var i = 0; i < result.Length; i++) result[i] = i < 4 ? (byte)bits.Read(8) : (byte)(code.Read(bits) ^ result[i - 4]);
        return result;
    }

    /// <param name="channels">What each slice holds, from the format description.</param>
    public byte[] DecodeLevel(ReadOnlySpan<byte> data, int level, int width, int height, int[] channels)
    {
        var image = _images.AsSpan(level * ImageDescription);
        uint Field(ReadOnlySpan<byte> image, int index) => BinaryPrimitives.ReadUInt32LittleEndian(image[(index * 4)..]);
        if ((Field(image, 0) & 2) != 0) throw new NotSupportedException("The Basis texture is a frame of a video.");
        var result = new byte[width * height * 4];
        for (var i = 3; i < result.Length; i += 4) result[i] = 255;
        DecodeSlice(BasisTexture.Slice(data, Field(image, 1), Field(image, 2)), width, height, (color, at) => color.CopyTo(result.AsSpan(at)));
        if (Field(image, 4) == 0) return result;
        // The second slice is gray: the alpha, or the green of a texture with two channels.
        const int Green = 4;
        var target = channels.Length > 1 && channels[1] == Green ? 1 : 3;
        DecodeSlice(BasisTexture.Slice(data, Field(image, 3), Field(image, 4)), width, height, (color, at) => result[at + target] = color[1]);
        return result;
    }

    private delegate void Store(ReadOnlySpan<byte> color, int at);

    private void DecodeSlice(ReadOnlySpan<byte> data, int width, int height, Store store)
    {
        var bits = new BitReader(data.ToArray());
        var (columns, rows) = (width + 3 >> 2, height + 3 >> 2);
        var (endpointCount, selectorCount) = (_endpoints.Length / 4, _selectors.Length / 4);
        var above = new int[columns];
        var current = new int[columns];
        // Two rows of 2x2 blocks share a symbol with how each block finds its endpoint.
        var lowerPredictions = new int[columns + 1 >> 1];
        var history = new int[_historySize];
        var oldest = _historySize / 2;
        var (prediction, predictionRepeats, endpoint, selectorRun) = (0, 0, 0, 0);
        Span<byte> colors = stackalloc byte[12];
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                int kinds;
                if ((row & 1) != 0) kinds = lowerPredictions[column >> 1];
                else
                {
                    if ((column & 1) == 0)
                    {
                        if (predictionRepeats > 0) predictionRepeats--;
                        else
                        {
                            var symbol = _predictionCode.Read(bits);
                            if (symbol == RepeatLastPrediction) predictionRepeats = ReadVariable(bits, 4) + 3 - 1;
                            else prediction = symbol;
                        }
                        lowerPredictions[column >> 1] = prediction >> 4;
                    }
                    kinds = prediction & 15;
                }
                switch (kinds >> (column & 1) * 2 & 3)
                {
                    case 0 when column > 0: break;
                    case 1 when row > 0: endpoint = above[column]; break;
                    case 2 when row > 0 && column > 0: endpoint = above[column - 1]; break;
                    case 3:
                        endpoint += _endpointCode.Read(bits);
                        if (endpoint >= endpointCount) endpoint -= endpointCount;
                        break;
                    default: throw Invalid();
                }
                current[column] = endpoint;

                var selector = selectorCount;
                if (selectorRun > 0) selectorRun--;
                else
                {
                    selector = _selectorCode.Read(bits);
                    if (selector == selectorCount + _historySize)
                    {
                        var run = _runCode.Read(bits);
                        selectorRun = (run == RunSymbols - 1 ? ReadVariable(bits, 7) : run) + RunThreshold - 1;
                        selector = selectorCount;
                    }
                }
                if (selector >= selectorCount)
                {
                    var used = selector - selectorCount;
                    if (used >= history.Length) throw Invalid();
                    selector = history[used];
                    (history[used / 2], history[used]) = (history[used], history[used / 2]);
                }
                else if (history.Length > 0)
                {
                    history[oldest++] = selector;
                    if (oldest == history.Length) oldest = history.Length / 2;
                }
                if (endpoint >= endpointCount || selector >= selectorCount) throw Invalid();

                var color = _endpoints.AsSpan(endpoint * 4, 4);
                var modifiers = Modifiers[color[3]];
                for (var i = 0; i < 12; i++)
                    colors[i] = (byte)Math.Clamp((color[i % 3] << 3 | color[i % 3] >> 2) + modifiers[i / 3], 0, 255);
                for (var y = 0; y < Math.Min(4, height - row * 4); y++)
                    for (var x = 0; x < Math.Min(4, width - column * 4); x++)
                        store(colors.Slice((_selectors[selector * 4 + y] >> x * 2 & 3) * 3, 3), ((row * 4 + y) * width + column * 4 + x) * 4);
            }
            (above, current) = (current, above);
        }
    }

    private static int ReadVariable(BitReader bits, int chunk)
    {
        var value = 0;
        for (var shift = 0; shift < 32; shift += chunk)
        {
            var part = (int)bits.Read(chunk + 1);
            value |= (part & (1 << chunk) - 1) << shift;
            if (part >> chunk == 0) break;
        }
        return value;
    }
}
