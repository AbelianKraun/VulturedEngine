namespace Vultured.Editor;

/// <summary>The kinds of file the asset browser's type filter offers.</summary>
internal enum AssetType { All, Models, Materials, Prefabs, Presets, Textures, Audio, Video, Code, Other }

/// <summary>Where a filter looks: the open folder and its subfolders, or all of Assets/.</summary>
internal enum AssetScope { Folder, Project }

internal enum AssetEntryKind { Folder, Asset, Script }

/// <summary>One row or tile of the asset browser. <paramref name="Path"/> is relative to Assets/, and that of a script to the project.</summary>
internal readonly record struct AssetEntry(AssetEntryKind Kind, string Path);

internal readonly record struct AssetBrowserLayout(float Width)
{
    public bool InlineZoom => Width >= 520;
    public bool InlineFilters => Width >= 780;
    public bool ScopeLabels => Width >= 1020;
    public float LocationWidth => Width switch { < 320 => 0, < 520 => 100, < 780 => 128, < 1020 => 150, _ => 204 };
    public float TreeWidth(float preferred) => Width < 420 ? 0 : Math.Clamp(preferred, 120, Width * .42f);
}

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
    public float TileSize => Zoom switch { 1 => Compact ? 50 : 64, 2 => Compact ? 64 : 88, 3 => 120, _ => 160 };
    private bool Compact { get; init; }

    public bool Filtering => !string.IsNullOrWhiteSpace(Keyword) || Type != AssetType.All;

    public static int ClampZoom(int zoom) => Math.Clamp(zoom, ListZoom, MaxZoom);

    public AssetBrowserView ForHeight(float height) => this with { Compact = height < 108 };

    public string LabelFor(string path)
    {
        var name = Path.GetFileName(path);
        if (IsList) return Filtering ? $"{ScriptSources.Root}/{path}" : name;
        if (ProjectAssets.IsMaterial(name)) return name[..^ProjectAssets.MaterialExtension.Length];
        if (ProjectAssets.IsPrefab(name)) return name[..^PrefabAssets.Extension.Length];
        if (ProjectAssets.IsInputMap(name)) return name[..^InputActionMap.Extension.Length];
        if (ProjectAssets.IsTileset(name)) return name[..^Tileset.Extension.Length];
        if (ProjectAssets.IsSurfaceType(name)) return name[..^SurfaceType.Extension.Length];
        if (ProjectAssets.IsWeatherProfile(name)) return name[..^WeatherProfile.Extension.Length];
        if (ProjectAssets.IsAnimatorController(name)) return name[..^AnimatorController.Extension.Length];
        if (ProjectAssets.IsGraph(name)) return name[..name.LastIndexOf('.')];
        if (ProjectAssets.IsSpriteRig(name)) return name[..^SpriteRigAsset.Extension.Length];
        if (ProjectAssets.IsDialogue(name)) return name[..^DialogueAsset.Extension.Length];
        if (ProjectAssets.IsFracture(name)) return name[..^FractureData.Extension.Length];
        if (ProjectAssets.IsRagdoll(name)) return name[..^RagdollProfile.Extension.Length];
        if (ProjectAssets.IsAvatar(name)) return name[..^HumanoidAvatar.Extension.Length];
        if (ProjectAssets.IsStringTable(name)) return name[..^StringTable.CsvExtension.Length] + Path.GetExtension(name);
        if (ProjectAssets.IsPreset(name)) return name[..^ProjectAssets.PresetExtension.Length];
        return name;
    }

    /// <summary>Whether the file <paramref name="key"/>, relative to Assets/, belongs in the view of <paramref name="folder"/>.</summary>
    public bool Shows(string key, string folder)
    {
        var parent = (Path.GetDirectoryName(key) ?? "").Replace('\\', '/');
        if (!Filtering) return parent == folder;
        if (Scope == AssetScope.Folder && folder.Length > 0 && parent != folder &&
            !parent.StartsWith(folder + "/", StringComparison.Ordinal)) return false;
        return (Type == AssetType.All || TypeOf(key) == Type) && TextFilter.Matches(key, Keyword);
    }

    /// <summary>The images from <paramref name="from"/> to <paramref name="to"/> in the order of <paramref name="shown"/>, or none when one is not shown.</summary>
    public static string[] ImagesBetween(IReadOnlyList<AssetEntry> shown, string? from, string to)
    {
        var images = shown.Where(entry => entry.Kind == AssetEntryKind.Asset && ProjectAssets.IsRasterImage(entry.Path)).Select(entry => entry.Path).ToList();
        var (start, end) = (from is null ? -1 : images.IndexOf(from), images.IndexOf(to));
        return start < 0 || end < 0 ? [] : [.. images[Math.Min(start, end)..(Math.Max(start, end) + 1)]];
    }

    public static AssetType TypeOf(string key)
    {
        if (ProjectAssets.IsModel(key)) return AssetType.Models;
        if (ProjectAssets.IsPrefab(key)) return AssetType.Prefabs;
        if (ProjectAssets.IsMaterial(key)) return AssetType.Materials;
        if (ProjectAssets.IsPreset(key)) return AssetType.Presets;
        if (ProjectAssets.IsSkybox(key) || ProjectAssets.IsImage(key)) return AssetType.Textures;
        return Path.GetExtension(key).ToLowerInvariant() switch
        {
            ".wav" or ".ogg" or ".mp3" or ".flac" or ".opus" or ".m4a" => AssetType.Audio,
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
