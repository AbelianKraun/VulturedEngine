using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Vultured;

/// <summary>Versioned scene-side bake files. Lightmaps contain linear RGBA16F data in atlas row order.</summary>
public static class BakeAssets
{
    private const int Version = 1;
    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    public static void Write(Stream destination, NavMesh mesh) => WriteDocument(destination, mesh);
    public static void Write(Stream destination, OcclusionBake occlusion) => WriteDocument(destination, occlusion);

    public static void Write(Stream destination, LightmapBake map)
    {
        using var compressed = new BrotliStream(destination, CompressionLevel.Fastest, leaveOpen: true);
        using var writer = new BinaryWriter(compressed, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(Version);
        writer.Write(map.Size);
        var metadata = JsonSerializer.SerializeToUtf8Bytes(map.Bindings, Json);
        writer.Write(metadata.Length);
        writer.Write(metadata);
        writer.Write(MemoryMarshal.AsBytes(map.RgbaHalf.AsSpan()));
    }

    public static NavMesh ReadNavigation(Stream source) => ReadDocument<NavMesh>(source);
    public static OcclusionBake ReadOcclusion(Stream source) => ReadDocument<OcclusionBake>(source);
    public static LightmapBake ReadLightmaps(Stream source)
    {
        using var compressed = new BrotliStream(source, CompressionMode.Decompress, leaveOpen: true);
        using var reader = new BinaryReader(compressed, System.Text.Encoding.UTF8, leaveOpen: true);
        CheckVersion(reader);
        var size = reader.ReadInt32();
        var metadata = reader.ReadInt32();
        if (size is < 16 or > 4096 || metadata is < 2 or > 128_000_000)
            throw new InvalidDataException("Invalid lightmap atlas dimensions or metadata size.");
        var bindings = JsonSerializer.Deserialize<LightmapBinding[]>(reader.ReadBytes(metadata), Json)
            ?? throw new InvalidDataException("Missing lightmap bindings.");
        var pixels = new ushort[size * size * 4];
        compressed.ReadExactly(MemoryMarshal.AsBytes(pixels.AsSpan()));
        return new(size, pixels, bindings);
    }

    public static IEnumerable<string> References(SceneBakeSettings settings)
    {
        if (settings.NavigationAsset is { } navigation) yield return navigation;
        if (settings.OcclusionAsset is { } occlusion) yield return occlusion;
        if (settings.LightmapAsset is { } lightmaps) yield return lightmaps;
        if (settings.ReflectionAsset is { } reflections) yield return reflections;
    }

    public static void Load(Scene scene, Func<string, Stream> open)
    {
        var nav = Read(scene.Baking.NavigationAsset, ReadNavigation);
        var pvs = Read(scene.Baking.OcclusionAsset, ReadOcclusion);
        var lightmaps = Read(scene.Baking.LightmapAsset, ReadLightmaps);
        var reflections = Read(scene.Baking.ReflectionAsset, ReflectionBake.Read);
        scene.Navigation.Mesh = nav;
        scene.Occlusion = pvs;
        scene.Lightmaps = lightmaps;
        scene.Reflections = reflections;

        T? Read<T>(string? key, Func<Stream, T> decode) where T : class
        {
            if (key is null) return null;
            using var stream = open(key);
            return decode(stream);
        }
    }

    private static void WriteDocument<T>(Stream destination, T value)
    {
        using var compressed = new BrotliStream(destination, CompressionLevel.Fastest, leaveOpen: true);
        using var writer = new BinaryWriter(compressed, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(Version);
        JsonSerializer.Serialize(compressed, value, Json);
    }

    private static T ReadDocument<T>(Stream source) where T : class
    {
        using var compressed = new BrotliStream(source, CompressionMode.Decompress, leaveOpen: true);
        using var reader = new BinaryReader(compressed, System.Text.Encoding.UTF8, leaveOpen: true);
        CheckVersion(reader);
        return JsonSerializer.Deserialize<T>(compressed, Json) ?? throw new InvalidDataException("Empty bake file.");
    }

    private static void CheckVersion(BinaryReader reader)
    {
        if (reader.ReadInt32() != Version) throw new InvalidDataException("Unsupported bake file version.");
    }
}

