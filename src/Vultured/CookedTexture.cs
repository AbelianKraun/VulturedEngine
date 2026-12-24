using System.Buffers.Binary;
using System.Numerics;
using System.Text;
#if VULTURED_BROWSER
using Format = Vultured.KtxFormat;
#else
using Silk.NET.Vulkan;
#endif
using StbImageSharp;

namespace Vultured;

public enum TextureFilter
{
    /// <summary>Blends neighbouring texels and mip levels.</summary>
    Linear,
    /// <summary>Shows the nearest texel as it is, for pixel art.</summary>
    Point,
}

/// <summary>What a texture shows outside 0..1.</summary>
public enum TextureWrap
{
    Repeat,
    /// <summary>The edge texels.</summary>
    Clamp,
    /// <summary>The image again, mirrored every other time.</summary>
    Mirror,
}

/// <summary>How a texture is sampled, from its import settings or from the script that creates or loads it.</summary>
/// <param name="Mipmaps">Smaller copies for distant surfaces. Without them a minified texture shows its full-size texels.</param>
public sealed record TextureSampling(TextureFilter Filter = TextureFilter.Linear, TextureWrap Wrap = TextureWrap.Repeat, bool Mipmaps = true)
{
    public static TextureSampling Default { get; } = new();

    /// <summary>Hard-edged texels at every size, clamped at the borders.</summary>
    public static TextureSampling PixelArt { get; } = new(TextureFilter.Point, TextureWrap.Clamp, Mipmaps: false);
}

