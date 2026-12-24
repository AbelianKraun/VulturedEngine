using System.Buffers.Binary;
using System.Numerics;

namespace Vultured;

/// <summary>
/// Decodes the vertex and index streams of EXT_meshopt_compression and KHR_meshopt_compression. The layout is in the
/// appendices of the extensions.
/// </summary>
internal static class Meshopt
{
    /// <param name="filter">NONE, OCTAHEDRAL, QUATERNION, EXPONENTIAL or COLOR, or null for none.</param>
    public static byte[] Decode(ReadOnlySpan<byte> source, int count, int stride, string mode, string? filter)
    {
        if (count < 0 || stride <= 0 || (long)count * stride > int.MaxValue) throw Invalid();
        switch (mode)
        {
            case "ATTRIBUTES":
                var result = DecodeVertices(source, count, stride);
                Filter(result, stride, filter ?? "NONE");
                return result;
            case "TRIANGLES": return Pack(DecodeTriangles(source, count), stride);
            case "INDICES": return Pack(DecodeSequence(source, count), stride);
            default: throw new NotSupportedException($"The file has a meshopt stream of the unknown mode {mode}.");
        }
    }

    private static InvalidDataException Invalid() => new("The file has a damaged meshopt stream.");

    private static byte[] Pack(uint[] indices, int stride)
    {
        var result = new byte[indices.Length * stride];
        for (var i = 0; i < indices.Length; i++)
            if (stride == 2) BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(i * 2), (ushort)indices[i]);
            else if (stride == 4) BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(i * 4), indices[i]);
            else throw Invalid();
        return result;
    }

    private static ReadOnlySpan<byte> Take(ref ReadOnlySpan<byte> data, int count)
    {
        if (count > data.Length) throw Invalid();
        var taken = data[..count];
        data = data[count..];
        return taken;
    }

    private static byte[] DecodeVertices(ReadOnlySpan<byte> source, int count, int stride)
    {
        if (stride > 256 || stride % 4 != 0 || source.IsEmpty || (source[0] & 0xf0) != 0xa0) throw Invalid();
        var version = source[0] & 15;
        if (version > 1) throw new NotSupportedException($"The file has a meshopt vertex stream of version {version}. Vultured reads versions 0 and 1.");
        // The first vertex and, in version 1, how each group of four bytes is predicted, are at the end.
        var channelBytes = version == 0 ? 0 : stride / 4;
        var tail = Math.Max(stride + channelBytes, version == 0 ? 32 : 24);
        if (source.Length < 1 + tail) throw Invalid();
        var last = source.Slice(source.Length - stride - channelBytes, stride).ToArray();
        var channels = source[(source.Length - channelBytes)..];
        var data = source[1..^tail];

        var result = new byte[count * stride];
        var blockSize = Math.Min(8192 / stride & ~15, 256);
        var planes = new byte[4 * 256];
        for (var start = 0; start < count; start += blockSize)
        {
            var size = Math.Min(blockSize, count - start);
            var aligned = (size + 15) & ~15;
            var control = Take(ref data, channelBytes);
            for (var group = 0; group < stride; group += 4)
            {
                for (var plane = 0; plane < 4; plane++)
                {
                    var bytes = planes.AsSpan(plane * 256, 256);
                    var kind = version == 0 ? -1 : control[group / 4] >> (plane * 2) & 3;
                    if (kind == 3) Take(ref data, size).CopyTo(bytes);
                    else if (kind == 2) bytes.Clear();
                    else DecodeBytes(ref data, bytes[..aligned], kind switch { -1 => [0, 2, 4, 8], 0 => [0, 1, 2, 4], _ => [1, 2, 4, 8] });
                }
                Integrate(planes, result.AsSpan(start * stride + group), size, stride, last.AsSpan(group, 4), version == 0 ? 0 : channels[group / 4]);
            }
        }
        if (!data.IsEmpty) throw Invalid();
        return result;
    }

    private static void DecodeBytes(ref ReadOnlySpan<byte> data, Span<byte> output, ReadOnlySpan<byte> widths)
    {
        var header = Take(ref data, (output.Length / 16 + 3) / 4);
        for (var group = 0; group < output.Length / 16; group++)
        {
            var values = output.Slice(group * 16, 16);
            int width = widths[header[group / 4] >> (group % 4 * 2) & 3];
            if (width == 0) values.Clear();
            else if (width == 8) Take(ref data, 16).CopyTo(values);
            else
            {
                // The highest value of the width says that the byte itself follows the group.
                var packed = Take(ref data, width * 2);
                var escape = (1 << width) - 1;
                for (var i = 0; i < 16; i++)
                {
                    var bit = i * width;
                    // Single bits go from the lowest up, wider values from the highest down.
                    var value = packed[bit / 8] >> (width == 1 ? bit % 8 : 8 - width - bit % 8) & escape;
                    values[i] = value == escape ? Take(ref data, 1)[0] : (byte)value;
                }
            }
        }
    }

    /// <summary>Adds up the differences of four byte planes. <paramref name="last"/> carries the last vertex on to the next block.</summary>
    private static void Integrate(byte[] planes, Span<byte> output, int count, int stride, Span<byte> last, int channel)
    {
        switch (channel & 3)
        {
            case 0:
                for (var i = 0; i < count; i++)
                    for (var plane = 0; plane < 4; plane++)
                    {
                        int value = planes[plane * 256 + i];
                        output[i * stride + plane] = last[plane] = (byte)((value >> 1 ^ -(value & 1)) + last[plane]);
                    }
                break;
            case 1:
                for (var i = 0; i < count; i++)
                {
                    for (var half = 0; half < 4; half += 2)
                    {
                        var value = planes[half * 256 + i] | planes[(half + 1) * 256 + i] << 8;
                        BinaryPrimitives.WriteUInt16LittleEndian(last[half..],
                            (ushort)((value >> 1 ^ -(value & 1)) + BinaryPrimitives.ReadUInt16LittleEndian(last[half..])));
                    }
                    last.CopyTo(output[(i * stride)..]);
                }
                break;
            case 2:
                for (var i = 0; i < count; i++)
                {
                    var value = planes[i] | (uint)planes[256 + i] << 8 | (uint)planes[512 + i] << 16 | (uint)planes[768 + i] << 24;
                    BinaryPrimitives.WriteUInt32LittleEndian(last,
                        BitOperations.RotateLeft(value, 32 - (channel >> 4)) ^ BinaryPrimitives.ReadUInt32LittleEndian(last));
                    last.CopyTo(output[(i * stride)..]);
                }
                break;
            default: throw Invalid();
        }
    }

    private static uint ReadVariable(ref ReadOnlySpan<byte> data)
    {
        uint result = 0;
        for (var shift = 0; shift < 35; shift += 7)
        {
            var part = Take(ref data, 1)[0];
            result |= (uint)(part & 127) << shift;
            if (part < 128) break;
        }
        return result;
    }

    private static uint ReadIndex(ref ReadOnlySpan<byte> data, uint last)
    {
        var value = ReadVariable(ref data);
        return last + (value >> 1 ^ (uint)-(int)(value & 1));
    }

    private static uint[] DecodeTriangles(ReadOnlySpan<byte> source, int count)
    {
        if (count % 3 != 0 || source.Length < 1 + count / 3 + 16 || (source[0] & 0xf0) != 0xe0) throw Invalid();
        var version = source[0] & 15;
        if (version > 1) throw new NotSupportedException($"The file has a meshopt index stream of version {version}. Vultured reads versions 0 and 1.");
        var codes = source.Slice(1, count / 3);
        var data = source[(1 + count / 3)..^16];
        var pairs = source[^16..];
        var fresh = version == 0 ? 15 : 13;

        var result = new uint[count];
        var edges = new (uint A, uint B)[16];
        var vertices = new uint[16];
        var (edge, vertex) = (0, 0);
        var (next, last) = (0u, 0u);
        for (var triangle = 0; triangle < codes.Length; triangle++)
        {
            int code = codes[triangle];
            uint a, b, c;
            if (code < 0xf0)
            {
                (a, b) = edges[edge - 1 - (code >> 4) & 15];
                var third = code & 15;
                if (third < fresh)
                {
                    c = third == 0 ? next++ : vertices[vertex - 1 - third & 15];
                    if (third == 0) PushVertex(c);
                }
                else
                {
                    c = last = third == 15 ? ReadIndex(ref data, last) : third == 13 ? last - 1 : last + 1;
                    PushVertex(c);
                }
                PushEdge(c, b);
                PushEdge(a, c);
            }
            else
            {
                int pair = code < 0xfe ? pairs[code & 15] : Take(ref data, 1)[0];
                var (second, third) = (pair >> 4, pair & 15);
                if (code >= 0xfe && pair == 0) next = 0;
                a = code == 0xff ? 0 : next++;
                b = second == 0 ? next++ : vertices[vertex - second & 15];
                c = third == 0 ? next++ : vertices[vertex - third & 15];
                var explicitly = code >= 0xfe;
                if (code == 0xff) a = last = ReadIndex(ref data, last);
                if (explicitly && second == 15) b = last = ReadIndex(ref data, last);
                if (explicitly && third == 15) c = last = ReadIndex(ref data, last);
                PushVertex(a);
                if (second == 0 || explicitly && second == 15) PushVertex(b);
                if (third == 0 || explicitly && third == 15) PushVertex(c);
                PushEdge(b, a);
                PushEdge(c, b);
                PushEdge(a, c);
            }
            (result[triangle * 3], result[triangle * 3 + 1], result[triangle * 3 + 2]) = (a, b, c);
        }
        if (!data.IsEmpty) throw Invalid();
        return result;

        void PushVertex(uint index) => vertices[vertex++ & 15] = index;
        void PushEdge(uint from, uint to) => edges[edge++ & 15] = (from, to);
    }

    private static uint[] DecodeSequence(ReadOnlySpan<byte> source, int count)
    {
        if (source.Length < 1 + count + 4 || (source[0] & 0xf0) != 0xd0) throw Invalid();
        if ((source[0] & 15) > 1) throw new NotSupportedException($"The file has a meshopt index stream of version {source[0] & 15}. Vultured reads versions 0 and 1.");
        var data = source[1..^4];
        var result = new uint[count];
        Span<uint> last = [0, 0];
        for (var i = 0; i < count; i++)
        {
            var value = ReadVariable(ref data);
            var line = (int)(value & 1);
            value >>= 1;
            result[i] = last[line] += value >> 1 ^ (uint)-(int)(value & 1);
        }
        if (!data.IsEmpty) throw Invalid();
        return result;
    }

    private static void Filter(byte[] data, int stride, string filter)
    {
        switch (filter)
        {
            case "NONE": return;
            case "OCTAHEDRAL" when stride is 4 or 8:
                for (var at = 0; at < data.Length; at += stride)
                {
                    var (x, y, z) = ((float)Signed(at, 0), (float)Signed(at, 1), (float)Signed(at, 2));
                    z -= MathF.Abs(x) + MathF.Abs(y);
                    var fold = MathF.Min(z, 0);
                    x += x >= 0 ? fold : -fold;
                    y += y >= 0 ? fold : -fold;
                    var scale = (stride == 4 ? 127 : 32767) / MathF.Sqrt(x * x + y * y + z * z);
                    Store(at, 0, Round(x * scale));
                    Store(at, 1, Round(y * scale));
                    Store(at, 2, Round(z * scale));
                }
                return;
            case "QUATERNION" when stride == 8:
                for (var at = 0; at < data.Length; at += 8)
                {
                    var packed = Signed(at, 3);
                    var scale = 0.70710678f / (packed | 3);
                    var (x, y, z) = (Signed(at, 0) * scale, Signed(at, 1) * scale, Signed(at, 2) * scale);
                    var w = MathF.Sqrt(MathF.Max(0, 1 - x * x - y * y - z * z));
                    // The largest component is left out, and the two low bits say which it is.
                    var largest = packed & 3;
                    Store(at, (largest + 1) & 3, Round(x * 32767));
                    Store(at, (largest + 2) & 3, Round(y * 32767));
                    Store(at, (largest + 3) & 3, Round(z * 32767));
                    Store(at, largest, Round(w * 32767));
                }
                return;
            case "EXPONENTIAL":
                for (var at = 0; at < data.Length; at += 4)
                {
                    var value = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
                    BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at), MathF.ScaleB(value << 8 >> 8, value >> 24));
                }
                return;
            case "COLOR" when stride is 4 or 8:
                var most = stride == 4 ? 255 : 65535;
                for (var at = 0; at < data.Length; at += stride)
                {
                    var (luma, orange, green) = (Signed(at, 0) & most, Signed(at, 1), Signed(at, 2));
                    var alpha = Signed(at, 3) & most;
                    // The highest bit of the alpha marks how many bits every channel has.
                    var range = (1 << 32 - BitOperations.LeadingZeroCount((uint)alpha)) - 1;
                    alpha = alpha << 1 & range | alpha & 1;
                    var scale = range == 0 ? 0 : most / (float)range;
                    Store(at, 0, (int)((luma + orange - green) * scale + .5f));
                    Store(at, 1, (int)((luma + green) * scale + .5f));
                    Store(at, 2, (int)((luma - orange - green) * scale + .5f));
                    Store(at, 3, (int)(alpha * scale + .5f));
                }
                return;
            default: throw new NotSupportedException($"The file has a meshopt stream with the unknown filter {filter} for {stride} bytes.");
        }

        int Signed(int at, int component) => stride == 4 ? (sbyte)data[at + component] : BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(at + component * 2));
        void Store(int at, int component, int value)
        {
            if (stride == 4) data[at + component] = (byte)value;
            else BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(at + component * 2), (short)value);
        }
        static int Round(float value) => (int)(value + (value >= 0 ? .5f : -.5f));
    }
}
