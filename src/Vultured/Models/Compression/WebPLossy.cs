namespace Vultured;

/// <summary>Decodes a VP8 key frame, the lossy bitstream of WebP: RFC 6386, with the chroma filter and color matrix of libwebp.</summary>
internal sealed class WebPLossy
{
    /// <summary>Reads bits whose probabilities are known: the arithmetic decoder of section 7 of the RFC.</summary>
    private sealed class BoolReader(ReadOnlyMemory<byte> data)
    {
        private int _position;
        private uint _value;
        private int _bits = -8;
        private uint _range = 254;

        public bool Read(int probability)
        {
            if (_bits < 0)
            {
                // Zeros follow the end of the data.
                _value = _value << 8 | (_position < data.Length ? data.Span[_position] : 0u);
                _position++;
                _bits += 8;
            }
            var split = _range * (uint)probability >> 8;
            var bit = _value >> _bits > split;
            if (bit)
            {
                _range -= split + 1;
                _value -= split + 1 << _bits;
            }
            else _range = split;
            while (_range < 127)
            {
                _range = _range << 1 | 1;
                _bits--;
                if (_bits >= 0) continue;
                _value = _value << 8 | (_position < data.Length ? data.Span[_position] : 0u);
                _position++;
                _bits += 8;
            }
            return bit;
        }

        public bool Flag() => Read(128);

        public int Bits(int count)
        {
            var value = 0;
            while (count-- > 0) value = value << 1 | (Read(128) ? 1 : 0);
            return value;
        }

        public int Signed(int count)
        {
            var value = Bits(count);
            return Flag() ? -value : value;
        }

        public int OptionalSigned(int count) => Flag() ? Signed(count) : 0;
    }

    private const int Dc = 0, TrueMotion = 1, Vertical = 2, Horizontal = 3, DownRight = 4, VerticalRight = 5, DownLeft = 6, VerticalLeft = 7,
        HorizontalDown = 8, HorizontalUp = 9;
    private const int BlockTypes = 4, Bands = 8, Contexts = 3, Nodes = 11;

    private static ReadOnlySpan<byte> ZigZag => [0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15];
    private static ReadOnlySpan<byte> BandOf => [0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7, 0];

    private readonly record struct Steps(int LumaDc, int LumaAc, int SecondDc, int SecondAc, int ChromaDc, int ChromaAc);

    private struct Macroblock
    {
        public byte Segment;
        public bool Skip;
        /// <summary>Each 4x4 block has its own mode.</summary>
        public bool Split;
        public byte Luma, Chroma;
        public bool HasCoefficients;
    }

    /// <summary>A color plane with a border of one pixel to the left and above, and the pixels above to the right.</summary>
    private sealed class Plane(int width, int height)
    {
        public readonly int Stride = width + 32;
        public readonly byte[] Data = new byte[(width + 32) * (height + 1)];
        public int At(int x, int y) => (y + 1) * Stride + x + 1;

        public void SetBorder(int height)
        {
            Data.AsSpan(0, Stride).Fill(127);
            for (var y = 0; y < height; y++) Data[At(-1, y)] = 129;
        }
    }

    private readonly int _width, _height, _columns, _rows;
    private readonly BoolReader _header;
    private readonly BoolReader[] _partitions;
    private readonly byte[] _coefficients = WebPTables.Coefficients.ToArray();
    private readonly Steps[] _steps = new Steps[4];
    private readonly bool _segmented, _segmentMap, _absoluteSegments;
    private readonly int[] _segmentFilter = new int[4];
    private readonly byte[] _segmentTree = [255, 255, 255];
    private readonly bool _simpleFilter;
    private readonly int _filterLevel, _sharpness;
    private readonly bool _adjustFilter;
    private readonly int _intraAdjustment, _splitAdjustment;
    private readonly int _skipProbability;
    private readonly Plane _luma, _blue, _red;