/// <summary>Native, non-supercompressed KTX2 2D textures. Reading also takes the formats of source files: Basis Universal KTX2, WebP and what StbImageSharp decodes.</summary>
internal static class CookedTexture
{
    private static ReadOnlySpan<byte> Identifier => [0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Key of the KTX2 metadata that holds a filter and wrap mode other than the defaults, as "Point Clamp".</summary>
    private static ReadOnlySpan<byte> SamplingKey => "VulturedSampling\0"u8;

    /// <summary>Key of the KTX2 metadata that holds the texture's named regions, as <see cref="SpriteSheet.Write"/> writes them.</summary>
    private static ReadOnlySpan<byte> SpritesKey => "VulturedSprites\0"u8;

    /// <summary>Key of the KTX2 metadata that holds streaming settings other than the defaults (see <see cref="TextureStreamingSettings.Write"/>).</summary>
    private static ReadOnlySpan<byte> StreamingKey => "VulturedStreaming\0"u8;

    private const int MaxMetadata = 1 << 24;

    /// <summary>A KTX2 file without its pixels: what it holds and where each level is, counted from the start of the file.</summary>
    internal sealed record Layout(Format Format, int Width, int Height, (long Offset, int Length)[] Levels,
        TextureSampling Sampling, SpriteSheet? Sprites, TextureStreamingSettings Streaming)
    {
        /// <summary>The texture with only <paramref name="levels"/> read, in their places.</summary>
        public Data With(byte[][] levels) => new(Format, Width, Height, levels) { Sampling = Sampling, Sprites = Sprites, Streaming = Streaming };
    }

    internal sealed record Data(Format Format, int Width, int Height, byte[][] Levels)
    {
        /// <summary>Its <see cref="TextureSampling.Mipmaps"/> says whether <see cref="Levels"/> is more than the base level.</summary>
        public TextureSampling Sampling { get; init; } = TextureSampling.Default;

        /// <summary>The named regions, and the imported size when the texture was reduced. Null for a plain image.</summary>
        public SpriteSheet? Sprites { get; init; }

        public TextureStreamingSettings Streaming { get; init; } = TextureStreamingSettings.Default;

        /// <summary>The texture sampled as <paramref name="sampling"/> says, which drops its mip levels or makes the missing ones.</summary>
        public Data WithSampling(TextureSampling sampling)
        {
            var data = this with { Sampling = sampling };
            if (!sampling.Mipmaps) return data with { Levels = Levels[..1] };
            if (Levels.Length > 1 || Math.Max(Width, Height) == 1) return data;
            return data with
            {
                Format = IsSrgb ? Format.R8G8B8A8Srgb : Format.R8G8B8A8Unorm,
                Levels = MipChain(DecodeLevel(0), Width, Height, IsSrgb, sampling),
            };
        }

        public bool IsCompressed => BlockSize(Format) != 4;
        public bool IsSrgb => Format is Format.R8G8B8A8Srgb or Format.BC1RgbSrgbBlock or Format.BC1RgbaSrgbBlock
            or Format.BC3SrgbBlock or Format.BC7SrgbBlock;
        public Data WithColorSpace(bool srgb) => this with { Format = (Format, srgb) switch
        {
            (Format.R8G8B8A8Srgb or Format.R8G8B8A8Unorm, true) => Format.R8G8B8A8Srgb,
            (Format.R8G8B8A8Srgb or Format.R8G8B8A8Unorm, false) => Format.R8G8B8A8Unorm,
            (Format.BC7SrgbBlock or Format.BC7UnormBlock, true) => Format.BC7SrgbBlock,
            (Format.BC7SrgbBlock or Format.BC7UnormBlock, false) => Format.BC7UnormBlock,
            (Format.BC3SrgbBlock or Format.BC3UnormBlock, true) => Format.BC3SrgbBlock,
            (Format.BC3SrgbBlock or Format.BC3UnormBlock, false) => Format.BC3UnormBlock,
            (Format.BC1RgbSrgbBlock or Format.BC1RgbUnormBlock, true) => Format.BC1RgbSrgbBlock,
            (Format.BC1RgbSrgbBlock or Format.BC1RgbUnormBlock, false) => Format.BC1RgbUnormBlock,
            (Format.BC1RgbaSrgbBlock or Format.BC1RgbaUnormBlock, true) => Format.BC1RgbaSrgbBlock,
            (Format.BC1RgbaSrgbBlock or Format.BC1RgbaUnormBlock, false) => Format.BC1RgbaUnormBlock,
            _ => Format,
        }};
        public ImageResult DecodeBase() => new()
        {
            Width = Width, Height = Height, Data = DecodeLevel(0), Comp = ColorComponents.RedGreenBlueAlpha,
        };
        public byte[] DecodeLevel(int level, bool reconstructNormal = true) => IsCompressed
            ? DecodeBlocks(Levels[level], Dimension(Width, level), Dimension(Height, level), Format, reconstructNormal)
            : Levels[level];
    }

    public static bool IsKtx2(ReadOnlySpan<byte> bytes) => bytes.StartsWith(Identifier);

    public static void Write(Stream stream, ImageResult image, bool srgb, bool normal, bool lossless = false,
        Bc7Quality quality = Bc7Quality.Balanced, TextureSampling? sampling = null, SpriteSheet? sprites = null,
        TextureStreamingSettings? streaming = null)
    {
        // BC5 stores positive-Z, opaque tangent normals in two channels.
        for (int i = 3; normal && !lossless && i < image.Data.Length; i += 4)
            lossless = image.Data[i] != 255 || image.Data[i - 1] < 128;
        var format = lossless ? (srgb ? Format.R8G8B8A8Srgb : Format.R8G8B8A8Unorm)
            : normal ? Format.BC5UnormBlock : srgb ? Format.BC7SrgbBlock : Format.BC7UnormBlock;
        Write(stream, image, format, quality, sampling, sprites, streaming);
    }

    internal static void Write(Stream stream, ImageResult image, Format format, Bc7Quality quality = Bc7Quality.Balanced,
        TextureSampling? sampling = null, SpriteSheet? sprites = null, TextureStreamingSettings? streaming = null)
    {
        int blockSize = BlockSize(format);
        bool rgba = blockSize == 4;
        bool srgb = new Data(format, image.Width, image.Height, []).IsSrgb;
        if (image.Width <= 0 || image.Height <= 0 || (long)image.Width * image.Height * 4 != image.Data.Length)
            throw new ArgumentException("Expected a complete RGBA8 image.", nameof(image));
        if (!Enum.IsDefined(quality)) throw new ArgumentOutOfRangeException(nameof(quality));
        sampling ??= TextureSampling.Default;
        var levels = MipChain(image.Data, image.Width, image.Height, srgb, sampling);
        if (!rgba)
            for (int level = 0; level < levels.Length; level++)
                levels[level] = EncodeBlocks(levels[level], Dimension(image.Width, level), Dimension(image.Height, level), format, blockSize, quality);
        WriteLevels(stream, new Data(format, image.Width, image.Height, levels)
        {
            Sampling = sampling, Sprites = sprites, Streaming = streaming ?? TextureStreamingSettings.Default,
        });
    }

    private static byte[][] MipChain(byte[] source, int width, int height, bool srgb, TextureSampling sampling)
    {
        var levels = new byte[sampling.Mipmaps ? 1 + BitOperations.Log2((uint)Math.Max(width, height)) : 1][];
        levels[0] = source;
        for (int level = 1; level < levels.Length; level++)
            levels[level] = Downsample(levels[level - 1], Dimension(width, level - 1), Dimension(height, level - 1), srgb);
        return levels;
    }

    /// <summary>The same texture sampled another way (see <see cref="Data.WithSampling"/>).</summary>
    public static byte[] Resample(byte[] ktx, TextureSampling sampling)
    {
        using var output = new MemoryStream();
        WriteLevels(output, ReadData(new MemoryStream(ktx, writable: false)).WithSampling(sampling));
        return output.ToArray();
    }

    /// <summary>The same texture with other streaming settings.</summary>
    public static byte[] WithStreaming(byte[] ktx, TextureStreamingSettings streaming)
    {
        using var output = new MemoryStream();
        WriteLevels(output, ReadData(new MemoryStream(ktx, writable: false)) with { Streaming = streaming });
        return output.ToArray();
    }

    /// <summary>
    /// The texture with its largest mip levels dropped until neither side exceeds <paramref name="maxColor"/> for an sRGB
    /// texture or <paramref name="maxData"/> for a linear one: the smaller levels are already in the file, so this costs no
    /// resampling. A texture already within the size is returned as it is, and so is one without mip levels unless
    /// <paramref name="resample"/> is set.
    /// </summary>
    public static byte[] Limit(byte[] ktx, int maxColor, int maxData, bool resample = false)
    {
        using var input = new MemoryStream(ktx, writable: false);
        var data = ReadData(input, out _);
        if (data is null) return ktx;
        // A sprite keeps its size in the world when its image shrinks.
        data = data with { Sprites = data.Sprites ?? new SpriteSheet(data.Width, data.Height, []) };
        var maxSize = data.IsSrgb ? maxColor : maxData;
        var skip = 0;
        while (skip + 1 < data.Levels.Length && Math.Max(Dimension(data.Width, skip), Dimension(data.Height, skip)) > maxSize) skip++;
        using var output = new MemoryStream();
        if (resample && data.Levels.Length == 1 && Math.Max(data.Width, data.Height) > maxSize)
        {
            var (pixels, width, height) = (data.DecodeLevel(0), data.Width, data.Height);
            while (Math.Max(width, height) > maxSize)
            {
                pixels = Downsample(pixels, width, height, data.IsSrgb);
                (width, height) = (Dimension(width, 1), Dimension(height, 1));
            }
            Write(output, new ImageResult { Width = width, Height = height, Data = pixels, Comp = ColorComponents.RedGreenBlueAlpha },
                data.IsSrgb, data.Format == Format.BC5UnormBlock, lossless: !data.IsCompressed, sampling: data.Sampling, sprites: data.Sprites, streaming: data.Streaming);
            return output.ToArray();
        }
        if (skip == 0) return ktx;
        WriteLevels(output, data with { Width = Dimension(data.Width, skip), Height = Dimension(data.Height, skip), Levels = data.Levels[skip..] });
        return output.ToArray();
    }

    private static void WriteLevels(Stream stream, Data texture)
    {
        var (format, levels) = (texture.Format, texture.Levels);
        int blockSize = BlockSize(format);
        bool rgba = blockSize == 4;
        bool srgb = texture.IsSrgb;
        int dfdModel = format switch
        {
            Format.BC1RgbUnormBlock or Format.BC1RgbSrgbBlock => 128,
            Format.BC5UnormBlock => 132,
            Format.BC7UnormBlock or Format.BC7SrgbBlock => 134,
            Format.BC1RgbaUnormBlock or Format.BC1RgbaSrgbBlock => 128,
            Format.BC3UnormBlock or Format.BC3SrgbBlock => 130,
            Format.R8G8B8A8Unorm or Format.R8G8B8A8Srgb => 1,
            _ => throw new ArgumentException($"Unsupported KTX2 encoder format {format}.", nameof(format)),
        };
        (int Offset, int Bits, int Channel)[] samples = dfdModel switch
        {
            1 => [(0, 8, 0), (8, 8, 1), (16, 8, 2), (24, 8, srgb ? 31 : 15)],
            128 => [(0, 64, 0)],
            132 => [(0, 64, 0), (64, 64, 1)],
            _ => [(0, 128, 0)],
        };

        int count = levels.Length;
        int dfdOffset = 80 + count * 24;
        int dfdLength = 28 + samples.Length * 16;
        var sampling = texture.Sampling with { Mipmaps = true };
        // Entries go in the order of their keys, as KTX2 asks.
        var entries = new List<byte[]>();
        if (sampling != TextureSampling.Default)
            entries.Add([.. SamplingKey, .. Encoding.ASCII.GetBytes($"{sampling.Filter} {sampling.Wrap}\0")]);
        if (texture.Sprites is { } sprites) entries.Add([.. SpritesKey, .. sprites.Write()]);
        if (texture.Streaming != TextureStreamingSettings.Default) entries.Add([.. StreamingKey, .. Encoding.ASCII.GetBytes($"{texture.Streaming.Write()}\0")]);
        int metadataOffset = dfdOffset + dfdLength;
        int metadataLength = entries.Sum(entry => Align(4 + entry.Length, 4));
        if (metadataLength > MaxMetadata) throw new ArgumentException("The texture has too many named regions.");
        int dataOffset = Align(metadataOffset + metadataLength, blockSize);
        var offsets = new long[count];
        var lengths = new int[count];
        // KTX2 stores the smallest levels first, with the index in base-to-smallest order.
        long next = dataOffset;
        for (int level = count - 1; level >= 0; level--)
        {
            offsets[level] = next;
            lengths[level] = LevelLength(Dimension(texture.Width, level), Dimension(texture.Height, level), blockSize);
            next += lengths[level];
        }

        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Identifier);
        writer.Write((int)format);
        writer.Write(1); // typeSize
        writer.Write(texture.Width);
        writer.Write(texture.Height);
        writer.Write(0); // pixelDepth
        writer.Write(0); // layerCount
        writer.Write(1); // faceCount
        writer.Write(count);
        writer.Write(0); // supercompressionScheme
        writer.Write(dfdOffset);
        writer.Write(dfdLength);
        writer.Write(metadataLength == 0 ? 0 : metadataOffset);
        writer.Write(metadataLength);
        writer.Write(0L); // no supercompression global data
        writer.Write(0L);
        for (int level = 0; level < count; level++)
        {
            writer.Write(offsets[level]);
            writer.Write((long)lengths[level]);
            writer.Write((long)lengths[level]);
        }
        writer.Write(dfdLength);
        writer.Write(0); // Khronos vendor and basic descriptor type
        writer.Write((ushort)2);
        writer.Write((ushort)(dfdLength - 4));
        writer.Write((byte)dfdModel);
        writer.Write((byte)1); // BT.709 primaries
        writer.Write((byte)(srgb ? 2 : 1));
        writer.Write((byte)0); // straight alpha
        writer.Write(rgba ? 0 : 0x303);
        writer.Write((long)blockSize);
        foreach (var (offset, bits, channel) in samples)
        {
            writer.Write((ushort)offset);
            writer.Write((byte)(bits - 1));
            writer.Write((byte)channel);
            writer.Write(0); // sample positions
            writer.Write(0); // sample lower
            writer.Write(rgba ? 255u : uint.MaxValue);
        }
        foreach (var entry in entries)
        {
            writer.Write(entry.Length);
            writer.Write(entry);
            writer.Write(new byte[Align(4 + entry.Length, 4) - 4 - entry.Length]);
        }
        writer.Write(new byte[dataOffset - metadataOffset - metadataLength]);

        for (int level = count - 1; level >= 0; level--) writer.Write(levels[level]);
    }

