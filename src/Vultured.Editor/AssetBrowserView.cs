namespace Vultured.Editor;

/// <summary>The kinds of file the asset browser's type filter offers.</summary>
internal enum AssetType { All, Models, Materials, Prefabs, Textures, Audio, Video, Code, Other }

/// <summary>Where a filter looks: the open folder and its subfolders, or all of Assets/.</summary>
internal enum AssetScope { Folder, Project }

/// <summary>
/// How the asset browser lays out and filters its entries. Zoom 0 is the list; zooms 1 to <see cref="MaxZoom"/> are grids
/// of ever larger tiles. With no keyword and every type, the browser shows the open folder; otherwise it shows the
/// matching files of the scope as one flat set.
/// </summary>
internal readonly record struct AssetBrowserView(int Zoom, string Keyword, AssetType Type, AssetScope Scope)
{
    internal const int ListZoom = 0;
    internal const int DefaultZoom = 2;
    internal const int MaxZoom = 4;

    public bool IsList => Zoom <= ListZoom;

    /// <summary>Tile side in points at this zoom; the list has none.</summary>
    public float TileSize => Zoom switch { 1 => 64, 2 => 88, 3 => 120, _ => 160 };

    public bool Filtering => !string.IsNullOrWhiteSpace(Keyword) || Type != AssetType.All;

    public static int ClampZoom(int zoom) => Math.Clamp(zoom, ListZoom, MaxZoom);

    /// <summary>Whether the file <paramref name="key"/>, relative to Assets/, belongs in the view of <paramref name="folder"/>.</summary>
    public bool Shows(string key, string folder)
    {
        var parent = (Path.GetDirectoryName(key) ?? "").Replace('\\', '/');
        if (!Filtering) return parent == folder;
        if (Scope == AssetScope.Folder && folder.Length > 0 && parent != folder &&
            !parent.StartsWith(folder + "/", StringComparison.Ordinal)) return false;
        return (Type == AssetType.All || TypeOf(key) == Type) && TextFilter.Matches(key, Keyword);
    }

    public static AssetType TypeOf(string key)
    {
        if (ProjectAssets.IsModel(key)) return AssetType.Models;
        if (ProjectAssets.IsPrefab(key)) return AssetType.Prefabs;
        if (ProjectAssets.IsMaterial(key)) return AssetType.Materials;
        if (ProjectAssets.IsSkybox(key) || ProjectAssets.IsImage(key)) return AssetType.Textures;
        return Path.GetExtension(key).ToLowerInvariant() switch
        {
            ".wav" or ".ogg" or ".mp3" or ".flac" => AssetType.Audio,
            ".mp4" or ".webm" or ".mov" or ".mkv" => AssetType.Video,
            ".cs" or ".glsl" or ".vert" or ".frag" or ".comp" or ".wgsl" => AssetType.Code,
            _ => AssetType.Other,
        };
    }

    public static string Label(AssetType type) => type switch
    {
        AssetType.All => "All types",
        _ => type.ToString(),
    };
}
