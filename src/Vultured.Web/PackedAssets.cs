using System.Text.Json;
using Vultured.Physics;
using Vultured.Player;

namespace Vultured.Web;

/// <summary>Reads assets from the browser player's package.</summary>
internal sealed class PackedAssets(AssetPack pack)
{
    internal const string MaterialPrefix = "material:";
    private Dictionary<Guid, string>? _index;

    internal Stream Open(string key) => pack.Open(PackageEntries.RawEntry(key));

    internal NativeAsset LoadImported(string key) => ReadNative(key, BuildAssetKind.Native);

    internal NativeAsset LoadImported(Guid guid)
    {
        _index ??= ReadIndex();
        return _index.TryGetValue(guid, out var key)
            ? LoadImported(key) : throw new FileNotFoundException($"Asset GUID '{guid}' was not found.");
    }

    private Dictionary<Guid, string> ReadIndex()
    {
        if (!pack.Contains(PackageEntries.NativeIndexEntry)) return [];
        using var stream = pack.Open(PackageEntries.NativeIndexEntry);
        return JsonSerializer.Deserialize(stream, PlayerJson.Default.DictionaryGuidString)
            ?? throw new InvalidDataException("Invalid package asset index.");
    }

    internal ImportedModel Read(string key)
    {
        if (HasNative(key)) return ((ModelAsset)LoadImported(key)).Model;
        using var stream = pack.Open(PackageEntries.ModelEntry(key));
        return NativeDocument.ReadModel(stream) with { Name = Path.GetFileNameWithoutExtension(key) };
    }

    /// <summary>Whether the build ships the sound as samples: a WAV, unlike the compressed formats, which the browser decodes.</summary>
    internal bool IsDecodedAudio(string key) => HasNative(key) || Path.GetExtension(key).Equals(".wav", StringComparison.OrdinalIgnoreCase);

    internal PcmData ReadAudio(string key)
    {
        if (HasNative(key)) return ((AudioAsset)LoadImported(key)).Pcm;
        using var stream = Open(key);
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return WavFile.Parse(bytes.ToArray());
    }

    internal bool Contains(string key) => HasNative(key) || pack.Contains(PackageEntries.RawEntry(key));

    internal SurfaceSettings ReadMaterial(string key)
    {
        if (HasNative(key)) return ((MaterialAsset)LoadImported(key)).Surface;
        using var stream = Open(key);
        return JsonSerializer.Deserialize(stream, PlayerJson.Default.SurfaceSettings)
            ?? throw new InvalidDataException($"Invalid material asset '{key}'.");
    }

    internal float[] ReadHeightmap(string key, out int samples)
    {
        var heightmap = (HeightmapAsset)ReadNative(key, BuildAssetKind.Heightmap);
        samples = heightmap.Size;
        return heightmap.Heights;
    }

    /// <summary>An image as RGBA.</summary>
    internal (byte[] Rgba, int Width, int Height) ReadPixels(string key)
    {
        using var stream = OpenTexture(key, BuildAssetKind.Pixels) ?? throw new FileNotFoundException($"Missing image '{key}'.");
        var image = CookedTexture.ReadImage(stream);
        return (image.Data, image.Width, image.Height);
    }

    /// <summary>Whether the build cooked an image as colour or as data, by its import settings.</summary>
    internal BuildAssetKind ColorKind(string key) =>
        pack.Contains(PackageEntries.NativeEntry(key, BuildAssetKind.Linear)) && !pack.Contains(PackageEntries.NativeEntry(key, BuildAssetKind.Color))
            ? BuildAssetKind.Linear : BuildAssetKind.Color;

    internal Stream? OpenTexture(string key, BuildAssetKind kind)
    {
        if (pack.Contains(PackageEntries.NativeEntry(key, kind)))
            return ((TextureAsset)ReadNative(key, kind)).Open();
        if (HasNative(key)) return ((TextureAsset)LoadImported(key)).Open();
        var entry = PackageEntries.TextureEntry(key, kind == BuildAssetKind.Color, kind == BuildAssetKind.Normal);
        if (pack.Contains(entry)) return pack.Open(entry);
        return pack.Contains(PackageEntries.RawEntry(key)) ? Open(key) : null;
    }

    /// <summary>The convex hulls the build has for a mesh, or, for one a script made, new ones: that can take seconds in the browser.</summary>
    internal IReadOnlyList<MeshData> SplitConvex(MeshData mesh, ConvexDecompositionSettings? settings) => ConvexDecomposition.Cached(mesh, settings, key =>
    {
        if (!pack.Contains(PackageEntries.HullsEntry(key)))
        {
            Log.Warning($"The build has no hulls for a collider mesh of {mesh.Indices.Count / 3} triangles: splitting it now.");
            return ConvexDecomposition.Split(mesh, settings);
        }
        using var stream = pack.Open(PackageEntries.HullsEntry(key));
        return ConvexDecomposition.Read(stream);
    });

    private bool HasNative(string key) => pack.Contains(PackageEntries.NativeEntry(key));

    private NativeAsset ReadNative(string key, BuildAssetKind kind)
    {
        using var stream = pack.Open(PackageEntries.NativeEntry(key, kind));
        return NativeAssetFile.Read(stream);
    }
}