    private static byte[] Downsample(byte[] source, int width, int height, bool srgb)
    {
        int w = Dimension(width, 1), h = Dimension(height, 1);
        var result = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int x0 = x * width / w, x1 = (x + 1) * width / w;
            int y0 = y * height / h, y1 = (y + 1) * height / h;
            Vector4 sum = Vector4.Zero;
            for (int sy = y0; sy < y1; sy++)
            for (int sx = x0; sx < x1; sx++)
            {
                int i = (sy * width + sx) * 4;
                sum += srgb
                    ? new Vector4(SrgbToLinear[source[i]], SrgbToLinear[source[i + 1]], SrgbToLinear[source[i + 2]], source[i + 3] / 255f)
                    : new Vector4(source[i], source[i + 1], source[i + 2], source[i + 3]) / 255f;
            }
            sum /= (x1 - x0) * (y1 - y0);
            for (int c = 0; c < 4; c++)
            {
                float value = sum[c];
                if (srgb && c != 3)
                    value = value <= 0.0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1 / 2.4f) - 0.055f;
                result[(y * w + x) * 4 + c] = (byte)MathF.Round(value * 255);
            }
        }
        return result;
    }

    private static readonly float[] SrgbToLinear = Enumerable.Range(0, 256).Select(i =>
    {
        float value = i / 255f;
        return value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
    }).ToArray();

    private static byte[] EncodeBlocks(byte[] pixels, int width, int height, Format format, int blockSize, Bc7Quality quality)
    {
        int columns = Blocks(width);
        var result = new byte[LevelLength(width, height, blockSize)];
        Parallel.For(0, Blocks(height), row =>
        {
            Span<byte> block = stackalloc byte[64];
            for (int column = 0; column < columns; column++)
            {
                for (int i = 0; i < 16; i++)
                {
                    int x = Math.Min(column * 4 + i % 4, width - 1);
                    int y = Math.Min(row * 4 + i / 4, height - 1);
                    pixels.AsSpan((y * width + x) * 4, 4).CopyTo(block[(i * 4)..]);
                }
                var output = result.AsSpan((row * columns + column) * blockSize, blockSize);
                if (format == Format.BC5UnormBlock)
                {
                    EncodeChannel(block, 0, output);
                    EncodeChannel(block, 1, output[8..]);
                }
                else if (blockSize == 8) EncodeColor(block, output);
                else Bc7.Encode(block, output, quality);
            }
        });
        return result;
    }

    public static ImageResult ReadImage(Stream stream)
    {
        long position = stream.CanSeek ? stream.Position : 0;
        if (ReadData(stream, out var prefix) is { } data) return data.DecodeBase();
        return ReadRaster(stream, position, prefix);
    }

    internal static ImageResult ReadRaster(Stream stream, long position, byte[] prefix)
    {
#if !VULTURED_BROWSER
        if (WebP.Is(prefix)) return WebP.Decode(ReadWhole(stream, position, prefix));
#endif
        if (stream.CanSeek)
        {
            stream.Position = position;
            return ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
        }
        using var raster = new MemoryStream();
        raster.Write(prefix);
        stream.CopyTo(raster);
        raster.Position = 0;
        return ImageResult.FromStream(raster, ColorComponents.RedGreenBlueAlpha);
    }

