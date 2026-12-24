using System.Buffers.Binary;
using System.IO.Compression;

namespace Vultured;

/// <summary>Writes 8-bit RGBA and 16-bit grey PNG files. StbImageSharp, which Vultured uses to read images, cannot write.</summary>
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

        Write(file, width, height, bitDepth: 8, colourType: 6, raw, compression);
    }

    /// <summary>Writes a 16-bit grey PNG, the form most terrain tools exchange heightmaps in.</summary>
    /// <param name="grey">Rows of samples, top row first.</param>
    public static void WriteGrey16(Stream file, int width, int height, ReadOnlySpan<ushort> grey, CompressionLevel compression = CompressionLevel.Optimal)
    {
        if (grey.Length != width * height) throw new ArgumentException($"Expected {width * height} samples for {width}x{height}, got {grey.Length}.");
        var stride = width * 2;
        var raw = new byte[(stride + 1) * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            BinaryPrimitives.WriteUInt16BigEndian(raw.AsSpan(y * (stride + 1) + 1 + x * 2), grey[y * width + x]);
        Write(file, width, height, bitDepth: 16, colourType: 0, raw, compression);
    }

    private static void Write(Stream file, int width, int height, byte bitDepth, byte colourType, byte[] rows, CompressionLevel compression)
    {
        using var compressed = new MemoryStream();
        using (var deflate = new ZLibStream(compressed, compression, leaveOpen: true)) deflate.Write(rows);

        file.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)height);
        header[8] = bitDepth;
        header[9] = colourType; // Compression, filter and interlace stay 0.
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