    public static (int Width, int Height) ReadSize(ReadOnlySpan<byte> data)
    {
        if (data.Length < 10 || (data[0] & 1) != 0 || data[3] != 0x9d || data[4] != 1 || data[5] != 0x2a)
            throw new InvalidDataException("The WebP image has a damaged header.");
        return ((data[6] | data[7] << 8) & 0x3fff, (data[8] | data[9] << 8) & 0x3fff);
    }

    public WebPLossy(ReadOnlyMemory<byte> data)
    {
        var span = data.Span;
        (_width, _height) = ReadSize(span);
        (_columns, _rows) = (_width + 15 >> 4, _height + 15 >> 4);
        var firstLength = (span[0] | span[1] << 8 | span[2] << 16) >> 5;
        if (firstLength > data.Length - 10) throw new InvalidDataException("The WebP image ends early.");
        var header = _header = new(data.Slice(10, firstLength));
        header.Bits(2); // Color space and clamping: every decoder clamps.

        var segmentSteps = new int[4];
        _segmented = header.Flag();
        if (_segmented)
        {
            _segmentMap = header.Flag();
            if (header.Flag())
            {
                _absoluteSegments = header.Flag();
                for (var i = 0; i < 4; i++) segmentSteps[i] = header.OptionalSigned(7);
                for (var i = 0; i < 4; i++) _segmentFilter[i] = header.OptionalSigned(6);
            }
            if (_segmentMap)
                for (var i = 0; i < 3; i++) _segmentTree[i] = header.Flag() ? (byte)header.Bits(8) : (byte)255;
        }

        _simpleFilter = header.Flag();
        _filterLevel = header.Bits(6);
        _sharpness = header.Bits(3);
        _adjustFilter = header.Flag();
        if (_adjustFilter && header.Flag())
        {
            // Four for the reference frames, of which a still image has the first, and four for the modes, likewise.
            _intraAdjustment = header.OptionalSigned(6);
            for (var i = 0; i < 3; i++) header.OptionalSigned(6);
            _splitAdjustment = header.OptionalSigned(6);
            for (var i = 0; i < 3; i++) header.OptionalSigned(6);
        }

        _partitions = new BoolReader[1 << header.Bits(2)];
        var sizes = 10 + firstLength;
        var start = sizes + 3 * (_partitions.Length - 1);
        if (start > data.Length) throw new InvalidDataException("The WebP image ends early.");
        for (var i = 0; i < _partitions.Length; i++)
        {
            var length = data.Length - start;
            if (i < _partitions.Length - 1)
                length = Math.Min(length, span[sizes + i * 3] | span[sizes + i * 3 + 1] << 8 | span[sizes + i * 3 + 2] << 16);
            _partitions[i] = new(data.Slice(start, length));
            start += length;
        }

        var index = header.Bits(7);
        var (lumaDc, secondDc, secondAc) = (header.OptionalSigned(4), header.OptionalSigned(4), header.OptionalSigned(4));
        var (chromaDc, chromaAc) = (header.OptionalSigned(4), header.OptionalSigned(4));
        for (var i = 0; i < 4; i++)
        {
            var step = !_segmented ? index : _absoluteSegments ? segmentSteps[i] : index + segmentSteps[i];
            _steps[i] = new(DcStep(step + lumaDc), AcStep(step), DcStep(step + secondDc) * 2, Math.Max(8, AcStep(step + secondAc) * 101581 >> 16),
                WebPTables.DcSteps[Math.Clamp(step + chromaDc, 0, 117)], AcStep(step + chromaAc));
        }
        header.Flag(); // Whether later frames keep the probabilities.
        for (var i = 0; i < _coefficients.Length; i++)
            if (header.Read(WebPTables.CoefficientUpdates[i])) _coefficients[i] = (byte)header.Bits(8);
        _skipProbability = header.Flag() ? header.Bits(8) : -1;

        _luma = new(_columns * 16, _rows * 16);
        _blue = new(_columns * 8, _rows * 8);
        _red = new(_columns * 8, _rows * 8);

        static int DcStep(int step) => WebPTables.DcSteps[Math.Clamp(step, 0, 127)];
        static int AcStep(int step) => WebPTables.AcSteps[Math.Clamp(step, 0, 127)];
    }

