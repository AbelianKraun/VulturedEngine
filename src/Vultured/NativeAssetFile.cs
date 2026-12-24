using System.Diagnostics;
using System.Text;
using System.Text.Json;
#if VULTURED_BROWSER
using Format = Vultured.KtxFormat;
#else
using Silk.NET.Vulkan;
#endif

namespace Vultured;

public abstract record NativeAsset;
public sealed record ModelAsset(ImportedModel Model) : NativeAsset;
public sealed record HeightmapAsset(float[] Heights, int Size) : NativeAsset;
public sealed record AudioAsset(PcmData Pcm) : NativeAsset;
public sealed record MaterialAsset(SurfaceSettings Surface) : NativeAsset;
public sealed record HdrTextureAsset(int Width, int Height, float[] LinearRgba) : NativeAsset
{
#if !VULTURED_BROWSER
    internal HdrImage Image => new(Width, Height, LinearRgba);
#endif
}

public sealed record TextureAsset(byte[] Ktx2) : NativeAsset
{
    public (int Width, int Height, int Mips, Format Format, bool Srgb) Describe()
    {
        using var stream = Open();
        var data = CookedTexture.ReadData(stream);
        return (data.Width, data.Height, data.Levels.Length, data.Format, data.IsSrgb);
    }

    internal TextureSampling Sampling
    {
        get
        {
            using var stream = Open();
            return CookedTexture.ReadData(stream).Sampling;
        }
    }

    internal bool HasSprites
    {
        get
        {
            using var stream = Open();
            return CookedTexture.ReadData(stream).Sprites is { Regions.Count: > 0 };
        }
    }

    public Stream Open() => new MemoryStream(Ktx2, writable: false);
}

/// <summary>Versioned, little-endian Vultured asset container. Models and textures retain their existing binary payloads.</summary>
public static partial class NativeAssetFile
{
    public const string Extension = ".easset";
    internal const int Version = 2;
    private const uint Magic = 0x54534145; // EAST
    private enum Kind : byte { Model = 1, Texture, Hdr, Audio, Material, Heightmap }
    [System.Text.Json.Serialization.JsonSourceGenerationOptions(IncludeFields = true)]
    [System.Text.Json.Serialization.JsonSerializable(typeof(SurfaceSettings))]
    private sealed partial class MaterialJson : System.Text.Json.Serialization.JsonSerializerContext;
    private static long _reads;
    private static long _lastReadTicks;
    internal static long Reads => Interlocked.Read(ref _reads);
    internal static double LastReadMilliseconds => Stopwatch.GetElapsedTime(0, Interlocked.Read(ref _lastReadTicks)).TotalMilliseconds;

    public static void Write(Stream stream, NativeAsset asset)
    {
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(Version);
        switch (asset)
        {
            case ModelAsset model:
                writer.Write((byte)Kind.Model);
                NativeDocument.WriteModel(stream, model.Model);
                break;
            case TextureAsset texture:
                writer.Write((byte)Kind.Texture);
                writer.Write(texture.Ktx2.Length);
                writer.Write(texture.Ktx2);
                break;
            case HdrTextureAsset hdr:
                writer.Write((byte)Kind.Hdr);
                writer.Write(hdr.Width);
                writer.Write(hdr.Height);
                foreach (var sample in hdr.LinearRgba) writer.Write(sample);
                break;
            case HeightmapAsset heightmap:
                writer.Write((byte)Kind.Heightmap);
                writer.Write(heightmap.Size);
                foreach (var sample in heightmap.Heights) writer.Write(sample);
                break;
            case AudioAsset audio:
                writer.Write((byte)Kind.Audio);
                writer.Write(audio.Pcm.Channels);
                writer.Write(audio.Pcm.SampleRate);
                writer.Write(audio.Pcm.Samples.Length);
                foreach (var sample in audio.Pcm.Samples) writer.Write(sample);
                break;
            case MaterialAsset material:
                writer.Write((byte)Kind.Material);
                JsonSerializer.Serialize(stream, material.Surface, MaterialJson.Default.SurfaceSettings);
                break;
            default:
                throw new ArgumentException("Unknown Vultured asset type.", nameof(asset));
        }
    }

