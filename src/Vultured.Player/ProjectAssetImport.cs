using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vultured.Player;

internal sealed partial class ProjectAssets
{
    internal const string MetaExtension = ".meta";
    internal const string NativeIndexEntry = PackageEntries.NativeIndexEntry;
    private static readonly AssetImporterRegistry Importers = AssetImporterRegistry.CreateDefault();
    private readonly Lock _metadataLock = new();
    private Dictionary<Guid, string>? _packIndex;

    internal static bool HasNativeAsset(string path) => Importers.Find(path) is not null || IsMaterial(path);
    internal static string CacheDirectory(string root) => Path.Combine(root, "Library", "Assets");
    /// <summary>Where the editor and Play keep the custom shaders of a project compiled.</summary>
    internal static string ShaderDirectory(string root) => Path.Combine(root, "Library", "Shaders");
    internal static string NativeEntry(string key, BuildAssetKind kind = BuildAssetKind.Native) => PackageEntries.NativeEntry(key, kind);

    internal sealed record AssetMeta(Guid Guid, AssetImportSettings Settings);

    internal AssetMeta Metadata(string key)
    {
        lock (_metadataLock)
        {
            var path = CheckedPath(key + MetaExtension);
            if (!File.Exists(path))
            {
                if (!File.Exists(CheckedPath(key))) throw new FileNotFoundException($"Asset '{key}' was not found.");
                var created = new AssetMeta(Guid.NewGuid(), ImportSettings(key));
                try { Workspace.Write(path, JsonSerializer.Serialize(created, Workspace.Json), overwrite: false); }
                catch (IOException) when (File.Exists(path)) { } // Another editor migrated it first.
            }
            return ReadMeta(path);
        }
    }

    private static AssetMeta ReadMeta(string path)
    {
        var meta = JsonSerializer.Deserialize<AssetMeta>(Workspace.Read(path), Workspace.Json);
        return meta is { Settings: not null } && meta.Guid != Guid.Empty
            ? meta : throw new InvalidDataException($"Invalid asset metadata '{path}'.");
    }

    internal Dictionary<Guid, string> AssetIndex(IEnumerable<string> keys)
    {
        var index = new Dictionary<Guid, string>();
        foreach (var key in keys.Where(HasNativeAsset).Distinct(StringComparer.Ordinal))
        {
            var guid = Metadata(key).Guid;
            if (!index.TryAdd(guid, key)) throw new InvalidDataException($"Duplicate asset GUID '{guid}' for '{key}' and '{index[guid]}'.");
        }
        return index;
    }

    internal NativeAsset LoadImported(string key) => ReadNative(key, BuildAssetKind.Native);

    internal NativeAsset LoadImported(Guid guid)
    {
        var index = pack is null ? AssetIndex(ListFiles()) : PackedIndex();
        return index.TryGetValue(guid, out var key)
            ? LoadImported(key) : throw new FileNotFoundException($"Asset GUID '{guid}' was not found.");
    }

    private Dictionary<Guid, string> PackedIndex()
    {
        lock (_metadataLock)
        {
            if (_packIndex is not null) return _packIndex;
            if (pack?.Contains(NativeIndexEntry) != true) return _packIndex = [];
            using var input = pack.Open(NativeIndexEntry);
            return _packIndex = JsonSerializer.Deserialize<Dictionary<Guid, string>>(input)
                ?? throw new InvalidDataException("Invalid package asset index.");
        }
    }

    internal bool HasPackedNative(string key, BuildAssetKind kind = BuildAssetKind.Native) =>
        pack?.Contains(NativeEntry(key, kind)) == true;

    private NativeAsset ReadNative(string key, BuildAssetKind kind)
    {
        CheckedPath(key);
        var file = pack is null ? Cook(key, kind) : null;
        using var input = Open();
        return NativeAssetFile.Read(input, Open);

        Stream Open() => file is not null ? File.OpenRead(file) : pack!.Open(NativeEntry(key, kind));
    }

    internal IEnumerable<string> ImportDependencies(string key) =>
        ImportDependencies(key, IsRasterImage(key) ? ImportSettings(key).Sprites : null);