#if !VULTURED_BROWSER
    /// <summary>A file of which <paramref name="consumed"/> has been read from <paramref name="start"/> on.</summary>
    private static byte[] ReadWhole(Stream stream, long start, params ReadOnlySpan<byte> consumed)
    {
        using var whole = new MemoryStream();
        if (stream.CanSeek) stream.Position = start;
        else whole.Write(consumed);
        stream.CopyTo(whole);
        return whole.ToArray();
    }
#endif

    public static ImageResult Read(Stream stream) => ReadData(stream).DecodeBase();

    public static Data ReadData(Stream stream) => ReadData(stream, out _)
        ?? throw new InvalidDataException("Expected a KTX2 texture.");

    // A non-KTX stream is returned with its consumed header available for the raster decoder.
    internal static Data? ReadData(Stream stream, out byte[] prefix)
    {
        long start = stream.CanSeek ? stream.Position : 0;
        prefix = new byte[12];
        int read = stream.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false);
        if (!IsKtx2(prefix.AsSpan(0, read)))
        {
            if (read != prefix.Length) Array.Resize(ref prefix, read);
            return null;
        }
        Span<byte> header = stackalloc byte[68];
        stream.ReadExactly(header);
        var format = (Format)BinaryPrimitives.ReadInt32LittleEndian(header);