    public static NativeAsset Read(Stream stream) => Read(stream, null);

    /// <param name="reopen">Opens the same file again at its start, so the images of a model can stream.</param>
    internal static NativeAsset Read(Stream stream, Func<Stream>? reopen)
    {
        var started = Stopwatch.GetTimestamp();
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != Magic || reader.ReadInt32() != Version)
            throw new InvalidDataException("Unsupported Vultured asset header.");
        NativeAsset asset = (Kind)reader.ReadByte() switch
        {
            Kind.Model => new ModelAsset(NativeDocument.ReadModel(stream, reopen)),
            Kind.Texture => new TextureAsset(ReadBytes(reader)),
            Kind.Hdr => ReadHdr(reader),
            Kind.Audio => ReadAudio(reader),
            Kind.Heightmap => ReadHeightmap(reader),
            Kind.Material => new MaterialAsset(JsonSerializer.Deserialize(stream, MaterialJson.Default.SurfaceSettings)
                ?? throw new InvalidDataException("Missing material settings.")),
            _ => throw new InvalidDataException("Unknown Vultured asset type."),
        };
        Interlocked.Exchange(ref _lastReadTicks, Stopwatch.GetTimestamp() - started);
        Interlocked.Increment(ref _reads);
        return asset;
    }

    /// <summary>Moves a seekable cooked texture to where its KTX2 file starts, which goes on to the end.</summary>
    internal static void SkipToTexture(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != Magic || reader.ReadInt32() != Version || (Kind)reader.ReadByte() != Kind.Texture)
            throw new InvalidDataException("Unsupported Vultured texture header.");
        CheckLength(reader, reader.ReadInt32());
    }

    /// <summary>The import notes of a cooked model, read without the rest of it.</summary>
    internal static IReadOnlyList<ModelNote> ReadModelNotes(Stream stream)
    {
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != Magic || reader.ReadInt32() != Version || (Kind)reader.ReadByte() != Kind.Model)
            throw new InvalidDataException("Unsupported Vultured model header.");
        return NativeDocument.ReadNotes(stream);
    }

    private static byte[] ReadBytes(BinaryReader reader)
    {
        var count = reader.ReadInt32();
        CheckLength(reader, count);
        var bytes = new byte[count];
        reader.BaseStream.ReadExactly(bytes);
        return bytes;
    }

    private static HdrTextureAsset ReadHdr(BinaryReader reader)
    {
        var width = reader.ReadInt32();
        var height = reader.ReadInt32();
        if (width <= 0 || height <= 0 || width > int.MaxValue / 4 / height)
            throw new InvalidDataException("Invalid HDR dimensions.");
        var pixels = new float[CheckLength(reader, width * height * 4, sizeof(float))];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = reader.ReadSingle();
        return new(width, height, pixels);
    }

    private static HeightmapAsset ReadHeightmap(BinaryReader reader)
    {
        var size = reader.ReadInt32();
        if (size <= 0 || size > 46340) throw new InvalidDataException("Invalid heightmap dimensions.");
        var pixels = new float[CheckLength(reader, size * size, sizeof(float))];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = reader.ReadSingle();
        return new(pixels, size);
    }

    private static AudioAsset ReadAudio(BinaryReader reader)
    {
        var channels = reader.ReadInt32();
        var rate = reader.ReadInt32();
        var count = reader.ReadInt32();
        if (channels is < 1 or > 2 || rate <= 0 || count % channels != 0)
            throw new InvalidDataException("Invalid PCM layout.");
        var samples = new short[CheckLength(reader, count, sizeof(short))];
        for (var i = 0; i < samples.Length; i++) samples[i] = reader.ReadInt16();
        return new(new(samples, channels, rate));
    }

    private static int CheckLength(BinaryReader reader, int count, int size = 1)
    {
        var stream = reader.BaseStream;
        if (count < 0 || count > int.MaxValue / size
            || stream.CanSeek && (long)count * size > stream.Length - stream.Position)
            throw new InvalidDataException("Invalid Vultured asset payload size.");
        return count;
    }
}
