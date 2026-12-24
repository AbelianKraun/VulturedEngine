using System.Buffers.Binary;
using System.IO.Compression;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>Decodes KTX2 files that hold Basis Universal textures, as KHR_texture_basisu allows: ETC1S with BasisLZ, and UASTC.</summary>
internal static class BasisTexture
{
    private const int MaxSide = 16384;
    private const int Etc1s = 163, UastcModel = 166;
    private const int SrgbTransfer = 2;

    private enum Packing { None = 0, BasisLz = 1, Zstandard = 2, Zlib = 3 }

    private readonly record struct Header(int Width, int Height, int Levels, Packing Packing, int Model, bool Srgb, int[] Channels, (long Offset, long Length) Global);

    /// <summary>Whether a KTX2 file says that its format is not one of Vulkan's, which leaves Basis Universal.</summary>
    public static bool Is(ReadOnlySpan<byte> file) =>
        file.Length >= 80 && CookedTexture.IsKtx2(file) && BinaryPrimitives.ReadInt32LittleEndian(file[12..]) == 0;

    /// <returns>The size and what the texture is packed with.</returns>
    public static (int Width, int Height, string Name) ReadInfo(ReadOnlySpan<byte> file)
    {
        var header = ReadHeader(file);
        return (header.Width, header.Height, header.Model == Etc1s ? "ETC1S" : "UASTC");
    }

    private static Header ReadHeader(ReadOnlySpan<byte> file)
    {
        if (!Is(file)) throw new InvalidDataException("Expected a Basis Universal KTX2 texture.");
        var (width, height) = (Int(file, 20), Int(file, 24));
        var levels = Math.Max(1, Int(file, 40));
        if (width is <= 0 or > MaxSide || height is <= 0 or > MaxSide || levels > 1 + int.Log2(Math.Max(width, height)) || file.Length < 80 + levels * 24)
            throw new InvalidDataException("The KTX2 texture has a damaged header.");
        if (Int(file, 28) > 1 || Int(file, 32) > 1 || Int(file, 36) != 1)
            throw new NotSupportedException("The KTX2 texture is an array, a cube map or a volume. Only plain 2D textures are read.");
        var packing = (Packing)Int(file, 44);
        if (!Enum.IsDefined(packing)) throw new NotSupportedException($"The KTX2 texture uses the unknown supercompression scheme {(int)packing}.");
        var descriptor = Slice(file, Int(file, 48), Int(file, 52));
        if (descriptor.Length < 44) throw new InvalidDataException("The KTX2 texture has a damaged format description.");
        int model = descriptor[12];
        if (model is not (Etc1s or UastcModel)) throw new NotSupportedException($"The KTX2 texture has the unknown color model {model}. Vultured reads ETC1S and UASTC.");
        if (model == Etc1s != (packing == Packing.BasisLz)) throw new InvalidDataException("The KTX2 texture has a damaged header.");
        var channels = new int[(descriptor.Length - 28) / 16];
        for (var i = 0; i < channels.Length; i++) channels[i] = descriptor[28 + i * 16 + 3] & 15;
        return new(width, height, levels, packing, model, descriptor[14] == SrgbTransfer, channels, (Long(file, 64), Long(file, 72)));
    }

    /// <summary>Decodes every mip level to RGBA8.</summary>
    public static CookedTexture.Data Decode(byte[] file)
    {
        var header = ReadHeader(file);
        var etc = header.Model == Etc1s ? new Etc1sDecoder(Slice(file, header.Global.Offset, header.Global.Length), header.Levels) : null;
        var levels = new byte[header.Levels][];
        for (var level = 0; level < levels.Length; level++)
        {
            var entry = 80 + level * 24;
            var data = Slice(file, Long(file, entry), Long(file, entry + 8));
            var (width, height) = (Math.Max(1, header.Width >> level), Math.Max(1, header.Height >> level));
            levels[level] = etc is not null ? etc.DecodeLevel(data, level, width, height, header.Channels)
                : DecodeUastc(Unpack(data, header.Packing, (width + 3 >> 2) * (height + 3 >> 2) * 16), width, height);
        }
        return new(header.Srgb ? Format.R8G8B8A8Srgb : Format.R8G8B8A8Unorm, header.Width, header.Height, levels);
    }

    private static byte[] Unpack(ReadOnlySpan<byte> data, Packing packing, int length)
    {
        var result = new byte[length];
        if (packing == Packing.None)
        {
            if (data.Length < length) throw new InvalidDataException("The KTX2 texture ends early.");
            data[..length].CopyTo(result);
            return result;
        }
        using var input = new MemoryStream(data.ToArray(), writable: false);
        using Stream unpacked = packing == Packing.Zstandard ? new ZstandardStream(input, CompressionMode.Decompress) : new ZLibStream(input, CompressionMode.Decompress);
        unpacked.ReadExactly(result);
        return result;
    }

    private static byte[] DecodeUastc(byte[] blocks, int width, int height)
    {
        var result = new byte[width * height * 4];
        var columns = width + 3 >> 2;
        Parallel.For(0, height + 3 >> 2, row =>
        {
            Span<byte> pixels = stackalloc byte[64];
            for (var column = 0; column < columns; column++)
            {
                Uastc.Decode(blocks.AsSpan((row * columns + column) * 16, 16), pixels);
                for (var y = 0; y < Math.Min(4, height - row * 4); y++)
                    pixels.Slice(y * 16, Math.Min(4, width - column * 4) * 4).CopyTo(result.AsSpan(((row * 4 + y) * width + column * 4) * 4));
            }
        });
        return result;
    }

    private static int Int(ReadOnlySpan<byte> file, int at) => BinaryPrimitives.ReadInt32LittleEndian(file[at..]);
    private static long Long(ReadOnlySpan<byte> file, int at) => BinaryPrimitives.ReadInt64LittleEndian(file[at..]);

    internal static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> file, long offset, long length) =>
        offset >= 0 && length >= 0 && offset <= file.Length && length <= file.Length - offset ? file.Slice((int)offset, (int)length)
            : throw new InvalidDataException("The KTX2 texture ends early.");
}