    private IEnumerable<string> ImportDependencies(string key, SpriteImport? sprites)
    {
        var path = CheckedPath(key);
        if (IsMaterial(key)) return MaterialParents(key);
        return (Importers.Find(path)?.Dependencies(path) ?? []).Concat(sprites?.Aseprite is { } sheet ? [SourceFile.Relative(path, sheet)] : [])
            .Select(file => Path.GetRelativePath(directory, file).Replace((char)92, '/'))
            .Select(relative => { CheckedPath(relative); return relative; })
            .Distinct(StringComparer.Ordinal);
    }

    internal string Cook(string key, BuildAssetKind kind = BuildAssetKind.Native, Bc7Quality quality = Bc7Quality.Balanced,
        CookCache? cache = null, AssetImportSettings? pending = null, bool rgba8 = false)
    {
        var path = CheckedPath(key);
        rgba8 &= IsImage(key);
        var importer = Importers.Find(path);
        var settings = pending ?? Metadata(key).Settings;
        var defaults = importer?.Settings ?? new ImportRecipe();
        var named = settings.Model?.Materials == ModelMaterials.UseExisting ? MaterialsByName(key) : null;
        var recipe = defaults with
        {
            Srgb = kind switch
            {
                BuildAssetKind.Color => true,
                BuildAssetKind.Linear or BuildAssetKind.Normal => false,
                _ => !settings.NormalMap && (settings.Srgb ?? defaults.Srgb),
            },
            NormalMap = kind == BuildAssetKind.Normal || kind is BuildAssetKind.Native or BuildAssetKind.Linear && settings.NormalMap,
            Lossless = rgba8 || kind == BuildAssetKind.Pixels || settings.Lossless || defaults.Lossless,
            Quality = quality,
            Sampling = settings.Sampling == TextureSampling.Default ? null : settings.Sampling,
            Sprites = settings.Sprites,
            Streaming = settings.Streaming is { } streaming && streaming != TextureStreamingSettings.Default && IsImage(key) ? streaming : null,
            Model = settings.Model,
            FindMaterial = named is null ? null : name => named.GetValueOrDefault(name),
        };
        var cacheRoot = CacheDirectory(Path.GetDirectoryName(Path.GetFullPath(directory))!);
        cache ??= new CookCache(cacheRoot, quality);
        var avatar = IsModel(key) ? AvatarText(settings) : null;
        var signature = Fingerprint();
        using var input = new MemoryStream(signature, writable: false);
        var cookRecipe = IsModel(key) ? $"Model5-v{NativeAssetFile.Version}" : $"asset-{NativeAssetFile.Version}";
        return cache.Get(cookRecipe, input, (_, output) =>
        {
            NativeAsset asset = kind == BuildAssetKind.Heightmap
                ? new HeightmapAsset(DecodeHeightmap(File.ReadAllBytes(path), Path.GetExtension(key).ToLowerInvariant(), out var size), size)
                : IsMaterial(key) ? new MaterialAsset(ReadMaterial(key))
                : (importer ?? throw new NotSupportedException($"No importer for '{key}'.")).Import(path, recipe);
            if (rgba8 && asset is TextureAsset texture)
            {
                using var inputTexture = texture.Open();
                var data = CookedTexture.ReadData(inputTexture);
                if (data.IsCompressed)
                {
                    using var pixels = new MemoryStream();
                    CookedTexture.Write(pixels, data.DecodeBase(), data.IsSrgb, normal: false, lossless: true, sampling: data.Sampling, sprites: data.Sprites, streaming: data.Streaming);
                    asset = new TextureAsset(pixels.ToArray());
                }
            }
            if (!Fingerprint().AsSpan().SequenceEqual(signature))
                throw new IOException($"Asset '{key}' changed during import. Retry after the write finishes.");
            NativeAssetFile.Write(output, WithAvatar(WithEvents(asset, settings), settings, avatar));
        });

        byte[] Fingerprint()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write(Path.GetExtension(path).ToLowerInvariant());
            writer.Write(IsModel(key) ? Path.GetFileNameWithoutExtension(path) : "");
            writer.Write(JsonSerializer.Serialize(recipe));
            writer.Write(false); // The removed Linked setting, kept so existing caches stay valid.
            writer.Write(kind == BuildAssetKind.Heightmap);
            writer.Write(settings.Heightmap);
            if (rgba8) writer.Write("web-rgba8");
            if (settings.Sprites is { } sprites) writer.Write(JsonSerializer.Serialize(sprites, Workspace.Json));
            if (settings.Model is { } model) writer.Write(JsonSerializer.Serialize(model, Workspace.Json));
            if (named is not null) foreach (var (name, asset) in named.OrderBy(entry => entry.Key, StringComparer.Ordinal)) writer.Write($"{name}={asset}");
            if (settings.Events is { Count: > 0 } events) writer.Write(JsonSerializer.Serialize(events));
            if (avatar is not null) writer.Write("avatar:" + avatar);
            using (var source = File.OpenRead(path)) writer.Write(SHA256.HashData(source));
            foreach (var file in ImportDependencies(key, settings.Sprites).Select(CheckedPath).Order(StringComparer.Ordinal))
            {
                writer.Write(Path.GetRelativePath(Path.GetDirectoryName(path)!, file));
                using var dependency = File.OpenRead(file);
                writer.Write(SHA256.HashData(dependency));
            }
            return stream.ToArray();
        }
    }

    private static readonly string[] CompoundExtensions = [MaterialExtension, PrefabAssets.Extension, PresetExtension, InputActionMap.Extension,
        StringTable.CsvExtension, StringTable.JsonExtension, ShaderAsset.Extension, ShaderAsset.WebExtension];

    /// <summary>What tells the type of a file by its name: both parts of an ending such as <c>.material.json</c>.</summary>
    private static string FullExtension(string key) =>
        CompoundExtensions.FirstOrDefault(extension => key.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) ?? Path.GetExtension(key);

    /// <summary>Whether <paramref name="target"/> is the file <paramref name="source"/> itself, under a name that differs in case where the disk ignores it.</summary>
    internal static bool OnlyCaseDiffers(string source, string target) => source != target && source.Equals(target, StringComparison.OrdinalIgnoreCase)
        && Path.GetDirectoryName(source) == Path.GetDirectoryName(target) && File.Exists(target)
        && Directory.EnumerateFiles(Path.GetDirectoryName(source)!).Count(file => file.Equals(source, StringComparison.OrdinalIgnoreCase)) == 1;

    internal void MoveAsset(string key, string destination)
    {
        var original = CheckedPath(key);
        var target = CheckedPath(destination);
        if (!IsProjectAsset(key) || !FullExtension(key).Equals(FullExtension(destination), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Keep the complete asset extension when moving it.");
        var recased = OnlyCaseDiffers(original, target);
        if (File.Exists(target) && !recased) throw new IOException("An asset already exists at the destination.");
        if (ModelUsers(key).FirstOrDefault() is { } model)
            throw new InvalidOperationException($"'{model}' uses this file by relative URI. Update the model before moving its dependency.");
        var id = Metadata(key).Guid;
        if (ReferenceIndex()[id] != key) throw new InvalidOperationException("Use the asset's canonical path.");
        if (File.Exists(target + MetaExtension) && !recased) throw new IOException("Asset metadata already exists at the destination.");
        var edits = PlanMove(key, destination, id);
        if (IsAtlas(key) && MovedAtlas(key, destination) is { } rewritten) edits.Add((original, Workspace.Read(original), rewritten));
        var packing = AtlasUsers(key).Where(atlas => atlas != key).ToArray();
        foreach (var atlas in packing)
            if (RenamedInAtlas(atlas, original, target) is { } renamed) edits.Add((CheckedPath(atlas), Workspace.Read(CheckedPath(atlas)), renamed));
        List<string> added = [];
        var folder = Path.GetDirectoryName(target)!;
        var parents = new List<string>();
        for (var missing = folder; !Directory.Exists(missing); missing = Path.GetDirectoryName(missing)!) parents.Add(missing);
        var written = 0;
        var moved = false;
        var movedMeta = false;
        try
        {
            Directory.CreateDirectory(folder);
            added = IsModel(key) ? CopyDependencies(original, destination)
                : IsRasterImage(key) ? CopyDependencies(original, destination, ImportDependencies(key).Select(CheckedPath)) : [];
            File.Move(original, target);
            moved = true;
            File.Move(original + MetaExtension, target + MetaExtension);
            movedMeta = true;
            foreach (var (file, before, after) in edits)
            {
                var document = file == original ? target : file;
                if (Workspace.Read(document) != before) throw new IOException($"'{document}' changed during the move.");
                Workspace.Write(document, after);
                written++;
            }
        }
        catch
        {
            if (movedMeta) File.Move(target + MetaExtension, original + MetaExtension);
            if (moved) File.Move(target, original);
            foreach (var (file, before, _) in edits.Take(written)) Workspace.Write(file, before);
            foreach (var file in added) File.Delete(file);
            foreach (var parent in parents)
                if (Directory.Exists(parent) && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
            throw;
        }
        // The browser finds the twin by the shader's name.
        if (IsShaderAsset(key) && ContainsRaw(ShaderAsset.WebTwin(key)) && (recased || !ContainsRaw(ShaderAsset.WebTwin(destination))))
            MoveAsset(ShaderAsset.WebTwin(key), ShaderAsset.WebTwin(destination));
        foreach (var atlas in packing.Union(AtlasUsers(destination)))
            Log.Warning($"'{atlas}' names its regions by file, so '{key}' moving to '{destination}' changes them. Update the sprites that show the old region.");
    }

    /// <summary>
    /// The atlas with an image it packs under its new name, or without it when the image leaves the folder. Null when the
    /// atlas does not name the image.
    /// </summary>
    private string? RenamedInAtlas(string key, string image, string target)
    {
        var atlas = ReadAtlas(key);
        var folder = atlas.FolderOf(CheckedPath(key));
        var name = SpriteAtlas.NameOf(folder, image);
        if (atlas.Images is null && atlas.Sprites?.ContainsKey(name) != true) return null;
        var renamed = target.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? SpriteAtlas.NameOf(folder, target) : null;
        string[]? images = atlas.Images is null ? null : [.. atlas.Images.Select(each => each == name ? renamed : each).OfType<string>().Distinct()];
        Dictionary<string, AtlasSprite>? sprites = null;
        foreach (var (each, sprite) in atlas.Sprites ?? [])
            if ((each == name ? renamed : each) is { } kept) (sprites ??= [])[kept] = sprite;
        return JsonSerializer.Serialize(atlas with { Images = images, Sprites = sprites }, SpriteAtlas.Json);
    }

    /// <summary>The atlas file as it must read at <paramref name="destination"/> to pack the same folder, or null when it stays as it is.</summary>
    private string? MovedAtlas(string key, string destination)
    {
        var atlas = ReadAtlas(key);
        var images = atlas.FolderOf(CheckedPath(key));
        var folder = Path.GetRelativePath(Path.GetDirectoryName(CheckedPath(destination))!, images).Replace('\\', '/');
        if (folder == ".") folder = "";
        if (folder == atlas.Folder.Trim('/', '\\').Replace('\\', '/')) return null;
        if (folder.StartsWith("..", StringComparison.Ordinal))
            throw new InvalidOperationException($"'{key}' packs the images of '{Path.GetRelativePath(directory, images).Replace('\\', '/')}', and an atlas reads only its own folder or one inside it. Move it to that folder or above.");
        return JsonSerializer.Serialize(atlas with { Folder = folder }, SpriteAtlas.Json);
    }

    /// <summary>The compressed sounds already opened, by path and time of writing, with what is wrong with each.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime Stamp, string? Error)> Sounds = new(StringComparer.Ordinal);

    /// <summary>The tilesets, sprite rigs, surface types, light profiles, ragdolls, avatars and compressed sounds that cannot be read, which no importer cooks, and the atlases that miss an image.</summary>
    internal IEnumerable<(string Asset, string Message)> UnreadableAssets()
    {
        foreach (var key in ListFiles())
        {
            string? problem = null;
            try
            {
                if (IsTileset(key)) _ = ReadTileset(key);
                else if (IsSurfaceType(key)) _ = ReadSurfaceType(key);
                else if (IsWeatherProfile(key)) _ = ReadWeatherProfile(key);
                else if (IsAnimatorController(key)) _ = ReadAnimatorController(key);
                else if (IsGraph(key)) _ = ReadGraph(key);
                else if (IsSpriteRig(key)) _ = ReadSpriteRig(key);
                else if (IsFracture(key)) _ = ReadFracture(key);
                else if (IsRagdoll(key)) _ = ReadRagdoll(key);
                else if (IsAvatar(key)) _ = ReadAvatar(key);
                else if (IsSubtitleTrack(key)) _ = ReadSubtitles(key);
                else if (IsLightProfile(key)) _ = ReadLightProfile(key);
                else if (IsAtlas(key) && ReadAtlas(key).Missing(CheckedPath(key)) is { Length: > 0 } missing)
                    problem = $"The atlas packs images its folder does not have: {string.Join(", ", missing)}. Restore them or take them out of images.";
                else if (IsCompressedAudio(key)) problem = SoundProblem(TextureFile(key));
            }
            catch (Exception error) when (error is not OutOfMemoryException) { problem = error.Message; }
            if (problem is not null) yield return (key, problem);
        }
    }

    /// <summary>The images whose settings ask for streaming and that cannot stream, with the reason.</summary>
    internal IEnumerable<(string Asset, string Reason)> UnstreamableTextures()
    {
        foreach (var key in ListFiles())
        {
            if (!IsImage(key) || ImportSettings(key).Streaming?.Mode != TextureStreamingMode.Streamed) continue;
            string? reason;
            try
            {
                using var stream = OpenTexture(key, srgb: true);
                if (stream is null) continue;
                reason = CookedTexture.ReadLayout(stream) is { } layout
                    ? layout.Streaming.Obstacle(layout.Width, layout.Height, layout.Levels.Length, layout.Sampling, layout.Sprites is not null)
                    : "Its format has to be converted when it loads. Import it as PNG instead.";
            }
            // One that does not import is listed as such.
            catch (Exception error) when (error is not OutOfMemoryException) { continue; }
            if (reason is not null) yield return (key, reason);
        }
    }

    private static string? SoundProblem(string path)
    {
        var stamp = File.GetLastWriteTimeUtc(path);
        if (Sounds.TryGetValue(path, out var known) && known.Stamp == stamp) return known.Error;
        string? problem = null;
        try { CheckSound(path); }
        catch (InvalidDataException error) { problem = error.Message; }
        // A machine without FFmpeg says nothing about the file.
        catch (DllNotFoundException) { return null; }
        Sounds[path] = (stamp, problem);
        return problem;
    }

    private static void CheckSound(string path)
    {
        using var decoder = new VideoDecoder(path, audio: true);
        if (!decoder.HasStream) throw new InvalidDataException("The file has no sound.");
    }

    /// <summary>The files each asset was last cooked from without an error, with their sizes and times.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string[] Files, string State)> _cooked = new(StringComparer.Ordinal);

    private static string StateOf(string[] files) => string.Join('|', files.Select(path => new FileInfo(path) is { Exists: true } file ? $"{file.Length}:{file.LastWriteTimeUtc.Ticks}" : "-"));

    /// <summary>
    /// Cooks <paramref name="key"/> unless the files it comes from have the sizes and times of the last time. An atlas packs what its
    /// folder holds and a model can take the project's materials by name, so those are always read.
    /// </summary>
    private void CookChanged(string key)
    {
        if (_cooked.TryGetValue(key, out var last) && StateOf(last.Files) == last.State) return;
        _cooked.TryRemove(key, out _);
        _ = Metadata(key);
        string[] files = [CheckedPath(key), CheckedPath(key + MetaExtension), .. CookDependencies(key).Select(CheckedPath)];
        var state = StateOf(files);
        Cook(key);
        if (!IsAtlas(key) && ImportSettings(key).Model?.Materials != ModelMaterials.UseExisting) _cooked[key] = (files, state);
    }

    /// <summary>Cooks the assets that changed and returns the ones that do not import.</summary>
    internal List<(string Asset, string Message)> WarmImportedAssets(CancellationToken cancel = default)
    {
        var failures = new List<(string, string)>();
        foreach (var key in ListFiles().Where(HasNativeAsset))
        {
            cancel.ThrowIfCancellationRequested();
            try { CookChanged(key); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                failures.Add((key, error.Message));
                Log.Warning($"Cannot import '{key}': {error.Message}");
            }
        }
        return failures;
    }
}
