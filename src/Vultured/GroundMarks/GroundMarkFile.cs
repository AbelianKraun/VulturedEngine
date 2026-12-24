using System.IO.Compression;

namespace Vultured;

/// <summary>Ground marks as compressed bytes: depths in steps of half a millimetre and ages in seconds.</summary>
internal static class GroundMarkFile
{
    private const uint Magic = 0x314D4756; // VGM1
    private const float DepthStep = 0.0005f;
    private const int MaxTiles = 8192;

    public static byte[] Write(float texel, double time, IReadOnlyList<SurfaceMarks> kinds, IReadOnlyList<GroundMarkTile> tiles)
    {
        var bytes = new MemoryStream();
        using (var writer = new BinaryWriter(new DeflateStream(bytes, CompressionLevel.Fastest)))
        {
            writer.Write(Magic);
            writer.Write(texel);
            writer.Write(kinds.Count);
            foreach (var kind in kinds)
            {
                writer.Write(kind.Depth);
                writer.Write(kind.Rim);
                writer.Write(kind.Darkening);
                writer.Write(kind.Fill);
            }
            writer.Write(tiles.Count);
            foreach (var tile in tiles)
            {
                writer.Write(tile.X);
                writer.Write(tile.Z);
                writer.Write(tile.Height);
                foreach (var depth in tile.Depth) writer.Write((short)Math.Clamp(MathF.Round(depth / DepthStep), short.MinValue, short.MaxValue));
                for (var i = 0; i < GroundMarkTile.Samples; i++)
                    writer.Write(tile.Depth[i] == 0 ? (ushort)0 : (ushort)Math.Clamp(time - tile.Time[i], 0, ushort.MaxValue));
                writer.Write(tile.Kind);
            }
        }
        return bytes.ToArray();
    }

    /// <summary>The bytes, once they are known to be whole.</summary>
    /// <exception cref="InvalidDataException">The bytes are not ground marks.</exception>
    public static byte[] Checked(byte[] data)
    {
        Read(data, 0);
        return data;
    }

    /// <exception cref="InvalidDataException">The bytes are not ground marks.</exception>
    public static (float Texel, List<SurfaceMarks> Kinds, List<GroundMarkTile> Tiles) Read(ReadOnlySpan<byte> data, double time)
    {
        try
        {
            using var reader = new BinaryReader(new DeflateStream(new MemoryStream(data.ToArray()), CompressionMode.Decompress));
            if (reader.ReadUInt32() != Magic) throw new InvalidDataException("These are not ground marks.");
            var texel = reader.ReadSingle();
            var kinds = new List<SurfaceMarks>();
            var count = reader.ReadInt32();
            if (count is < 0 or > 256) throw new InvalidDataException("The ground marks are damaged.");
            for (var i = 0; i < count; i++)
            {
                var kind = new SurfaceMarks { Depth = reader.ReadSingle(), Rim = reader.ReadSingle(), Darkening = reader.ReadSingle(), Fill = reader.ReadSingle() };
                kind.Validate();
                kinds.Add(kind);
            }
            var tiles = new List<GroundMarkTile>();
            count = reader.ReadInt32();
            if (count is < 0 or > MaxTiles) throw new InvalidDataException("The ground marks are damaged.");
            for (; count > 0; count--)
            {
                var tile = new GroundMarkTile(reader.ReadInt32(), reader.ReadInt32()) { Height = reader.ReadSingle(), Filled = time };
                for (var i = 0; i < GroundMarkTile.Samples; i++) tile.Depth[i] = reader.ReadInt16() * DepthStep;
                for (var i = 0; i < GroundMarkTile.Samples; i++) tile.Time[i] = (float)(time - reader.ReadUInt16());
                reader.BaseStream.ReadExactly(tile.Kind);
                foreach (var kind in tile.Kind)
                    if (kind >= Math.Max(1, kinds.Count)) throw new InvalidDataException("The ground marks are damaged.");
                tiles.Add(tile);
            }
            return (texel, kinds, tiles);
        }
        catch (Exception error) when (error is IOException or ArgumentException)
        {
            throw new InvalidDataException("The ground marks are damaged.", error);
        }
    }
}
