using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>Ground marks as compressed bytes: depths in steps of half a millimetre and ages in seconds.</summary>
internal static class GroundMarkFile
{
    private const uint Magic = 0x314D4756; // VGM1
    private const float DepthStep = 0.0005f;
    private const int MaxTiles = 8192;
    // Position and height, then depth, age and kind of every sample.
    private const int Head = 3 * sizeof(int), TileBytes = Head + GroundMarkTile.Samples * (sizeof(short) + sizeof(ushort) + 1);

    /// <summary>What a file holds. The times of the tiles count from the save, so they are negative.</summary>
    internal sealed record Contents(float Texel, List<GroundKind> Kinds, List<GroundMarkTile> Tiles);



    public static byte[] Write(float texel, double time, IReadOnlyList<GroundKind> kinds, IReadOnlyList<GroundMarkTile> tiles)
    {
        var file = new MemoryStream();
        using (var writer = new BinaryWriter(new DeflateStream(file, CompressionLevel.Fastest)))
        {
            writer.Write(Magic);
            writer.Write(texel);
            writer.Write(kinds.Count);
            foreach (var (kind, weather) in kinds)
            {
                writer.Write(weather);
                writer.Write(kind.Depth);
                writer.Write(kind.Rim);
                writer.Write(kind.Darkening);
                writer.Write(kind.Fill);
            }
            writer.Write(tiles.Count);
            var bytes = new byte[TileBytes];
            var parts = new TileParts(bytes);
            foreach (var tile in tiles)
            {
                (parts.Place[0], parts.Place[1], parts.Place[2]) = (tile.X, tile.Z, BitConverter.SingleToInt32Bits(tile.Height));
                for (var i = 0; i < GroundMarkTile.Samples; i++)
                {
                    var depth = tile.Depth[i];
                    parts.Depths[i] = (short)Math.Clamp(MathF.Round(depth / DepthStep), short.MinValue, short.MaxValue);
                    parts.Ages[i] = depth == 0 ? (ushort)0 : (ushort)Math.Clamp((float)time - tile.Time[i], 0, ushort.MaxValue);
                }
                tile.Kind.CopyTo(parts.Kinds);
                writer.Write(bytes);
            }
        }
        return file.ToArray();
    }

    /// <summary>The parts of a tile in its bytes.</summary>
    private readonly ref struct TileParts(Span<byte> bytes)
    {
        public readonly Span<int> Place = MemoryMarshal.Cast<byte, int>(bytes[..Head]);
        public readonly Span<short> Depths = MemoryMarshal.Cast<byte, short>(bytes.Slice(Head, GroundMarkTile.Samples * sizeof(short)));
        public readonly Span<ushort> Ages = MemoryMarshal.Cast<byte, ushort>(bytes.Slice(Head + GroundMarkTile.Samples * sizeof(short), GroundMarkTile.Samples * sizeof(ushort)));
        public readonly Span<byte> Kinds = bytes[^GroundMarkTile.Samples..];
    }

    /// <exception cref="InvalidDataException">The bytes are not ground marks.</exception>
    public static Contents Read(ReadOnlySpan<byte> data)
    {
        try
        {
            using var reader = new BinaryReader(new DeflateStream(new MemoryStream(data.ToArray()), CompressionMode.Decompress));
            if (reader.ReadUInt32() != Magic) throw new InvalidDataException("These are not ground marks.");
            var texel = reader.ReadSingle();
            var kinds = new List<GroundKind>();
            var count = reader.ReadInt32();
            if (count is < 0 or > 256) throw new InvalidDataException("The ground marks are damaged.");
            for (var i = 0; i < count; i++)
            {
                var weather = reader.ReadBoolean();
                var kind = new SurfaceMarks { Depth = reader.ReadSingle(), Rim = reader.ReadSingle(), Darkening = reader.ReadSingle(), Fill = reader.ReadSingle() };
                kind.Validate();
                kinds.Add(new(kind, weather));
            }
            var tiles = new List<GroundMarkTile>();
            count = reader.ReadInt32();
            if (count is < 0 or > MaxTiles) throw new InvalidDataException("The ground marks are damaged.");
            var bytes = new byte[TileBytes];
            var parts = new TileParts(bytes);
            for (; count > 0; count--)
            {
                reader.BaseStream.ReadExactly(bytes);
                var tile = new GroundMarkTile(parts.Place[0], parts.Place[1]) { Height = BitConverter.Int32BitsToSingle(parts.Place[2]) };
                for (var i = 0; i < GroundMarkTile.Samples; i++) (tile.Depth[i], tile.Time[i]) = (parts.Depths[i] * DepthStep, -parts.Ages[i]);
                if (parts.Kinds.IndexOfAnyExceptInRange((byte)0, (byte)Math.Max(0, kinds.Count - 1)) >= 0) throw new InvalidDataException("The ground marks are damaged.");
                parts.Kinds.CopyTo(tile.Kind);
                tiles.Add(tile);
            }
            return new(texel, kinds, tiles);
        }
        catch (Exception error) when (error is IOException or ArgumentException)
        {
            throw new InvalidDataException("The ground marks are damaged.", error);
        }
    }
}
