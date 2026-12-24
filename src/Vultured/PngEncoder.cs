using System.Buffers.Binary;
using System.IO.Compression;

namespace Vultured;

/// <summary>Writes 8-bit RGBA PNG files. StbImageSharp, which Vultured uses to read images, cannot write.</summary>
public static class PngEncoder
{
    /// <param name="rgba">Tightly packed rows of R, G, B, A bytes, top row first.</param>
    public static void Save(string path, int width, int height, ReadOnlySpan<byte> rgba, CompressionLevel compression = CompressionLevel.Optimal)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var file = File.Create(path);
        Write(file, width, height, rgba, compression);
    }

    /// <summary>Writes an RGBA PNG to a stream owned by the caller.</summary>
    public static void Write(Stream file, int width, int height, ReadOnlySpan<byte> rgba, CompressionLevel compression = CompressionLevel.Optimal)
    {
        if (rgba.Length != width * height * 4)
            throw new ArgumentException($"Expected {width * height * 4} bytes for {width}x{height}, got {rgba.Length}.");

        var stride = width * 4;
        var raw = new byte[(stride + 1) * height]; // Each row starts with filter type 0 (none).
        for (var y = 0; y < height; y++) rgba.Slice(y * stride, stride).CopyTo(raw.AsSpan(y * (stride + 1) + 1));

        using var compressed = new MemoryStream();
        using (var deflate = new ZLibStream(compressed, compression, leaveOpen: true)) deflate.Write(raw);

        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = 8; // bit depth
        header[9] = 6; // colour type RGBA; compression, filter and interlace stay 0
        WriteChunk(file, "IHDR", header);
        WriteChunk(file, "IDAT", compressed.ToArray());
        WriteChunk(file, "IEND", []);
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(number, (uint)data.Length);
        stream.Write(number);
        var body = new byte[4 + data.Length];
        System.Text.Encoding.ASCII.GetBytes(type, body);
        data.CopyTo(body, 4);
        stream.Write(body);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc32(body));
        stream.Write(number);
    }

    private static uint Crc32(byte[] bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }
}