#if !VULTURED_BROWSER
        // Basis Universal has no Vulkan format of its own. Cooked files never hold it.
        if (format == Format.Undefined) return BasisTexture.Decode(ReadWhole(stream, start, [.. prefix, .. header]));
#endif
        var layout = ReadLayout(stream, start, header, out var position);
        var levels = new byte[layout.Levels.Length][];
        foreach (var level in FileOrder(layout.Levels))
        {
            var (offset, length) = layout.Levels[level];
            SkipTo(stream, start, position, offset);
            levels[level] = GC.AllocateUninitializedArray<byte>(length);
            stream.ReadExactly(levels[level]);
            position = offset + length;
        }
        return layout.With(levels);
    }

    /// <summary>
    /// What a KTX2 file at the position of a seekable stream holds, or null for any other file and for one the engine has to
    /// convert. The stream is left anywhere.
    /// </summary>
    internal static Layout? ReadLayout(Stream stream)
    {
        var start = stream.Position;
        Span<byte> header = stackalloc byte[80];
        if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length || !IsKtx2(header)
            || BinaryPrimitives.ReadInt32LittleEndian(header[12..]) == 0) return null;
        return ReadLayout(stream, start, header[12..], out _);
    }

    private static int[] FileOrder((long Offset, int Length)[] levels)
    {
        var order = new int[levels.Length];
        for (var level = 0; level < order.Length; level++) order[level] = level;
        Array.Sort(order, (a, b) => levels[a].Offset.CompareTo(levels[b].Offset));
        return order;
    }

    private static void SkipTo(Stream stream, long start, long position, long offset)
    {
        if (stream.CanSeek)
        {
            stream.Position = start + offset;
            return;
        }
        var skip = new byte[4096];
        for (long gap = offset - position; gap > 0;)
        {
            int bytes = (int)Math.Min(skip.Length, gap);
            stream.ReadExactly(skip, 0, bytes);
            gap -= bytes;
        }
    }

    /// <summary>Reads what follows <paramref name="header"/> up to the pixels, which leaves the stream at <paramref name="position"/>.</summary>
    private static Layout ReadLayout(Stream stream, long start, ReadOnlySpan<byte> header, out long position)
    {
        var format = (Format)BinaryPrimitives.ReadInt32LittleEndian(header);
        int width = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
        int height = BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
        int count = BinaryPrimitives.ReadInt32LittleEndian(header[28..]);
        int blockSize = BlockSize(format);
        if (width is <= 0 or > 16384 || height is <= 0 or > 16384 || count < 0
            || count > 1 + BitOperations.Log2((uint)Math.Max(width, height))
            || (count == 0 && blockSize != 4)
            || BinaryPrimitives.ReadInt32LittleEndian(header[4..]) != 1
            || BinaryPrimitives.ReadUInt64LittleEndian(header[16..]) != 0
            || BinaryPrimitives.ReadInt32LittleEndian(header[24..]) != 1
            || BinaryPrimitives.ReadInt32LittleEndian(header[32..]) != 0)
            throw new InvalidDataException("Expected a non-supercompressed 2D KTX2 texture.");
        count = Math.Max(1, count);

        Span<byte> entry = stackalloc byte[24];
        var levels = new (long Offset, int Length)[count];
        position = 80 + count * 24;
        long available = stream.CanSeek ? stream.Length - start : long.MaxValue;
        for (int level = 0; level < count; level++)
        {
            stream.ReadExactly(entry);
            long offset = BinaryPrimitives.ReadInt64LittleEndian(entry);
            long length = BinaryPrimitives.ReadInt64LittleEndian(entry[8..]);
            int expected = LevelLength(Dimension(width, level), Dimension(height, level), blockSize);
            if (offset < position || offset % blockSize != 0 || length != expected
                || offset > available - length || offset > int.MaxValue
                || BinaryPrimitives.ReadInt64LittleEndian(entry[16..]) != length)
                throw new InvalidDataException($"Invalid KTX2 level {level}.");
            levels[level] = (offset, expected);
        }
        long end = position;
        foreach (var level in FileOrder(levels))
        {
            if (levels[level].Offset < end) throw new InvalidDataException("Overlapping KTX2 levels.");
            end = levels[level].Offset + levels[level].Length;
        }

        var sampling = TextureSampling.Default;
        SpriteSheet? sprites = null;
        var streaming = TextureStreamingSettings.Default;
        long metadataOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[44..]);
        int metadataLength = BinaryPrimitives.ReadInt32LittleEndian(header[48..]);
        if (metadataLength is > 0 and <= MaxMetadata && metadataOffset >= position && metadataOffset + metadataLength <= levels.Min(level => level.Offset))
        {
            SkipTo(stream, start, position, metadataOffset);
            var metadata = new byte[metadataLength];
            stream.ReadExactly(metadata);
            position = metadataOffset + metadataLength;
            (sampling, sprites, streaming) = ReadMetadata(metadata);
        }
        return new Layout(format, width, height, levels, sampling with { Mipmaps = count > 1 || Math.Max(width, height) == 1 }, sprites, streaming);
    }

    // KTX2 key/value data: entries of a length, a null-terminated key and a value, padded to four bytes.
    private static (TextureSampling Sampling, SpriteSheet? Sprites, TextureStreamingSettings Streaming) ReadMetadata(ReadOnlySpan<byte> metadata)
    {
        var sampling = TextureSampling.Default;
        SpriteSheet? sprites = null;
        var streaming = TextureStreamingSettings.Default;
        while (metadata.Length >= 4)
        {
            int length = BinaryPrimitives.ReadInt32LittleEndian(metadata);
            if (length < 0 || length > metadata.Length - 4) break;
            var entry = metadata.Slice(4, length);
            if (entry.StartsWith(SamplingKey)
                && Encoding.ASCII.GetString(entry[SamplingKey.Length..].TrimEnd((byte)0)).Split(' ') is [var filter, var wrap]
                && Enum.TryParse<TextureFilter>(filter, out var parsedFilter) && Enum.TryParse<TextureWrap>(wrap, out var parsedWrap))
                sampling = new(parsedFilter, parsedWrap);
            else if (entry.StartsWith(SpritesKey)) sprites = SpriteSheet.Read(entry[SpritesKey.Length..]);
            else if (entry.StartsWith(StreamingKey)) streaming = TextureStreamingSettings.Read(Encoding.ASCII.GetString(entry[StreamingKey.Length..].TrimEnd((byte)0)));
            metadata = metadata[Math.Min(metadata.Length, Align(4 + length, 4))..];
        }
        return (sampling, sprites, streaming);
    }

    private static byte[] DecodeBlocks(byte[] source, int width, int height, Format format, bool reconstructNormal)
    {
        int blockSize = BlockSize(format);
        var rgba = new byte[checked(width * height * 4)];
        Parallel.For(0, Blocks(height), row =>
        {
            Span<byte> block = stackalloc byte[64];
            int y = row * 4;
            int columns = Blocks(width);
            for (int x = 0; x < width; x += 4)
            {
                var encoded = source.AsSpan((row * columns + x / 4) * blockSize, blockSize);
                switch (format)
                {
                    case Format.BC7UnormBlock:
                    case Format.BC7SrgbBlock:
                        Bc7.Decode(encoded, block);
                        break;
                    case Format.BC5UnormBlock:
                        DecodeChannel(encoded, block, 0);
                        DecodeChannel(encoded[8..], block, 1);
                        for (int i = 0; i < 64; i += 4)
                        {
                            float nx = block[i] / 127.5f - 1;
                            float ny = block[i + 1] / 127.5f - 1;
                            block[i + 2] = reconstructNormal
                                ? (byte)MathF.Round(127.5f * (1 + MathF.Sqrt(MathF.Max(0, 1 - nx * nx - ny * ny))))
                                : (byte)0;
                            block[i + 3] = 255;
                        }
                        break;
                    default:
                        bool bc3 = blockSize == 16;
                        bool bc1Alpha = format is Format.BC1RgbaUnormBlock or Format.BC1RgbaSrgbBlock;
                        DecodeColor(encoded[(blockSize - 8)..], block, bc3, bc1Alpha);
                        if (bc3) DecodeChannel(encoded, block, 3);
                        break;
                }
                for (int line = 0; line < Math.Min(4, height - y); line++)
                    block.Slice(line * 16, Math.Min(4, width - x) * 4).CopyTo(rgba.AsSpan(((y + line) * width + x) * 4));
            }
        });
        return rgba;
    }

    private static int BlockSize(Format format) => format switch
    {
        Format.R8G8B8A8Unorm or Format.R8G8B8A8Srgb => 4,
        Format.BC1RgbUnormBlock or Format.BC1RgbSrgbBlock or Format.BC1RgbaUnormBlock or Format.BC1RgbaSrgbBlock => 8,
        Format.BC3UnormBlock or Format.BC3SrgbBlock or Format.BC5UnormBlock or Format.BC7UnormBlock or Format.BC7SrgbBlock => 16,
        _ => throw new InvalidDataException($"Unsupported KTX2 format {format}."),
    };

    internal static int Dimension(int size, int level) => Math.Max(1, size >> level);
    private static int Blocks(int size) => (size + 3) / 4;
    private static int Align(int size, int align) => (size + align - 1) & -align;
    private static int LevelLength(int width, int height, int size) =>
        size == 4 ? checked(width * height * 4) : checked(Blocks(width) * Blocks(height) * size);

    private static ushort Rgb565(int r, int g, int b) => (ushort)((r * 31 / 255 << 11) | (g * 63 / 255 << 5) | b * 31 / 255);

    private static void ColorPalette(ushort high, ushort low, Span<int> palette)
    {
        Set(high, palette);
        Set(low, palette[3..]);
        for (var c = 0; c < 3; c++)
        {
            palette[6 + c] = (2 * palette[c] + palette[3 + c]) / 3;
            palette[9 + c] = (palette[c] + 2 * palette[3 + c]) / 3;
        }
        static void Set(ushort color, Span<int> rgb)
        {
            var r = color >> 11;
            var g = color >> 5 & 63;
            var b = color & 31;
            rgb[0] = r << 3 | r >> 2;
            rgb[1] = g << 2 | g >> 4;
            rgb[2] = b << 3 | b >> 2;
        }
    }

    private static void EncodeColor(ReadOnlySpan<byte> block, Span<byte> output)
    {
        var high = 0;
        var low = 0;
        for (var i = 4; i < 64; i += 4)
        {
            if (Luminance(block[i..]) > Luminance(block[high..])) high = i;
            if (Luminance(block[i..]) < Luminance(block[low..])) low = i;
        }
        ushort a = Rgb565(block[high], block[high + 1], block[high + 2]);
        ushort b = Rgb565(block[low], block[low + 1], block[low + 2]);
        if (a < b) (a, b) = (b, a);
        if (a == b)
        {
            if (a == ushort.MaxValue) b--;
            else a++;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(output, a);
        BinaryPrimitives.WriteUInt16LittleEndian(output[2..], b);
        Span<int> palette = stackalloc int[12];
        ColorPalette(a, b, palette);
        uint indices = 0;
        for (var i = 0; i < 16; i++)
        {
            var best = 0;
            var distance = int.MaxValue;
            for (var j = 0; j < 4; j++)
            {
                var r = block[i * 4] - palette[j * 3];
                var g = block[i * 4 + 1] - palette[j * 3 + 1];
                var blue = block[i * 4 + 2] - palette[j * 3 + 2];
                var error = r * r + g * g + blue * blue;
                if (error < distance) (best, distance) = (j, error);
            }
            indices |= (uint)best << (2 * i);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(output[4..], indices);

        static int Luminance(ReadOnlySpan<byte> rgb) => 3 * rgb[0] + 6 * rgb[1] + rgb[2];
    }

    private static void DecodeColor(ReadOnlySpan<byte> input, Span<byte> block, bool forceFourColors, bool punchThrough)
    {
        Span<int> palette = stackalloc int[12];
        ushort a = BinaryPrimitives.ReadUInt16LittleEndian(input);
        ushort b = BinaryPrimitives.ReadUInt16LittleEndian(input[2..]);
        ColorPalette(a, b, palette);
        bool threeColors = !forceFourColors && a <= b;
        if (threeColors)
            for (int c = 0; c < 3; c++)
            {
                palette[6 + c] = (palette[c] + palette[3 + c]) / 2;
                palette[9 + c] = 0;
            }
        var indices = BinaryPrimitives.ReadUInt32LittleEndian(input[4..]);
        for (var i = 0; i < 16; i++, indices >>= 2)
        {
            var index = (int)(indices & 3) * 3;
            for (var c = 0; c < 3; c++) block[i * 4 + c] = (byte)palette[index + c];
            block[i * 4 + 3] = threeColors && punchThrough && index == 9 ? (byte)0 : (byte)255;
        }
    }

    private static void ChannelPalette(int a, int b, Span<int> palette)
    {
        palette[0] = a;
        palette[1] = b;
        var divisor = a > b ? 7 : 5;
        for (var i = 1; i < divisor; i++) palette[i + 1] = ((divisor - i) * a + i * b) / divisor;
        if (a <= b) { palette[6] = 0; palette[7] = 255; }
    }

    private static void EncodeChannel(ReadOnlySpan<byte> block, int channel, Span<byte> output)
    {
        byte a = 0, b = 255;
        for (var i = channel; i < 64; i += 4)
        {
            a = Math.Max(a, block[i]);
            b = Math.Min(b, block[i]);
        }
        Span<int> palette = stackalloc int[8];
        ChannelPalette(a, b, palette);
        ulong indices = 0;
        for (var i = 0; i < 16; i++)
        {
            var best = 0;
            for (var j = 1; j < 8; j++)
                if (Math.Abs(block[i * 4 + channel] - palette[j]) < Math.Abs(block[i * 4 + channel] - palette[best])) best = j;
            indices |= (ulong)best << (16 + 3 * i);
        }
        BinaryPrimitives.WriteUInt64LittleEndian(output, indices | a | (ulong)b << 8);
    }

    private static void DecodeChannel(ReadOnlySpan<byte> input, Span<byte> block, int channel)
    {
        Span<int> palette = stackalloc int[8];
        ChannelPalette(input[0], input[1], palette);
        var indices = BinaryPrimitives.ReadUInt64LittleEndian(input) >> 16;
        for (var i = 0; i < 16; i++, indices >>= 3) block[i * 4 + channel] = (byte)palette[(int)(indices & 7)];
    }
}
