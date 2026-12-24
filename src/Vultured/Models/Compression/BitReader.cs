namespace Vultured;

/// <summary>Reads bits from the lowest of each byte up, as WebP lossless, Basis Universal and Draco store them.</summary>
internal sealed class BitReader(ReadOnlyMemory<byte> data)
{
    private int _position;
    private ulong _bits;
    private int _count;

    /// <summary>The next bits without consuming them. Past the end they are zero.</summary>
    public uint Peek(int count)
    {
        var span = data.Span;
        while (_count < count)
        {
            // Zeros past the end let a code be looked up there; consuming them is what fails.
            if (_position < span.Length) _bits |= (ulong)span[_position] << _count;
            _position++;
            _count += 8;
        }
        return (uint)(_bits & ((1ul << count) - 1));
    }

    public void Skip(int count)
    {
        _bits >>= count;
        _count -= count;
        if (((long)_position * 8) - _count > (long)data.Length * 8) throw new InvalidDataException("The compressed data ends early.");
    }

    public uint Read(int count)
    {
        var value = Peek(count);
        Skip(count);
        return value;
    }

    /// <summary>Whole bytes that hold the bits consumed so far.</summary>
    public int BytesRead => (int)((((long)_position * 8) - _count + 7) / 8);
}

/// <summary>A canonical prefix code whose codes start at their highest bit, with lengths of up to 16 bits.</summary>
internal sealed class PrefixCode
{
    private const int MaxLength = 16;
    private const int FastBits = 9;

    /// <summary>The symbol shifted left by 5 with the length of its code below, or 0 for a longer code.</summary>
    private readonly int[] _fast = new int[1 << FastBits];
    private readonly int[] _count = new int[MaxLength + 1];
    private readonly int[] _symbols;
    private readonly int _single = -1;

    /// <param name="lengths">The length of the code of each symbol, 0 for one that is not used.</param>
    /// <param name="emptySingle">A code of one symbol takes no bits, as in WebP.</param>
    public PrefixCode(ReadOnlySpan<byte> lengths, bool emptySingle)
    {
        var used = 0;
        foreach (var length in lengths)
            if (length > 0) (_count[length], used) = (_count[length] + 1, used + 1);
        _symbols = new int[used];
        if (used == 0) return;
        if (used == 1 && emptySingle)
        {
            _single = lengths.IndexOfAnyExcept((byte)0);
            return;
        }
        var starts = new int[MaxLength + 2];
        var codes = new int[MaxLength + 2];
        for (var length = 1; length <= MaxLength; length++)
        {
            starts[length + 1] = starts[length] + _count[length];
            codes[length + 1] = (codes[length] + _count[length]) << 1;
            if (codes[length] + _count[length] > 1 << length) throw new InvalidDataException("The compressed data has an invalid prefix code.");
        }
        for (var symbol = 0; symbol < lengths.Length; symbol++)
        {
            int length = lengths[symbol];
            if (length == 0) continue;
            _symbols[starts[length]++] = symbol;
            var code = codes[length]++;
            if (length > FastBits) continue;
            var reversed = 0;
            for (var bit = 0; bit < length; bit++) reversed |= ((code >> bit) & 1) << (length - 1 - bit);
            for (; reversed < _fast.Length; reversed += 1 << length) _fast[reversed] = symbol << 5 | length;
        }
    }

    public int Read(BitReader bits)
    {
        if (_single >= 0) return _single;
        var peeked = bits.Peek(MaxLength);
        var entry = _fast[peeked & (_fast.Length - 1)];
        if (entry != 0)
        {
            bits.Skip(entry & 31);
            return entry >> 5;
        }
        var (code, first, index) = (0, 0, 0);
        for (var length = 1; length <= MaxLength; length++)
        {
            code |= (int)(peeked >> (length - 1)) & 1;
            if (code - first < _count[length])
            {
                bits.Skip(length);
                return _symbols[index + code - first];
            }
            index += _count[length];
            first = (first + _count[length]) << 1;
            code <<= 1;
        }
        throw new InvalidDataException("The compressed data has a code that stands for nothing.");
    }
}
