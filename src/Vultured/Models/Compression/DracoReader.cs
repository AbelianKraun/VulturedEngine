using System.Buffers.Binary;

namespace Vultured;

/// <summary>Reads the values, bits and entropy-coded symbols of a Draco bitstream.</summary>
internal sealed class DracoReader(ReadOnlyMemory<byte> data)
{
    private int _position;

    public static InvalidDataException Invalid() => new("The file has damaged Draco data.");

    public int Left => data.Length - _position;

    public ReadOnlyMemory<byte> Take(long count)
    {
        if (count < 0 || count > Left) throw Invalid();
        var taken = data.Slice(_position, (int)count);
        _position += (int)count;
        return taken;
    }

    public byte Byte() => Take(1).Span[0];
    public int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(4).Span);
    public float Float() => BinaryPrimitives.ReadSingleLittleEndian(Take(4).Span);

    public ulong Variable()
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            var part = Byte();
            value |= (ulong)(part & 127) << shift;
            if (part < 128) return value;
        }
        throw Invalid();
    }

    /// <summary>A count, which cannot reasonably exceed <paramref name="limit"/>.</summary>
    public int Count(long limit = int.MaxValue / 16)
    {
        var value = Variable();
        return value <= (ulong)limit ? (int)value : throw Invalid();
    }

    /// <summary>Reads bits with <paramref name="read"/>, and goes on at the next whole byte.</summary>
    public void Bits(Action<BitReader> read)
    {
        var bits = new BitReader(data[_position..]);
        read(bits);
        Take(bits.BytesRead);
    }

    /// <summary>A block of bits that all have the same probability of being 0.</summary>
    public DracoBits BitBlock()
    {
        var probability = Byte();
        return new(Take(Count()), probability);
    }

    /// <summary>Entropy-coded unsigned values. The tagged scheme stores one bit length for the <paramref name="components"/> of an entry.</summary>
    public int[] Symbols(int count, int components)
    {
        var result = new int[count];
        if (count == 0) return result;
        switch (Byte())
        {
            case 0:
                var tags = new SymbolCode(this, 5);
                var tagged = tags.Start(this);
                Bits(bits =>
                {
                    for (var i = 0; i < count; i += components)
                    {
                        var length = tags.Read(ref tagged);
                        for (var j = 0; j < components; j++) result[i + j] = (int)bits.Read(length);
                    }
                });
                break;
            case 1:
                var bitLength = Byte();
                if (bitLength is 0 or > 18) throw Invalid();
                var code = new SymbolCode(this, bitLength);
                var state = code.Start(this);
                for (var i = 0; i < count; i++) result[i] = code.Read(ref state);
                break;
            default: throw Invalid();
        }
        return result;
    }

    /// <summary>The state of an rANS decoder, which reads its bytes from the last to the first.</summary>
    public struct Rans
    {
        private readonly ReadOnlyMemory<byte> _data;
        private int _left;
        public uint State;

        public Rans(ReadOnlyMemory<byte> data, uint low)
        {
            // The two highest bits of the last byte say how many bytes the first state takes.
            var bytes = data.IsEmpty ? throw Invalid() : (data.Span[^1] >> 6) + 1;
            if (bytes > data.Length) throw Invalid();
            _data = data;
            _left = data.Length - bytes;
            for (var i = 0; i < bytes; i++) State |= (uint)data.Span[_left + i] << i * 8;
            State = (State & (uint)((1ul << bytes * 8 - 2) - 1)) + low;
        }

        public void Fill(uint low)
        {
            while (State < low && _left > 0) State = State << 8 | _data.Span[--_left];
        }
    }

    /// <summary>The probabilities of a set of symbols.</summary>
    private sealed class SymbolCode
    {
        private readonly int _precision;
        private readonly uint[] _probability;
        private readonly uint[] _start;
        private readonly int[] _symbolAt;

        public SymbolCode(DracoReader reader, int bitLength)
        {
            _precision = Math.Clamp(3 * bitLength / 2, 12, 20);
            var count = reader.Count(1 << 20);
            _probability = new uint[count];
            for (var i = 0; i < count; i++)
            {
                int first = reader.Byte();
                var kind = first & 3;
                var value = (uint)first >> 2;
                if (kind == 3)
                {
                    // A run of symbols that do not occur.
                    i += (int)value;
                    if (i >= count) throw Invalid();
                    continue;
                }
                for (var extra = 0; extra < kind; extra++) value |= (uint)reader.Byte() << 8 * (extra + 1) - 2;
                _probability[i] = value;
            }
            _start = new uint[count];
            _symbolAt = new int[1 << _precision];
            uint total = 0;
            for (var i = 0; i < count; i++)
            {
                _start[i] = total;
                if (_probability[i] > _symbolAt.Length - total) throw Invalid();
                Array.Fill(_symbolAt, i, (int)total, (int)_probability[i]);
                total += _probability[i];
            }
            if (total != _symbolAt.Length) throw Invalid();
        }

        private uint Low => 4u << _precision;

        public Rans Start(DracoReader reader) => new(reader.Take(reader.Count()), Low);

        public int Read(ref Rans rans)
        {
            rans.Fill(Low);
            var rest = rans.State & (1u << _precision) - 1;
            var symbol = _symbolAt[rest];
            rans.State = (rans.State >> _precision) * _probability[symbol] + rest - _start[symbol];
            return symbol;
        }
    }
}

/// <summary>Bits coded with one probability.</summary>
internal sealed class DracoBits(ReadOnlyMemory<byte> data, byte zeroProbability)
{
    private const uint Low = 4096;
    private DracoReader.Rans _rans = new(data, Low);

    public bool Read()
    {
        _rans.Fill(Low);
        var one = 256u - zeroProbability;
        var (whole, rest) = (_rans.State >> 8, _rans.State & 255);
        var scaled = whole * one;
        var bit = rest < one;
        _rans.State = bit ? scaled + rest : _rans.State - scaled - one;
        return bit;
    }
}