    public byte[] Decode()
    {
        _luma.SetBorder(_rows * 16);
        _blue.SetBorder(_rows * 8);
        _red.SetBorder(_rows * 8);
        var blocks = new Macroblock[_columns * _rows];
        var modes = new byte[16];
        var aboveModes = new byte[_columns * 4];
        var leftModes = new byte[4];
        // Whether the blocks above and to the left have coefficients: four of luma, two of each chroma, and the second-order one.
        var above = new byte[_columns * 9];
        var left = new byte[9];
        var coefficients = new short[25 * 16];
        for (var row = 0; row < _rows; row++)
        {
            Array.Clear(leftModes);
            Array.Clear(left);
            for (var column = 0; column < _columns; column++)
            {
                ref var block = ref blocks[row * _columns + column];
                ReadModes(ref block, modes, aboveModes.AsSpan(column * 4, 4), leftModes);
                Array.Clear(coefficients);
                var blockAbove = above.AsSpan(column * 9, 9);
                if (!block.Skip) block.HasCoefficients = ReadCoefficients(_partitions[row & _partitions.Length - 1], block, coefficients, blockAbove, left);
                else
                {
                    blockAbove[..8].Clear();
                    left.AsSpan(0, 8).Clear();
                    if (!block.Split) blockAbove[8] = left[8] = 0;
                }
                Reconstruct(column, row, block, modes, coefficients);
            }
        }
        if (_filterLevel > 0) SmoothEdges(blocks);
        return ToRgba();
    }

    private void ReadModes(ref Macroblock block, byte[] modes, Span<byte> above, byte[] left)
    {
        var header = _header;
        if (_segmentMap) block.Segment = (byte)(header.Read(_segmentTree[0]) ? 2 + (header.Read(_segmentTree[2]) ? 1 : 0) : header.Read(_segmentTree[1]) ? 1 : 0);
        block.Skip = _skipProbability >= 0 && header.Read(_skipProbability);
        block.Split = !header.Read(145);
        if (!block.Split)
        {
            block.Luma = (byte)(header.Read(156) ? header.Read(128) ? TrueMotion : Horizontal : header.Read(163) ? Vertical : Dc);
            above.Fill(block.Luma);
            left.AsSpan().Fill(block.Luma);
        }
        else
            for (var i = 0; i < 16; i++)
            {
                var tree = WebPTables.BlockModes.Slice((above[i & 3] * 10 + left[i >> 2]) * 9, 9);
                modes[i] = above[i & 3] = left[i >> 2] = (byte)(!header.Read(tree[0]) ? Dc : !header.Read(tree[1]) ? TrueMotion : !header.Read(tree[2]) ? Vertical
                    : !header.Read(tree[3]) ? !header.Read(tree[4]) ? Horizontal : !header.Read(tree[5]) ? DownRight : VerticalRight
                    : !header.Read(tree[6]) ? DownLeft : !header.Read(tree[7]) ? VerticalLeft : !header.Read(tree[8]) ? HorizontalDown : HorizontalUp);
            }
        block.Chroma = (byte)(!header.Read(142) ? Dc : !header.Read(114) ? Vertical : header.Read(183) ? TrueMotion : Horizontal);
    }

