namespace Vultured.Player;

internal static class PackageEntries
{
    public static string ModelEntry(string key) => "models/" + key.Replace((char)92, (char)47) + ".bin";

    public static string TextureEntry(string key, bool srgb, bool normal) =>
        (normal ? "normal/" : srgb ? "color/" : "linear/") + key.Replace((char)92, (char)47) + ".ktx2";

    internal static string NativeEntry(string key, BuildAssetKind kind = BuildAssetKind.Native) =>
        $"native/{kind.ToString().ToLowerInvariant()}/{key.Replace((char)92, '/')}{NativeAssetFile.Extension}";

    internal const string NativeIndexEntry = "asset-index.json";
    /// <summary>A shader stage the export compiled, by <see cref="ShaderCache.Key"/>.</summary>
    internal static string ShaderEntry(string hash) => $"shaders/{hash}.spv";
    /// <summary>The convex hulls of a collider mesh, by <see cref="Physics.ConvexDecomposition.Key"/>.</summary>
    internal static string HullsEntry(string key) => $"hulls/{key}";
    internal static string RawEntry(string key) => "assets/" + key.Replace((char)92, (char)47);
}