    /// <returns>Whether anything is added to the prediction.</returns>
    private bool ReadCoefficients(BoolReader reader, in Macroblock block, short[] coefficients, Span<byte> above, byte[] left)
    {
        var steps = _steps[block.Segment];
        var any = false;
        var (first, type) = (0, 3);
        if (!block.Split)
        {
            Span<short> second = stackalloc short[16];
            var end = ReadBlock(reader, 1, above[8] + left[8], steps.SecondDc, steps.SecondAc, 0, second);
            above[8] = left[8] = (byte)(end > 0 ? 1 : 0);
            if (end > 0) SpreadDc(second, coefficients);
            (first, type) = (1, 0);
        }
        for (var i = 0; i < 16; i++) any |= Read(i, type, i & 3, i >> 2, steps.LumaDc, steps.LumaAc, first, above, left);
        for (var i = 0; i < 8; i++)
        {
            var plane = 4 + (i >> 2) * 2;
            any |= Read(16 + i, 2, plane + (i & 1), plane + (i >> 1 & 1), steps.ChromaDc, steps.ChromaAc, 0, above, left);
        }
        return any;

        bool Read(int index, int type, int x, int y, int dc, int ac, int first, Span<byte> above, byte[] left)
        {
            var output = coefficients.AsSpan(index * 16, 16);
            var end = ReadBlock(reader, type, above[x] + left[y], dc, ac, first, output);
            above[x] = left[y] = (byte)(end > first ? 1 : 0);
            return end > 1 || output[0] != 0;
        }
    }

    /// <returns>One past the last coefficient that is not zero, or <paramref name="first"/> without any.</returns>
    private int ReadBlock(BoolReader reader, int type, int context, int dc, int ac, int first, Span<short> output)
    {
        var at = first;
        var tree = Tree(at, context);
        while (at < 16)
        {
            if (!reader.Read(tree[0])) return at;
            while (!reader.Read(tree[1]))
            {
                if (++at == 16) return 16;
                tree = Tree(at, 0);
            }
            var value = 1;
            context = 1;
            if (reader.Read(tree[2]))
            {
                value = ReadLarge(reader, tree);
                context = 2;
            }
            if (reader.Flag()) value = -value;
            output[ZigZag[at]] = (short)(value * (at > 0 ? ac : dc));
            at++;
            tree = Tree(at, context);
        }
        return 16;

        ReadOnlySpan<byte> Tree(int at, int context) => _coefficients.AsSpan(((type * Bands + BandOf[at]) * Contexts + context) * Nodes, Nodes);
    }

    private static int ReadLarge(BoolReader reader, ReadOnlySpan<byte> tree)
    {
        if (!reader.Read(tree[3])) return !reader.Read(tree[4]) ? 2 : reader.Read(tree[5]) ? 4 : 3;
        if (!reader.Read(tree[6]))
        {
            if (!reader.Read(tree[7])) return reader.Read(159) ? 6 : 5;
            var high = reader.Read(165) ? 2 : 0;
            return 7 + high + (reader.Read(145) ? 1 : 0);
        }
        var category = reader.Read(tree[8]) ? reader.Read(tree[10]) ? 3 : 2 : reader.Read(tree[9]) ? 1 : 0;
        ReadOnlySpan<byte> bits = category switch
        {
            0 => [173, 148, 140],
            1 => [176, 155, 140, 135],
            2 => [180, 157, 141, 134, 130],
            _ => [254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129],
        };
        var value = 0;
        foreach (var probability in bits) value = value << 1 | (reader.Read(probability) ? 1 : 0);
        return value + 3 + (8 << category);
    }

    /// <summary>The Walsh-Hadamard transform that gives the first coefficient of each luma block.</summary>
    private static void SpreadDc(ReadOnlySpan<short> input, short[] coefficients)
    {
        Span<int> rows = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            var (a, b) = (input[i] + input[12 + i], input[4 + i] + input[8 + i]);
            var (c, d) = (input[4 + i] - input[8 + i], input[i] - input[12 + i]);
            (rows[i], rows[4 + i], rows[8 + i], rows[12 + i]) = (a + b, d + c, a - b, d - c);
        }
        for (var i = 0; i < 4; i++)
        {
            var row = rows.Slice(i * 4, 4);
            var dc = row[0] + 3;
            var (a, b, c, d) = (dc + row[3], row[1] + row[2], row[1] - row[2], dc - row[3]);
            coefficients[i * 64] = (short)(a + b >> 3);
            coefficients[i * 64 + 16] = (short)(d + c >> 3);
            coefficients[i * 64 + 32] = (short)(a - b >> 3);
            coefficients[i * 64 + 48] = (short)(d - c >> 3);
        }
    }

    private void Reconstruct(int column, int row, in Macroblock block, byte[] modes, short[] coefficients)
    {
        var (x, y) = (column * 16, row * 16);
        if (block.Split)
        {
            Span<byte> topRight = stackalloc byte[4];
            var data = _luma.Data;
            // Every row of blocks sees the pixels above the macroblock to the right, which is all that is decoded by then.
            if (row > 0 && column == _columns - 1) topRight.Fill(data[_luma.At(x + 15, y - 1)]);
            else data.AsSpan(_luma.At(x + 16, y - 1), 4).CopyTo(topRight);
            for (var i = 0; i < 16; i++)
            {
                var at = _luma.At(x + (i & 3) * 4, y + (i >> 2) * 4);
                PredictBlock(at, modes[i], (i & 3) == 3 ? topRight : data.AsSpan(at - _luma.Stride + 4, 4));
                AddResidual(_luma, at, coefficients.AsSpan(i * 16, 16));
            }
        }
        else
        {
            Predict(_luma, x, y, 16, block.Luma);
            for (var i = 0; i < 16; i++) AddResidual(_luma, _luma.At(x + (i & 3) * 4, y + (i >> 2) * 4), coefficients.AsSpan(i * 16, 16));
        }
        foreach (var (plane, first) in ((Plane, int)[])[(_blue, 16), (_red, 20)])
        {
            Predict(plane, column * 8, row * 8, 8, block.Chroma);
            for (var i = 0; i < 4; i++) AddResidual(plane, plane.At(column * 8 + (i & 1) * 4, row * 8 + (i >> 1) * 4), coefficients.AsSpan((first + i) * 16, 16));
        }
    }

    private static byte Clip(int value) => (byte)Math.Clamp(value, 0, 255);

    private static void Predict(Plane plane, int x, int y, int size, int mode)
    {
        var (data, stride, at) = (plane.Data, plane.Stride, plane.At(x, y));
        switch (mode)
        {
            case Vertical:
                for (var row = 0; row < size; row++) data.AsSpan(at - stride, size).CopyTo(data.AsSpan(at + row * stride));
                break;
            case Horizontal:
                for (var row = 0; row < size; row++) data.AsSpan(at + row * stride, size).Fill(data[at + row * stride - 1]);
                break;
            case TrueMotion: AddGradient(plane, at, size); break;
            default:
                var (sum, count) = (0, 0);
                for (var i = 0; y > 0 && i < size; i++, count++) sum += data[at - stride + i];
                for (var i = 0; x > 0 && i < size; i++, count++) sum += data[at + i * stride - 1];
                var average = count == 0 ? (byte)128 : (byte)((sum + count / 2) / count);
                for (var row = 0; row < size; row++) data.AsSpan(at + row * stride, size).Fill(average);
                break;
        }
    }

    private static void AddGradient(Plane plane, int at, int size)
    {
        var (data, stride) = (plane.Data, plane.Stride);
        int corner = data[at - stride - 1];
        for (var row = 0; row < size; row++)
        {
            var left = data[at + row * stride - 1] - corner;
            for (var column = 0; column < size; column++) data[at + row * stride + column] = Clip(data[at - stride + column] + left);
        }
    }

    private void PredictBlock(int at, int mode, ReadOnlySpan<byte> right)
    {
        var (data, stride) = (_luma.Data, _luma.Stride);
        // The edge from the lowest pixel on the left, over the corner, to the last one above on the right.
        Span<int> edge = stackalloc int[13];
        for (var i = 0; i < 4; i++)
        {
            edge[i] = data[at + (3 - i) * stride - 1];
            edge[5 + i] = data[at - stride + i];
            edge[9 + i] = right[i];
        }
        edge[4] = data[at - stride - 1];
        Span<byte> output = stackalloc byte[16];
        switch (mode)
        {
            case Dc:
                var sum = 4;
                for (var i = 0; i < 4; i++) sum += edge[i] + edge[5 + i];
                output.Fill((byte)(sum >> 3));
                break;
            case TrueMotion:
                for (var i = 0; i < 16; i++) output[i] = Clip(edge[3 - (i >> 2)] + edge[5 + (i & 3)] - edge[4]);
                break;
            case Vertical:
                for (var i = 0; i < 16; i++) output[i] = Smooth(edge, 5 + (i & 3));
                break;
            case Horizontal:
                for (var i = 0; i < 16; i++) output[i] = i < 12 ? Smooth(edge, 3 - (i >> 2)) : (byte)(edge[1] + 3 * edge[0] + 2 >> 2);
                break;
            case DownRight:
                for (var i = 0; i < 16; i++) output[i] = Smooth(edge, 4 - (i >> 2) + (i & 3));
                break;
            case DownLeft:
                for (var i = 0; i < 16; i++)
                {
                    var step = (i >> 2) + (i & 3);
                    output[i] = step < 6 ? Smooth(edge, 6 + step) : (byte)(edge[11] + 3 * edge[12] + 2 >> 2);
                }
                break;
            case VerticalRight:
                for (var i = 0; i < 16; i++)
                {
                    var (x, y) = (i & 3, i >> 2);
                    var step = 2 * x - y;
                    output[i] = step < -1 ? Smooth(edge, 5 - y) : step == -1 ? Smooth(edge, 4)
                        : (step & 1) == 0 ? Middle(edge, 4 + step / 2) : Smooth(edge, 4 + (step + 1) / 2);
                }
                break;
            case VerticalLeft:
                for (var i = 0; i < 16; i++)
                {
                    var (x, y) = (i & 3, i >> 2);
                    output[i] = i == 11 ? Smooth(edge, 10) : i == 15 ? Smooth(edge, 11)
                        : (y & 1) == 0 ? Middle(edge, 5 + x + y / 2) : Smooth(edge, 6 + x + y / 2);
                }
                break;
            case HorizontalDown:
                for (var i = 0; i < 16; i++)
                {
                    var (x, y) = (i & 3, i >> 2);
                    var step = 2 * y - x;
                    output[i] = step < -1 ? Smooth(edge, 3 + x) : step == -1 ? Smooth(edge, 4)
                        : (step & 1) == 0 ? Middle(edge, 3 - step / 2) : Smooth(edge, 4 - (step + 1) / 2);
                }
                break;
            default:
                for (var i = 0; i < 16; i++)
                {
                    var step = 2 * (i >> 2) + (i & 3);
                    output[i] = step > 5 ? (byte)edge[0] : step == 5 ? (byte)(edge[1] + 3 * edge[0] + 2 >> 2)
                        : (step & 1) == 0 ? Middle(edge, 2 - step / 2) : Smooth(edge, 2 - step / 2);
                }
                break;
        }
        for (var row = 0; row < 4; row++) output.Slice(row * 4, 4).CopyTo(data.AsSpan(at + row * stride));

        static byte Smooth(ReadOnlySpan<int> edge, int i) => (byte)(edge[i - 1] + 2 * edge[i] + edge[i + 1] + 2 >> 2);
        static byte Middle(ReadOnlySpan<int> edge, int i) => (byte)(edge[i] + edge[i + 1] + 1 >> 1);
    }

    private static void AddResidual(Plane plane, int at, ReadOnlySpan<short> input)
    {
        if (input.IndexOfAnyExcept((short)0) < 0) return;
        Span<int> half = stackalloc int[16];
        for (var i = 0; i < 4; i++)
        {
            var (a, b) = (input[i] + input[8 + i], input[i] - input[8 + i]);
            var (c, d) = (Sine(input[4 + i]) - Cosine(input[12 + i]), Cosine(input[4 + i]) + Sine(input[12 + i]));
            (half[i * 4], half[i * 4 + 1], half[i * 4 + 2], half[i * 4 + 3]) = (a + d, b + c, b - c, a - d);
        }
        for (var i = 0; i < 4; i++)
        {
            var dc = half[i] + 4;
            var (a, b) = (dc + half[8 + i], dc - half[8 + i]);
            var (c, d) = (Sine(half[4 + i]) - Cosine(half[12 + i]), Cosine(half[4 + i]) + Sine(half[12 + i]));
            var row = plane.Data.AsSpan(at + i * plane.Stride, 4);
            row[0] = Clip(row[0] + (a + d >> 3));
            row[1] = Clip(row[1] + (b + c >> 3));
            row[2] = Clip(row[2] + (b - c >> 3));
            row[3] = Clip(row[3] + (a - d >> 3));
        }

        static int Cosine(int value) => (value * 20091 >> 16) + value;
        static int Sine(int value) => value * 35468 >> 16;
    }

    private void SmoothEdges(Macroblock[] blocks)
    {
        for (var i = 0; i < blocks.Length; i++)
        {
            ref readonly var block = ref blocks[i];
            var level = !_segmented ? _filterLevel : _absoluteSegments ? _segmentFilter[block.Segment] : _filterLevel + _segmentFilter[block.Segment];
            if (_adjustFilter) level += _intraAdjustment + (block.Split ? _splitAdjustment : 0);
            level = Math.Clamp(level, 0, 63);
            if (level == 0) continue;
            var inner = _sharpness > 4 ? level >> 2 : _sharpness > 0 ? level >> 1 : level;
            if (_sharpness > 0) inner = Math.Min(inner, 9 - _sharpness);
            inner = Math.Max(1, inner);
            var limit = 2 * level + inner;
            var sharp = level >= 40 ? 2 : level >= 15 ? 1 : 0;
            var (x, y) = (i % _columns * 16, i / _columns * 16);
            var inside = block.Split || block.HasCoefficients;
            for (var direction = 0; direction < 2; direction++)
            {
                var across = direction == 0;
                if ((across ? x : y) > 0) Edge(0, limit + 4, true);
                if (inside) for (var offset = 4; offset < 16; offset += 4) Edge(offset, limit, false);

                void Edge(int offset, int limit, bool outer)
                {
                    Filter(_luma, x + (across ? offset : 0), y + (across ? 0 : offset), 16, limit, outer);
                    if (_simpleFilter || offset is not (0 or 4)) return;
                    Filter(_blue, x / 2 + (across ? offset : 0), y / 2 + (across ? 0 : offset), 8, limit, outer);
                    Filter(_red, x / 2 + (across ? offset : 0), y / 2 + (across ? 0 : offset), 8, limit, outer);
                }

                void Filter(Plane plane, int x, int y, int length, int limit, bool outer)
                {
                    var (step, along) = across ? (1, plane.Stride) : (plane.Stride, 1);
                    for (var (at, end) = (plane.At(x, y), plane.At(x, y) + length * along); at < end; at += along)
                        if (_simpleFilter) FilterSimply(plane.Data, at, step, 2 * limit + 1);
                        else FilterFully(plane.Data, at, step, 2 * limit + 1, inner, sharp, outer);
                }
            }
        }
    }

    private static int Signed(int value) => Math.Clamp(value, -128, 127);
    private static int Narrow(int value) => Math.Clamp(value >> 3, -16, 15);

    private static void FilterSimply(byte[] data, int at, int step, int limit)
    {
        var (p1, p0, q0, q1) = (data[at - 2 * step], data[at - step], data[at], data[at + step]);
        if (4 * Math.Abs(p0 - q0) + Math.Abs(p1 - q1) <= limit) MoveTwo(data, at, step, p1, p0, q0, q1);
    }

    private static void MoveTwo(byte[] data, int at, int step, int p1, int p0, int q0, int q1)
    {
        var move = 3 * (q0 - p0) + Signed(p1 - q1);
        data[at - step] = Clip(p0 + Narrow(move + 3));
        data[at] = Clip(q0 - Narrow(move + 4));
    }

    private static void FilterFully(byte[] data, int at, int step, int limit, int inner, int sharp, bool outer)
    {
        int p3 = data[at - 4 * step], p2 = data[at - 3 * step], p1 = data[at - 2 * step], p0 = data[at - step];
        int q0 = data[at], q1 = data[at + step], q2 = data[at + 2 * step], q3 = data[at + 3 * step];
        if (4 * Math.Abs(p0 - q0) + Math.Abs(p1 - q1) > limit || Math.Abs(p3 - p2) > inner || Math.Abs(p2 - p1) > inner || Math.Abs(p1 - p0) > inner
            || Math.Abs(q3 - q2) > inner || Math.Abs(q2 - q1) > inner || Math.Abs(q1 - q0) > inner) return;
        if (Math.Abs(p1 - p0) > sharp || Math.Abs(q1 - q0) > sharp) MoveTwo(data, at, step, p1, p0, q0, q1);
        else if (outer)
        {
            var move = Signed(3 * (q0 - p0) + Signed(p1 - q1));
            var (near, middle, far) = (27 * move + 63 >> 7, 18 * move + 63 >> 7, 9 * move + 63 >> 7);
            data[at - 3 * step] = Clip(p2 + far);
            data[at - 2 * step] = Clip(p1 + middle);
            data[at - step] = Clip(p0 + near);
            data[at] = Clip(q0 - near);
            data[at + step] = Clip(q1 - middle);
            data[at + 2 * step] = Clip(q2 - far);
        }
        else
        {
            var move = 3 * (q0 - p0);
            var (after, before) = (Narrow(move + 4), Narrow(move + 3));
            var far = after + 1 >> 1;
            data[at - 2 * step] = Clip(p1 + far);
            data[at - step] = Clip(p0 + before);
            data[at] = Clip(q0 - after);
            data[at + step] = Clip(q1 - far);
        }
    }

    private byte[] ToRgba()
    {
        var result = new byte[_width * _height * 4];
        var (chromaWidth, chromaHeight) = (_width + 1 >> 1, _height + 1 >> 1);
        Parallel.For(0, _height, y =>
        {
            // A pixel mixes the nearest chroma sample with the three around it, 9 to 3 to 3 to 1.
            var row = y >> 1;
            var otherRow = Math.Clamp((y & 1) == 0 ? row - 1 : row + 1, 0, chromaHeight - 1);
            for (var x = 0; x < _width; x++)
            {
                var column = x >> 1;
                var otherColumn = Math.Clamp((x & 1) == 0 ? column - 1 : column + 1, 0, chromaWidth - 1);
                var luma = _luma.Data[_luma.At(x, y)] * 19077 >> 8;
                var (blue, red) = (Mix(_blue), Mix(_red));
                var at = (y * _width + x) * 4;
                result[at] = Clip(luma + (red * 26149 >> 8) - 14234 >> 6);
                result[at + 1] = Clip(luma - (blue * 6419 >> 8) - (red * 13320 >> 8) + 8708 >> 6);
                result[at + 2] = Clip(luma + (blue * 33050 >> 8) - 17685 >> 6);
                result[at + 3] = 255;

                int Mix(Plane plane) => 9 * plane.Data[plane.At(column, row)] + 3 * plane.Data[plane.At(otherColumn, row)]
                    + 3 * plane.Data[plane.At(column, otherRow)] + plane.Data[plane.At(otherColumn, otherRow)] + 8 >> 4;
            }
        });
        return result;
    }
}
