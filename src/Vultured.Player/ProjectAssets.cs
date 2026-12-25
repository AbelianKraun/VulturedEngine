using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vultured.Player;

/// <param name="WebMaxSize">The longest side a web export keeps, in texels: null for the automatic limits of
/// <see cref="WebAssetSize"/>, 0 for the full size.</param>
internal sealed record AssetImportSettings(string? Source = null, bool? Srgb = null, bool Heightmap = false, bool Lossless = false,
    bool NormalMap = false, TextureFilter Filter = TextureFilter.Linear, TextureWrap Wrap = TextureWrap.Repeat, bool Mipmaps = true,
    int? WebMaxSize = null)
{
    [JsonIgnore]
    public TextureSampling Sampling => new(Filter, Wrap, Mipmaps);

    /// <summary>Cuts an image into named sprite regions.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SpriteImport? Sprites { get; init; }

    /// <summary>Whether the texture keeps only the mip levels it is seen at. Null follows the defaults.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TextureStreamingSettings? Streaming { get; init; }

    /// <summary>How a model file is converted. Null keeps it as it is.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ModelImportSettings? Model { get; init; }

    /// <summary>Animation events of a model's clips, by clip name.</summary>
    public Dictionary<string, AnimationMarker[]>? Events { get; init; }

    /// <summary>The avatar (<c>.avatar</c>) by which a model's clips play on other characters and theirs on it. Null leaves it to the names of its bones.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Avatar { get; init; }
}

internal sealed partial class ProjectAssets
{
    private readonly string directory;
    private readonly AssetPack? pack;

    public ProjectAssets(string directory, AssetPack? pack = null)
    {
        this.directory = directory;
        this.pack = pack;
    }

    internal static readonly EnumerationOptions Recursive = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
    public const string MaterialExtension = ".material.json";
    public const string PresetExtension = ".preset.json";
    public const string ImportExtension = ".import.json";

    public string[] ListModels() => ListFiles().Where(IsModel).ToArray();
    public string[] ListMaterials() => ListFiles().Where(IsMaterial).ToArray();
    public string[] ListPrefabs() => ListFiles().Where(IsPrefab).ToArray();
    public string[] ListPresets() => Directory.Exists(directory) ? ListFiles().Where(IsPreset).ToArray() : [];
    public string[] ListFiles() => Directory.EnumerateFiles(directory, "*", Recursive)
        .Select(file => Path.GetRelativePath(directory, file).Replace('\\', '/'))
        .Where(IsProjectAsset)
        .Order(StringComparer.Ordinal).ToArray();

    public string[] ListFolders(string folder)
    {
        var path = folder.Length == 0 ? directory : TextureFile(folder);
        return Directory.EnumerateDirectories(path)
            .Where(item => !File.GetAttributes(item).HasFlag(FileAttributes.ReparsePoint))
            .Select(item => Path.GetRelativePath(directory, item).Replace('\\', '/'))
            .Order(StringComparer.Ordinal).ToArray();
    }

    public string NewFolder(string folder, string name)
    {
        Workspace.CheckName(name);
        var key = InFolder(folder, name);
        Directory.CreateDirectory(TextureFile(key));
        return key;
    }

    public static string InFolder(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;

    public static bool IsMaterial(string key) => key.EndsWith(MaterialExtension, StringComparison.OrdinalIgnoreCase);
    public static bool IsPrefab(string key) => key.EndsWith(PrefabAssets.Extension, StringComparison.OrdinalIgnoreCase);
    public static bool IsPreset(string key) => key.EndsWith(PresetExtension, StringComparison.OrdinalIgnoreCase);
    public static bool IsModel(string key) => Importers.Find(key) is ModelImporter;
    public static bool IsVideo(string key) => Path.GetExtension(key).ToLowerInvariant() is ".mp4" or ".webm" or ".mov" or ".mkv";
    public static bool IsShader(string key) => Path.GetExtension(key).ToLowerInvariant() is ".glsl" or ".vert" or ".frag" or ".comp" or ".wgsl";
    private static bool IsProjectAsset(string key) => CanImport(key) || IsMaterial(key) || IsPrefab(key) || IsPreset(key) || IsInputMap(key) || IsTileset(key) || IsSurfaceType(key) || IsWeatherProfile(key) || IsAnimatorController(key) || IsSpriteRig(key) || IsFracture(key) || IsRagdoll(key) || IsAvatar(key) || IsDialogue(key) || IsSubtitleTrack(key) || IsGraph(key);
    public static bool CanImport(string key) => IsModel(key) || IsImage(key) || IsSkybox(key) || IsVideo(key) || IsShader(key)
        || IsAudio(key) || IsLightProfile(key) || IsFont(key) || IsStringTable(key) || Path.GetExtension(key).ToLowerInvariant() is ".raw";

    public SurfaceSettings ReadMaterial(string key)
    {
        if (!IsMaterial(key)) throw new ArgumentException($"Expected an Assets path ending in {MaterialExtension}.");
        if (HasPackedNative(key)) return ((MaterialAsset)LoadImported(key)).Surface;
        var settings = ReadInherited(key.Replace('\\', '/'), []);
        if (pack is null) ValidateMaterial(settings);
        return settings;
    }

    /// <summary>Checks the settings and the images, which it reads.</summary>
    internal void ValidateMaterial(SurfaceSettings settings)
    {
        ValidateValues(settings);
        ValidateShaderParameters(null, settings.ShaderParameters);
        if (settings.ToonRamp is { } ramp) ValidateImage(ramp, singleRow: true);
        foreach (var key in new[] { settings.Albedo, settings.NormalMap, settings.MetallicRoughnessMap,
                     settings.OcclusionMap, settings.EmissiveMap, settings.ClearCoatNormalMap, settings.HeightMap }.OfType<string>().Distinct())
            ValidateImage(key);
    }

    internal static void ValidateValues(SurfaceSettings settings)
    {
        if (!Enum.IsDefined(settings.AlphaMode)) throw new ArgumentException("Unknown alpha mode.");
        Color(settings.BaseColor, "baseColor");
        Color(new Vector4(settings.EmissiveColor, 1), "emissiveColor");
        Range(settings.Metallic, "metallic", 0, 1);
        Range(settings.Roughness, "roughness", 0, 1);
        Range(settings.AlphaCutoff, "alphaCutoff", 0, 1);
        Range(settings.NormalStrength, "normalStrength", 0);
        Range(settings.OcclusionStrength, "occlusionStrength", 0, 1);
        if (!Enum.IsDefined(settings.Projection)) throw new ArgumentException("Unknown texture projection.");
        Range(settings.TriplanarScale, "triplanarScale", 0.001f);
        Range(settings.TriplanarSharpness, "triplanarSharpness", 1, TextureMapping.MaxSharpness);
        foreach (var (name, uv) in new[] { ("uv", settings.BaseUv), ("normalUv", settings.OwnNormalUv ?? UvTransform.Identity) })
        {
            Finite(uv.Tiling, name + "Tiling");
            Finite(uv.Offset, name + "Offset");
            Finite(uv.Scroll, name + "Scroll");
            Range(uv.Rotation, name + "Rotation", float.MinValue);
        }
        if (settings.Layers is { } layers)
        {
            Range(layers.ClearCoat, "clear coat", 0, 1);
            Range(layers.ClearCoatRoughness, "clear coat roughness", 0, 1);
            Range(layers.ClearCoatNormalStrength, "clear coat normal strength", 0);
            Color(new Vector4(layers.SheenColor, 1), "sheen color");
            Range(layers.SheenRoughness, "sheen roughness", 0, 1);
            Range(layers.Anisotropy, "anisotropy", -1, 1);
            Range(layers.AnisotropyRotation, "anisotropy rotation", float.MinValue);
            Range(layers.Transmission, "transmission", 0, 1);
            Range(layers.Thickness, "thickness", 0);
            Range(layers.IndexOfRefraction, "index of refraction", 1, 4);
            Color(new Vector4(layers.AttenuationColor, 1), "attenuation color");
            Range(layers.AttenuationDistance, "attenuation distance", 0.0001f);
            Range(layers.Iridescence, "iridescence", 0, 1);
            Range(layers.IridescenceIndexOfRefraction, "film index of refraction", 1, 4);
            Range(layers.IridescenceThicknessMinimum, "minimum film thickness", 0);
            Range(layers.IridescenceThicknessMaximum, "maximum film thickness", 0);
        }
        if (!Enum.IsDefined(settings.ShadingModel)) throw new ArgumentException("Unknown shading model.");
        Range(settings.ToonBands, "toonBands", 2, 16);
        Range(settings.ToonShadowThreshold, "toonShadowThreshold", 0, 1);
        Range(settings.ToonSpecularStrength, "toonSpecularStrength", 0);
        Range(settings.ToonRimStrength, "toonRimStrength", 0);
        Range(settings.OutlineWidth, "outlineWidth", 0, 12);
        Color(new Vector4(settings.OutlineColor, 1), "outlineColor");
        if (!Enum.IsDefined(settings.DisplacementMode)) throw new ArgumentException("Unknown displacement mode.");
        Range(settings.HeightScale, "heightScale", 0);
        Range(settings.HeightMidLevel, "heightMidLevel", 0, 1);
        Range(settings.MaxTessellationFactor, "maxTessellationFactor", 1, DisplacementSettings.HardwareMaxFactor);
        if (settings.Shader is { } shader && !IsShaderAsset(shader)) throw new ArgumentException($"A custom shader is an Assets path ending in {ShaderAsset.Extension}, not '{shader}'.");
    }

    private static void Color(Vector4 color, string name)
    {
        Range(color.X, name, 0);
        Range(color.Y, name, 0);
        Range(color.Z, name, 0);
        Range(color.W, name, 0, 1);
    }

    private static void Finite(Vector2 value, string name)
    {
        Range(value.X, name, float.MinValue);
        Range(value.Y, name, float.MinValue);
    }

    private static void Range(float value, string name, float minimum, float maximum = float.MaxValue)
    {
        if (!float.IsFinite(value) || value < minimum || value > maximum)
            throw new ArgumentException($"{name} is outside the supported range [{minimum}, {maximum}].");
    }

    public void WriteMaterial(string key, SurfaceSettings settings, bool overwrite)
    {
        if (!IsMaterial(key)) throw new ArgumentException($"Expected an Assets path ending in {MaterialExtension}.");
        var resolved = InheritMaterial(key.Replace('\\', '/'), settings);
        ValidateMaterial(resolved);
        ValidateShaderParameters(resolved.Shader, settings.ShaderParameters, overwrite && File.Exists(TextureFile(key)) ? ReadMaterial(key, out _).ShaderParameters : null);
        Workspace.Write(TextureFile(key), MaterialDocument(settings).ToJsonString(Workspace.Json), overwrite);
        _ = Metadata(key);
    }

    public void AssignMaterial(Node node, string? key)
    {
        if (node.Components?.MeshRenderer is not { } renderer) throw new ArgumentException("Select a node with a Mesh Renderer.");
        if (key is not null) ReadMaterial(key);
        var material = key is not null ? MaterialAssets.Prefix + key
            : renderer.Mesh?.StartsWith("glb:", StringComparison.Ordinal) == true ? renderer.Mesh
            : renderer.Mesh is not null ? "builtin:Default" : null;
        node.Components = node.Components with
        {
            MeshRenderer = renderer with { Material = material },
            Surface = key is null ? node.Components.Surface : null,
        };
    }

    public AssetImportSettings ImportSettings(string key)
    {
        var meta = CheckedPath(key + MetaExtension);
        if (File.Exists(meta)) return ReadMeta(meta).Settings;
        var path = TextureFile(key + ImportExtension);
        return File.Exists(path) ? JsonSerializer.Deserialize<AssetImportSettings>(Workspace.Read(path), Workspace.Json)
            ?? throw new InvalidDataException($"Invalid import settings for '{key}'.") : new();
    }

    public void SetImportSettings(string key, AssetImportSettings settings)
    {
        if (!CanImport(key) || !File.Exists(TextureFile(key))) throw new FileNotFoundException($"Imported asset '{key}' was not found.");
        ValidateImportSettings(key, settings);
        // A replacement that went missing since is in the Problems list, and must not keep the other settings from being saved.
        var remap = Metadata(key).Settings.Model?.MaterialRemap;
        foreach (var (name, material) in settings.Model?.MaterialRemap ?? [])
            if (remap?.GetValueOrDefault(name) != material) ReadMaterial(material);
        lock (_metadataLock)
        {
            var meta = Metadata(key);
            if (HasNativeAsset(key)) Cook(key, BuildAssetKind.Native, pending: settings);
            Workspace.Write(CheckedPath(key + MetaExtension), JsonSerializer.Serialize(meta with { Settings = settings }, Workspace.Json));
        }
    }

    /// <summary>Checks the settings against the type of <paramref name="key"/>, without reading any file.</summary>
    internal static void ValidateImportSettings(string key, AssetImportSettings settings)
    {
        if ((settings.Srgb is not null || settings.Lossless || settings.NormalMap) && !IsRasterImage(key) && !IsAtlas(key))
            throw new ArgumentException("Color space and encoding are raster settings.");
        if (settings.Sprites is { } sprites)
        {
            if (!IsRasterImage(key)) throw new ArgumentException("Sprite slicing is a setting of PNG, JPEG, TGA and BMP images.");
            sprites.Validate();
        }
        if (settings.Sampling != TextureSampling.Default && !IsImage(key))
            throw new ArgumentException("Filter, wrap and mipmaps are image settings.");
        if (!Enum.IsDefined(settings.Filter) || !Enum.IsDefined(settings.Wrap)) throw new ArgumentException("Choose a listed filter and wrap mode.");
        if (settings.Streaming is { } streaming && streaming != TextureStreamingSettings.Default)
        {
            if (!IsImage(key)) throw new ArgumentException("Texture streaming is an image setting.");
            streaming.Validate();
        }
        if (settings.Model is { } model)
        {
            if (!IsModel(key)) throw new ArgumentException("Model settings are for glTF, GLB and OBJ files.");
            model.Validate();
        }
        if (settings.WebMaxSize is { } size && (size is < 0 or > 16384 || !IsImage(key) && !IsModel(key)))
            throw new ArgumentException("The web size is an image or model setting from 0 (full size) to 16384 texels.");
    }

    /// <param name="model">How to import a model. Null takes <see cref="ModelImportSettings.ForNewFiles"/>.</param>
    public string ImportFile(string source, string folder = "", string? name = null, bool heightmap = false, ModelImportSettings? model = null)
    {
        source = Path.GetFullPath(source);
        name ??= Path.GetFileNameWithoutExtension(source);
        if (name.Length > 120 || name != name.Trim() || name.EndsWith('.') || name.Any(char.IsControl))
            throw new ArgumentException("Expected an asset name of up to 120 printable characters.");
        CheckFileSegment(name);
        var key = InFolder(folder, name + Path.GetExtension(source).ToLowerInvariant());
        if (File.Exists(CheckedPath(key)))
            throw new IOException($"'{key}' is already in Assets. Use Reimport to replace it, or import into another folder.");
        var bytes = ValidateImport(source, key, heightmap);
        var meta = CheckedPath(key + MetaExtension);
        var hadMeta = File.Exists(meta);
        var added = CopyDependencies(source, key);
        try
        {
            CopyAsset(key, bytes);
            added.Add(CheckedPath(key));
            SetImportSettings(key, new(Source: source, Heightmap: heightmap) { Model = model ?? NewModel(key) });
        }
        catch
        {
            foreach (var file in added) File.Delete(file);
            if (!hadMeta && added.Contains(CheckedPath(key))) File.Delete(meta);
            throw;
        }
        return key;
    }

    private static ModelImportSettings? NewModel(string key) => IsModel(key) ? ModelImportSettings.ForNewFiles : null;

    /// <summary>
    /// Takes the file and those it names again, with the settings it has. A model that never had any gets those of a new one.
    /// When the new version does not import, every file goes back to what it was.
    /// </summary>
    public void Reimport(string key, string? source = null)
    {
        key = key.Replace('\\', '/');
        if (!File.Exists(TextureFile(key))) throw new FileNotFoundException($"Imported asset '{key}' was not found.");
        var settings = ImportSettings(key);
        var path = source ?? settings.Source ?? throw new ArgumentException("Supply the original file path.");
        path = Path.GetFullPath(path);
        var bytes = ValidateImport(path, key, settings.Heightmap);
        var replaced = new Dictionary<string, byte[]> { [key] = ReadBytes(key) };
        List<string> added = [];
        try
        {
            added = CopyDependencies(path, key, replaced: replaced);
            CopyAsset(key, bytes, overwrite: true);
            SetImportSettings(key, settings with { Source = path, Model = settings.Model ?? NewModel(key) });
        }
        catch
        {
            foreach (var (file, before) in replaced) CopyAsset(file, before, overwrite: true);
            foreach (var file in added) File.Delete(file);
            throw;
        }
    }

    private static byte[] ValidateImport(string source, string key, bool heightmap)
    {
        var extension = Path.GetExtension(key).ToLowerInvariant();
        if (!CanImport(key) || !extension.Equals(Path.GetExtension(source), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Use a supported model, image, sound, video, shader, IES light profile, font, string table or RAW with the asset's extension.");
        var bytes = File.ReadAllBytes(source);
        if (heightmap || extension == ".raw") _ = DecodeHeightmap(bytes, extension, out _);
        else if (IsCompressedAudio(key)) CheckSound(source);
        else if (IsLightProfile(key)) _ = LightProfile.Load(new MemoryStream(bytes));
        else if (IsFont(key)) _ = new FontFace(bytes, key);
        else if (IsStringTable(key)) _ = StringTable.Parse(key, new StreamReader(new MemoryStream(bytes)).ReadToEnd());
        else if (!IsVideo(key) && !IsShader(key)) _ = Importers.Import(source, new ImportRecipe(Lossless: true));
        return bytes;
    }

    /// <param name="replaced">Lets the copy overwrite the files of <paramref name="key"/> and receives what they held. Null refuses a file with other content.</param>
    private List<string> CopyDependencies(string source, string key, IEnumerable<string>? dependencies = null, Dictionary<string, byte[]>? replaced = null)
    {
        var copied = new List<string>();
        var sourceFolder = Path.GetDirectoryName(source)!;
        var targetFolder = Path.GetDirectoryName(CheckedPath(key))!;
        try
        {
            foreach (var dependency in (dependencies ?? Importers.Find(source)?.Dependencies(source) ?? []).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var target = Path.Combine(targetFolder, Path.GetRelativePath(sourceFolder, dependency));
                var relative = Path.GetRelativePath(directory, target).Replace('\\', '/');
                target = CheckedPath(relative);
                if (File.Exists(target))
                {
                    var (bytes, before) = (File.ReadAllBytes(dependency), File.ReadAllBytes(target));
                    if (bytes.AsSpan().SequenceEqual(before)) continue;
                    if (replaced is null) throw new IOException($"Dependency '{relative}' already exists with different content. Update it in Assets first.");
                    if (ModelUsers(relative, except: key).FirstOrDefault() is { } other)
                        throw new IOException($"'{other}' uses '{relative}' too, and the new version has different content. Update it in Assets first.");
                    replaced.TryAdd(relative, before);
                    CopyAsset(relative, bytes, overwrite: true);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                CopyAsset(relative, File.ReadAllBytes(dependency));
                copied.Add(target);
            }
            return copied;
        }
        catch
        {
            foreach (var file in copied) File.Delete(file);
            throw;
        }
    }

    public string[] ListImages() => Directory.EnumerateFiles(directory, "*", Recursive)
        .Select(file => Path.GetRelativePath(directory, file).Replace('\\', '/'))
        .Where(file => IsImage(file) || IsSkybox(file))
        .Order(StringComparer.Ordinal).ToArray();

    public string[] ListAudio() => Directory.EnumerateFiles(directory, "*", Recursive).Where(IsAudio)
        .Select(file => Path.GetRelativePath(directory, file).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();

    public string[] ListHeightmaps() => Directory.EnumerateFiles(directory, "*.raw", Recursive)
        .Select(file => Path.GetRelativePath(directory, file).Replace('\\', '/'))
        .Concat(ListImages().Where(file => file.EndsWith(".png", StringComparison.OrdinalIgnoreCase)))
        .Order(StringComparer.Ordinal).ToArray();

    public string Import(string source, string? name)
    {
        if (!IsModel(source))
            throw new ArgumentException("Import expects a glTF, GLB or OBJ model.");
        name ??= Path.GetFileNameWithoutExtension(source);
        Workspace.CheckName(name);
        return ImportFile(source, name: name);
    }

    public string ImportImage(string source, string? name)
    {
        var hdr = IsSkybox(source);
        if (!hdr && !IsImage(source)) throw new ArgumentException("Expected a PNG, JPEG, TGA, BMP, KTX2 or Radiance HDR image.");
        name ??= Path.GetFileNameWithoutExtension(source);
        Workspace.CheckName(name);
        return ImportFile(source, name: name);
    }

    public string ImportAudio(string source, string? name)
    {
        if (!IsAudio(source)) throw new ArgumentException("Expected a 16-bit PCM WAV, OGG, MP3, FLAC, Opus or M4A file.");
        name ??= Path.GetFileNameWithoutExtension(source);
        Workspace.CheckName(name);
        return ImportFile(source, name: name);
    }

    public PcmData ReadAudio(string key)
    {
        if (!IsWav(key)) throw new ArgumentException($"'{key}' cannot be loaded whole; only a 16-bit PCM WAV can. Stream it instead.");
        return pack is null || HasPackedNative(key) ? ((AudioAsset)LoadImported(key)).Pcm : WavFile.Parse(ReadBytes(key));
    }

    public string ImportHeightmap(string source, string? name)
    {
        name ??= Path.GetFileNameWithoutExtension(source);
        Workspace.CheckName(name);
        return ImportFile(source, name: name, heightmap: true);
    }

    public float[] ReadHeightmap(string key, out int samples)
    {
        if (pack is not null && !HasPackedNative(key, BuildAssetKind.Heightmap))
            return DecodeHeightmap(ReadBytes(key), Path.GetExtension(key).ToLowerInvariant(), out samples);
        var heightmap = (HeightmapAsset)ReadNative(key, BuildAssetKind.Heightmap);
        samples = heightmap.Size;
        return heightmap.Heights;
    }

    public TerrainStamp ReadStamp(string key)
    {
        var heights = ReadHeightmap(key, out var samples);
        return new(heights, samples);
    }

    /// <summary>Whether a file is a heightmap: RAW, or a PNG imported as one.</summary>
    public bool IsHeightmap(string key) => key.EndsWith(".raw", StringComparison.OrdinalIgnoreCase) || ImportSettings(key).Heightmap;

    public byte[] ReadBytes(string key)
    {
        using var source = Open(key);
        using var bytes = new MemoryStream();
        source.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static float[] DecodeHeightmap(byte[] bytes, string extension, out int samples)
    {
        switch (extension)
        {
            case ".raw": return HeightmapLoader.DecodeRaw16(bytes, out samples);
            case ".png": return HeightmapLoader.DecodePng(bytes, out samples);
            default: throw new ArgumentException("Expected a grayscale PNG or 16-bit RAW heightmap.");
        }
    }

    /// <summary>The images of a terrain layer, all at the size of the largest.</summary>
    public TerrainLayer ReadLayer(LandscapeLayer layer, int index)
    {
        return TerrainLayerImages.Read(layer, index, key =>
        {
            using var stream = OpenPixels(key);
            var image = CookedTexture.ReadImage(stream);
            return (image.Data, image.Width, image.Height);
        });
    }

    public byte[] PaintPixels(SurfacePaintSettings settings, string? defaultSource)
    {
        var side = settings.Resolution;
        var pixels = new byte[checked(side * side * 4)];
        var color = settings.Background;
        if ((settings.Source ?? defaultSource) is { } key)
        {
            using var stream = OpenPixels(key);
            var image = CookedTexture.ReadImage(stream);
            for (var y = 0; y < side; y++)
                for (var x = 0; x < side; x++)
                    image.Data.AsSpan((y * image.Height / side * image.Width + x * image.Width / side) * 4, 4)
                        .CopyTo(pixels.AsSpan((y * side + x) * 4, 4));
            return pixels;
        }
        static byte Encode(float x) => (byte)MathF.Round(Math.Clamp(x <= 0.0031308f ? 12.92f * x
            : 1.055f * MathF.Pow(x, 1 / 2.4f) - 0.055f, 0, 1) * 255);
        byte[] rgba = [Encode(color.X), Encode(color.Y), Encode(color.Z), (byte)MathF.Round(color.W * 255)];
        for (var index = 0; index < pixels.Length; index += 4) rgba.CopyTo(pixels, index);
        return pixels;
    }

    private string CopyAsset(string target, byte[] bytes, bool overwrite = false)
    {
        var path = TextureFile(target);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite);
        }
        finally { File.Delete(temp); }
        return target;
    }

    public static bool IsSkybox(string path) => Path.GetExtension(path).Equals(".hdr", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="path"/> imports as a 2D texture.</summary>
    public static bool IsImage(string path) => IsRasterImage(path) || IsKtx2(path) || IsAtlas(path);

    public static bool IsAtlas(string path) => Path.GetExtension(path).Equals(SpriteAtlas.Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Creates or replaces an atlas file and imports it. A new one starts with the settings of pixel art.</summary>
    public void WriteAtlas(string key, SpriteAtlas atlas, bool overwrite)
    {
        if (!IsAtlas(key)) throw new ArgumentException($"Expected an Assets path ending in {SpriteAtlas.Extension}.");
        atlas.Validate();
        var path = CheckedPath(key);
        var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        Workspace.Write(path, JsonSerializer.Serialize(atlas, SpriteAtlas.Json), overwrite);
        try
        {
            SetImportSettings(key, previous is null && !File.Exists(path + MetaExtension)
                ? new(Lossless: true, Filter: TextureFilter.Point, Wrap: TextureWrap.Clamp, Mipmaps: false) : ImportSettings(key));
        }
        catch
        {
            if (previous is not null) File.WriteAllBytes(path, previous);
            else
            {
                File.Delete(path);
                File.Delete(path + MetaExtension);
            }
            throw;
        }
    }

    public SpriteAtlas ReadAtlas(string key) => SpriteAtlas.Read(CheckedPath(key));

    /// <summary>The named regions of an image as it is imported now, or null when it has none.</summary>
    public SpriteSheet? ReadSprites(string key)
    {
        using var stream = OpenTexture(key, PreferredSrgb(key));
        if (stream is null) return null;
        if (!stream.CanSeek) return CookedTexture.ReadData(stream, out _)?.Sprites;
        // The regions lie before the pixels, which nobody needs here.
        var start = stream.Position;
        if (CookedTexture.ReadLayout(stream) is { } layout) return layout.Sprites;
        stream.Position = start;
        return CookedTexture.ReadData(stream, out _)?.Sprites;
    }

    public static bool IsRasterImage(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".tga" or ".bmp";

    public static bool IsKtx2(string path) => Path.GetExtension(path).Equals(".ktx2", StringComparison.OrdinalIgnoreCase);

    public void ValidateImage(string key, bool singleRow = false)
    {
        if (!FirstCheck(singleRow ? $"row {key}" : $"image {key}")) return;
        if (!IsImage(key)) throw new ArgumentException("Expected a PNG, JPEG, TGA, BMP or KTX2 image or an atlas in Assets.");
        if (IsAtlas(key))
        {
            _ = LoadImported(key);
            if (singleRow) throw new ArgumentException("A toon ramp must be a one-row image.");
            return;
        }
        using var stream = Open(key);
        int height = IsKtx2(key) ? CookedTexture.ReadData(stream).Height : CookedTexture.ReadImage(stream).Height;
        if (singleRow && height != 1) throw new ArgumentException("A toon ramp must be a one-row image.");
    }

    [ThreadStatic] private static HashSet<string>? _checkedFiles;

    /// <summary>Until it is disposed, this thread reads each file it checks once, however many nodes use it.</summary>
    internal static CheckScope CheckFilesOnce() => new(_checkedFiles ??= []);

    /// <summary>Whether a file still has to be read for a check: always outside <see cref="CheckFilesOnce"/>.</summary>
    internal static bool FirstCheck(string file) => _checkedFiles?.Add(file) ?? true;

    internal readonly struct CheckScope(HashSet<string> files) : IDisposable
    {
        public void Dispose()
        {
            if (_checkedFiles == files) _checkedFiles = null;
        }
    }

    /// <summary>Checks that an image has the layout of a colour table (<see cref="ColorLut"/>).</summary>
    public void ValidateColorTable(string key)
    {
        ValidateImage(key);
        var (width, height) = (0, 0);
        if (!IsAtlas(key))
        {
            using var stream = Open(key);
            if (IsKtx2(key)) (width, height) = CookedTexture.ReadData(stream) is var data ? (data.Width, data.Height) : default;
            else (width, height) = CookedTexture.ReadImage(stream) is var image ? (image.Width, image.Height) : default;
        }
        if (ColorLut.Size(width, height) == 0) throw new ArgumentException($"'{key}' is not a color table. {ColorLut.Layout}");
    }

    internal Stream OpenPixels(string key) =>
        pack is null || HasPackedNative(key, BuildAssetKind.Pixels)
            ? ((TextureAsset)ReadNative(key, BuildAssetKind.Pixels)).Open() : Open(key);

    internal HdrImage ReadHdr(string key)
    {
        if (pack is null || HasPackedNative(key)) return ((HdrTextureAsset)LoadImported(key)).Image;
        using var stream = Open(key);
        return HdrImage.Read(stream);
    }

    public void ValidateSkybox(string key)
    {
        if (!IsSkybox(key)) throw new ArgumentException("Expected a Radiance .hdr skybox in Assets.");
        _ = ReadHdr(key);
    }

    public CubeTexture LoadCube(string key)
    {
        var faces = key.Split(';');
        if (faces.Length != CubeTexture.FaceCount || !faces.All(IsImage))
            throw new ArgumentException("A point cookie requires six square image files in Assets.");
        var texture = CubeTexture.FromImages(faces, OpenPixels);
        texture.Key = key;
        return texture;
    }

    /// <summary>
    /// Adds the model as a node hierarchy with a Mesh Renderer per primitive. A model with skins or clips also gets an
    /// Animator on its group node, playing the first clip.
    /// </summary>
    public Node Instantiate(Scene scene, string asset, Guid? parent = null)
    {
        var data = Read(asset);
        var group = ModelHierarchy.CreateHierarchy(data, asset);
        ModelComponents.Add(data, group);
        if (data.Skins.Count != 0 || data.Animations.Count != 0)
            group.Components = (group.Components ?? new()) with { Animator = ModelComponents.Animator(data, asset) };
        return SceneEditing.Find(scene, parent).Add(group);
    }

    public ImportedModel Read(string asset)
    {
        // A sprite rig has bones and clips too, for what plays them.
        if (IsSpriteRig(asset)) return SpriteRigModel.Of(ReadSpriteRig(asset));
        if (!IsModel(asset)) throw new ArgumentException("Expected a glTF, GLB or OBJ asset name.");
        if (pack is null || HasPackedNative(asset)) return ((ModelAsset)LoadImported(asset)).Model;
        using var cooked = pack.Open(ModelEntry(asset));
        return CookedDocument.ReadModel(cooked) with { Name = Path.GetFileNameWithoutExtension(asset) };
    }

    internal static void CheckFileSegment(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(['/', '\\', ':', '#']) >= 0
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("Expected a file name relative to Assets/.");
    }

    public static string ModelEntry(string key) => PackageEntries.ModelEntry(key);

    public static string TextureEntry(string key, bool srgb, bool normal) => PackageEntries.TextureEntry(key, srgb, normal);

    public bool ContainsRaw(string key) => pack is null ? File.Exists(CheckedPath(key)) : pack.Contains(RawEntry(key));

    /// <summary>The prefab a script spawns: from the project, or as the export resolved it into the game package.</summary>
    /// <exception cref="FileNotFoundException">There is no such prefab.</exception>
    public Node ReadPrefab(string key)
    {
        if (pack is null)
            return File.Exists(CheckedPath(key)) ? new PrefabAssets(this).ReadSpawnable(key)
                : throw new FileNotFoundException($"There is no prefab '{key}' under Assets/.", key);
        var entry = PlayerPackage.PrefabEntry(key);
        if (!pack.Contains(entry)) throw new FileNotFoundException(PlayerPackage.MissingPrefab(key), key);
        using var data = pack.Open(entry);
        return SceneDocument.ReadPrefab(data);
    }

    public Stream Open(string key)
    {
        var path = CheckedPath(key);
        return pack is null ? File.OpenRead(path) : pack.Open(RawEntry(key));
    }

    private static string RawEntry(string key) => PackageEntries.RawEntry(key);

    public bool PreferredSrgb(string key)
    {
        if (pack is not null)
            return HasPackedNative(key) && IsImage(key) ? ((TextureAsset)LoadImported(key)).Describe().Srgb
                : pack.Contains(TextureEntry(key, true, false)) || !pack.Contains(TextureEntry(key, false, false));
        if (IsKtx2(key) && ContainsRaw(key)) return ((TextureAsset)LoadImported(key)).Describe().Srgb;
        var settings = ImportSettings(key);
        return !settings.NormalMap && (settings.Srgb ?? true);
    }

    /// <summary>An image cooked as a KTX2 file, or as it is without one, from its position on.</summary>
    public Stream? OpenTexture(string key, bool srgb, bool normal = false) => TextureOpener(key, srgb, normal)?.Invoke();

    /// <summary>
    /// Opens the texture as <see cref="OpenTexture"/> does, as often as it is called and from any thread; null when there is
    /// none. It keeps to the file there is now, so a texture that streams never mixes two imports.
    /// </summary>
    public Func<Stream>? TextureOpener(string key, bool srgb, bool normal = false)
    {
        var path = CheckedPath(key);
        var kind = normal ? BuildAssetKind.Normal : srgb ? BuildAssetKind.Color : BuildAssetKind.Linear;
        if ((pack is null && File.Exists(path) && IsImage(key)) || HasPackedNative(key, kind))
            return Native(kind);
        if (HasPackedNative(key) && IsImage(key)) return Native(BuildAssetKind.Native);
        var entry = TextureEntry(key, srgb, normal);
        if (pack?.Contains(entry) == true) return () => pack.Open(entry);
        if (pack is null ? !File.Exists(path) : !pack.Contains(RawEntry(key))) return null;
        return () => Open(key);

        Func<Stream> Native(BuildAssetKind kind)
        {
            var file = pack is null ? Cook(key, kind) : null;
            return () =>
            {
                var stream = file is not null ? File.OpenRead(file) : pack!.Open(NativeEntry(key, kind));
                try
                {
                    NativeAssetFile.SkipToTexture(stream);
                    return stream;
                }
                catch
                {
                    stream.Dispose();
                    throw;
                }
            };
        }
    }

    public string TextureFile(string key)
    {
        var path = CheckedPath(key);
        if (pack is null || !pack.Contains(RawEntry(key))) return path;
        lock (pack)
        {
            if (File.Exists(path)) return path;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            try
            {
                using (var input = pack.Open(RawEntry(key)))
                using (var output = File.Create(temp)) input.CopyTo(output);
                File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }
        return path;
    }

    private string CheckedPath(string key)
    {
        var path = directory;
        foreach (var segment in key.Replace('\\', '/').Split('/'))
        {
            CheckFileSegment(segment);
            path = Path.Combine(path, segment);
            if (Path.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new ArgumentException("Asset paths cannot traverse reparse points.");
        }
        return path;
    }

}

internal sealed class SceneGraphics(ProjectAssets assets, GraphicsDevice device, Renderer renderer,
    SceneGraphics? sharedMaterialOwner = null) : IDisposable
{
    private readonly Dictionary<string, Model> _models = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Mesh> _primitives = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Material> _materials = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (SurfaceSettings Settings, Material Material)> _sharedMaterials =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly Dictionary<(string Key, bool Srgb, bool Normal), Texture> _textures = [];
    private readonly Dictionary<SurfaceSettings, Material> _surfaces = [];
    private readonly Dictionary<string, Mesh?> _splineMeshes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CubeTexture> _cubes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Tileset> _tilesets = new(StringComparer.Ordinal);
    // One for all scenes of a game: a view takes only so many different profiles, and tells them apart by their object.
    private readonly Func<string, LightProfile> _profiles = sharedMaterialOwner?._profiles ?? LightProfile.Cached(assets.Open);
    private Func<string, AnimatorController> _controllers = AnimatorController.Cached(assets.Open);
    private Func<string, SpriteRigAsset> _spriteRigs = SpriteRigAsset.Cached(assets.Open);
    private readonly Dictionary<string, EnvironmentMap> _skyboxes = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<Node, AnimatorBinding> _instances = new();
    private readonly Dictionary<string, ImportedModel> _imported = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<Node, PaintBinding> _paintBindings = new();
    private readonly HashSet<PaintBinding> _paintResources = [];
    private Scene? _terrainOwner;
    private LandscapeSettings? _landscape;
    private Terrain? _terrain;
    private Texture? _white;

    private sealed record AnimatorBinding(ImportedModel Model, ModelInstance Instance);
    private sealed class PaintBinding(SurfacePaintSettings paint, SurfaceSettings surface, DynamicTexture texture, Material material) : IDisposable
    {
        public SurfacePaintSettings Paint { get; set; } = paint;
        public SurfaceSettings Surface { get; } = surface;
        public DynamicTexture Texture { get; } = texture;
        public Material Material { get; } = material;
        public void Dispose()
        {
            Material.Dispose();
            Texture.Dispose();
        }
    }

    /// <summary>Reads the animator controllers again the next time a scene is bound, after one was saved.</summary>
    public void ForgetAnimatorControllers() => _controllers = AnimatorController.Cached(assets.Open);

    /// <summary>As <see cref="ForgetAnimatorControllers"/>, for sprite rigs.</summary>
    public void ForgetSpriteRigs() => _spriteRigs = SpriteRigAsset.Cached(assets.Open);

    public Scene Clone(Scene scene)
    {
        var clone = Workspace.Decode(SceneSerializer.Save(scene));
        Bind(clone);
        return clone;
    }

    public void Bind(Scene scene)
    {
        scene.ResolveSceneTexture = ResolveSceneTexture;
        scene.ResolveLinearSceneTexture = key => ResolveTexture(key, srgb: false);
        scene.ResolveShaderTexture = key => ResolveTexture(key);
        scene.ResolveSceneCube = ResolveCube;
        scene.ResolveTileset = ResolveTileset;
        scene.ResolveSceneProfile = _profiles;
        scene.ResolveSurfaceType = assets.ReadSurfaceType;
        scene.ResolveWeatherProfile = assets.ReadWeatherProfile;
        scene.ResolveFracture = assets.ReadFracture;
        scene.ResolveRagdoll = assets.ReadRagdoll;
        scene.ResolveAnimatorController = _controllers;
        scene.ResolveAnimationModel = ReadImported;
        scene.ResolveAvatar = assets.ReadAvatar;
        scene.ResolveSpriteRig = _spriteRigs;
        Bind(scene, [scene.Root]);
        BindSkybox(scene);
    }

    /// <summary>Resolves what objects just added to a bound scene draw, those below them included.</summary>
    public void Bind(Scene scene, IReadOnlyList<Node> added)
    {
        foreach (var node in added.SelectMany(SceneEditing.Traverse))
        {
            if (node.MeshRenderer is { } renderer) (renderer.Mesh, renderer.Material) = (MeshOf(node), MaterialOf(node));
            ApplyTexturePaint(node);
            if (node.Runtime.Light is { TextureKey: { } key } light)
            {
                if (light.Type == LightType.Point) light.CubeCookie = ResolveCube(key);
                else light.Cookie = ResolveTexture(key);
            }
        }
        // Skinned Mesh Renderers sit below their Animator, so bind once every mesh is resolved.
        foreach (var node in added.SelectMany(SceneEditing.Traverse)) BindAnimator(scene, node);
    }

    /// <summary>Resolves what nodes joining a running scene draw, leaving a mesh or material a script assigned.</summary>
    private void BindNodes(IReadOnlyList<Node> nodes)
    {
        foreach (var node in nodes)
        {
            if (node.MeshRenderer is { } renderer)
            {
                renderer.Mesh ??= MeshOf(node);
                renderer.Material ??= MaterialOf(node);
            }
            if (node.Components?.Paint is not null) ApplyTexturePaint(node);
        }
    }

    /// <summary>
    /// Draws a node of a running scene with what a tool changed on its components. What stayed as it was in
    /// <paramref name="before"/> keeps the mesh, material or image a script gave it.
    /// </summary>
    public void Refresh(Node node, NodeComponents? before)
    {
        var after = node.Components;
        if (node.MeshRenderer is { } renderer)
        {
            var surface = before?.Surface != after?.Surface;
            var added = before?.MeshRenderer is null;
            if (added || before?.MeshRenderer?.Mesh != after?.MeshRenderer?.Mesh || before?.Path != after?.Path) renderer.Mesh = MeshOf(node);
            if (added || surface || before?.MeshRenderer?.Material != after?.MeshRenderer?.Material) renderer.Material = MaterialOf(node);
            if (surface || before?.Paint != after?.Paint) ApplyTexturePaint(node);
        }
    }

    /// <summary>
    /// Gives a loaded material asset the values of <paramref name="settings"/>, so everything that draws it shows them. False when
    /// no scene has loaded it, or when the change needs the material to be made again: another shader, graph or parent, or
    /// another map other than the albedo on a material that has no parent.
    /// </summary>
    public bool TuneMaterial(string key, SurfaceSettings settings)
    {
        key = key.Replace('\\', '/');
        if (!_sharedMaterials.TryGetValue(key, out var loaded) || loaded.Settings.Parent != settings.Parent) return false;
        var (before, after) = (ProjectAssets.DescribeMaterial(loaded.Settings), ProjectAssets.DescribeMaterial(settings));
        var changed = MaterialProperties.None;
        foreach (var (field, property) in ProjectAssets.MaterialFields)
            if (!System.Text.Json.Nodes.JsonNode.DeepEquals(before[field], after[field])) changed |= property;
        var material = loaded.Material;
        if ((changed & (MaterialProperties.Graph | MaterialProperties.Shader)) != 0
            || (changed & MaterialProperties.AlphaMode) != 0 && material.Root is CustomMaterial) return false;
        if (material.Parent is null)
        {
            // The textures of a material of its own are bound together when it is made, except for the albedo.
            const MaterialProperties bound = MaterialProperties.NormalMap | MaterialProperties.MetallicRoughnessMap | MaterialProperties.OcclusionMap
                | MaterialProperties.EmissiveMap | MaterialProperties.HeightMap | MaterialProperties.ToonRamp | MaterialProperties.ClearCoatNormalMap;
            if ((changed & bound) != 0 || (changed & MaterialProperties.Albedo) != 0 && material.ReplaceAlbedo is null) return false;
            if ((changed & MaterialProperties.Albedo) != 0) material.SetAlbedo(AlbedoOf(settings));
            changed &= ~MaterialProperties.Albedo;
        }
        SetValues(material, settings, changed);
        material.Parameters?.Apply(settings.AllShaderParameters, name => ResolveTexture(name));
        _sharedMaterials[key] = (settings, material);
        return true;
    }

    private static bool GeneratesMesh(Node node) => node.Components is { Path.Geometry: not PathGeometry.None } or { Cable: not null };

    private Mesh? MeshOf(Node node) => node.Components?.Path is { Geometry: not PathGeometry.None } path ? ResolveSpline(path)
        : node.Components!.MeshRenderer!.Mesh is { } key ? ResolveMesh(key) : null;

    private Material? MaterialOf(Node node) => node.Components!.Surface is { } surface ? ResolveSurface(surface)
        : node.Components.MeshRenderer!.Material is { } key ? ResolveMaterial(key)
        : GeneratesMesh(node) ? ResolveMaterial("builtin:Default") : null;

    private Node ReadPrefab(string key)
    {
        var root = assets.ReadPrefab(key);
        foreach (var node in SceneEditing.Traverse(root))
            if (node.MeshRenderer is { } renderer) (renderer.Mesh, renderer.Material) = (MeshOf(node), MaterialOf(node));
        return root;
    }

    private Texture? ResolveSceneTexture(string key, bool normal) => ResolveTexture(key, srgb: !normal, normal: normal);

    private Tileset ResolveTileset(string key)
    {
        if (!_tilesets.TryGetValue(key, out var tileset)) _tilesets.Add(key, tileset = assets.ReadTileset(key));
        return tileset;
    }

    public ModelInstance? InstanceFor(Node node) => _instances.TryGetValue(node, out var binding) ? binding.Instance : null;
    public SceneRuntimeResources RuntimeResources => new()
    {
        AssetPath = assets.TextureFile,
        OpenAsset = assets.Open,
        ReadStamp = assets.ReadStamp,
        ShaderSource = assets.ShaderSource,
        TextureOpener = (key, srgb, normal) => assets.TextureOpener(key, srgb, normal)
            ?? throw new FileNotFoundException($"Texture '{key}' was not found."),
        ReadPcm = assets.ReadAudio,
        OpenAudioStream = assets.OpenAudioStream,
        LoadImported = assets.LoadImported,
        LoadImportedByGuid = assets.LoadImported,
        ResolveTexture = key => ResolveTexture(key),
        ResolveLinearTexture = key => ResolveTexture(key, srgb: false),
        ReadModel = ReadImported,
        ResolveMaterialAsset = ResolveAssetMaterial,
        ResolveMaterialKey = ResolveMaterial,
        ReadPrefab = ReadPrefab,
        SplitConvex = assets.SplitConvex,
        BindNodes = BindNodes,
        ReleaseNodes = ReleasePaint,
    };

    /// <summary>
    /// Poses the skins under an Animator at its start time, so the editor shows the clip it plays. Node transforms stay
    /// as authored; Play mode moves them.
    /// </summary>
    private void BindAnimator(Scene scene, Node node)
    {
        var settings = node.Components?.Animator;
        var model = settings is null ? null : settings.Asset is { } asset ? ReadImported(asset)
            : node.Runtime.SpriteRig is { } sprites && sprites.Load(scene.ResolveSpriteRig) ? SpriteRigModel.Of(sprites.Rig!) : null;
        if (_instances.TryGetValue(node, out var current) && !ReferenceEquals(current.Model, model))
        {
            current.Instance.Unbind();
            _instances.Remove(node);
            current = null;
        }
        if (model is null) return;
        if (current is null) _instances.Add(node, current = new(model, ModelInstance.Bind(model, node, animateNodes: false)));
        scene.CreateAnimator(settings!, current.Instance, report: false);
    }

    private ImportedModel ReadImported(string key) => _imported.TryGetValue(key, out var model) ? model : _imported[key] = assets.Read(key);

    /// <summary>Points the scene's skybox at the image its <see cref="SceneRendering.SkyboxKey"/> names.</summary>
    public void BindSkybox(Scene scene)
    {
        var rendering = scene.Rendering;
        rendering.Skybox = rendering.SkyboxKey is { } key ? ResolveSkybox(key) : null;
    }

    /// <param name="replaces">The scene this one is a restored copy of. Its terrain goes over and only what differs changes.</param>
    public void ApplyTerrain(Scene scene, Scene replaces)
    {
        if (ReferenceEquals(_terrainOwner, replaces)) _terrainOwner = scene;
        ApplyTerrain(scene);
    }

    /// <summary>Follows the splines of an edited scene that moved, and hides what its roads and rivers clear away. The editor calls it every frame.</summary>
    public void FollowTerrain(Scene scene)
    {
        ApplyTerrain(scene);
        var state = (scene, _terrain, _terrain?.Heightfield.BareVersion ?? 0, Node.Edits);
        if (_clearedFor == state) return;
        _clearedFor = state;
        SceneTerrain.ClearPlaced(scene, _terrain?.Heightfield, []);
    }

    private (Scene, Terrain?, int, long)? _clearedFor;

    public void ApplyTerrain(Scene scene)
    {
        var settings = scene.Landscape;
        if (ReferenceEquals(_terrainOwner, scene) && ReferenceEquals(_landscape, settings))
        {
            if (settings?.EditLayers is not null) _terrain?.Heightfield.Compose(settings.Sculpt, settings.EditLayers, scene, assets.ReadStamp);
            renderer.Terrain = _terrain;
            return;
        }
        if (ReferenceEquals(_terrainOwner, scene) && _terrain is { } terrain && _landscape is { } previous && settings is { } next
            && previous.SharesFoundation(next))
        {
            var oldBrushes = previous.Brushes ?? [];
            var brushList = next.Brushes ?? [];
            if (brushList.AsSpan().StartsWith(oldBrushes))
            {
                foreach (var brush in brushList.AsSpan(oldBrushes.Length)) LandscapeEditing.Paint(terrain, brush);
                var holes = terrain.Heightfield.Holes;
                var oldHoles = previous.Holes ?? [];
                var holeList = next.Holes ?? [];
                if (holeList.AsSpan().StartsWith(oldHoles))
                    foreach (var hole in holeList.AsSpan(oldHoles.Length)) holes.Apply(hole);
                else holes.Replace(holeList);
                terrain.Heightfield.Compose(next.Sculpt, next.EditLayers, scene, assets.ReadStamp);
                terrain.Grass = next.Grass;
                _landscape = next;
                renderer.Terrain = terrain;
                return;
            }
        }
        var replacement = settings is null ? null : new LandscapeEditing(assets).Create(device, settings, scene);
        var old = _terrain;
        renderer.Terrain = replacement;
        _terrain = replacement;
        _terrainOwner = scene;
        _landscape = settings;
        if (old is not null)
        {
            device.WaitIdle();
            old.Dispose();
        }
    }

    private Mesh? ResolveMesh(string key)
    {
        if (!key.StartsWith("builtin:", StringComparison.Ordinal)) return ResolvePart(key)?.MeshRenderer?.Mesh;
        if (_primitives.TryGetValue(key, out var primitive)) return primitive;
        return _primitives[key] = Mesh.Create(device, SceneEditing.PrimitiveMesh(key));
    }

    private Material? ResolveMaterial(string key)
    {
        if (key.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal))
            return ResolveSharedMaterial(key[MaterialAssets.Prefix.Length..]);
        if (!key.StartsWith("builtin:", StringComparison.Ordinal)) return ResolvePartMaterial(key);
        if (_materials.TryGetValue(key, out var material)) return material;
        var color = key switch
        {
            "builtin:Ground" => new Vector4(0.15f, 0.20f, 0.24f, 1),
            "builtin:Default" => new Vector4(0.16f, 0.60f, 0.77f, 1),
            _ => throw new InvalidDataException($"Unknown primitive material '{key}'."),
        };
        _white ??= Texture.SolidColor(device, Vector4.One);
        material = renderer.CreateMaterial(_white, color);
        material.Roughness = 0.7f;
        return _materials[key] = material;
    }

    /// <summary>The material asset at a path, or null where the project or package has none.</summary>
    private Material? ResolveAssetMaterial(string key) =>
        ProjectAssets.IsMaterial(key) && (assets.HasPackedNative(key) || assets.ContainsRaw(key)) ? ResolveSharedMaterial(key) : null;

    private Material ResolveSharedMaterial(string key) => ReadSharedMaterial(key).Material;

    private (SurfaceSettings Settings, Material Material) ReadSharedMaterial(string key)
    {
        if (sharedMaterialOwner is not null) return sharedMaterialOwner.ReadSharedMaterial(key);
        key = key.Replace('\\', '/');
        if (_sharedMaterials.TryGetValue(key, out var cached)) return cached;
        var settings = assets.ReadMaterial(key);
        // A package whose parent is missing still holds the instance's values resolved.
        var material = settings.Parent is { } parent && (assets.HasPackedNative(parent) || assets.ContainsRaw(parent))
            ? CreateInstance(settings, ReadSharedMaterial(parent).Material) : CreateSurface(settings);
        return _sharedMaterials[key] = (settings, material);
    }

    /// <summary>
    /// The node that draws a part of a model, or null when the model no longer has it: a reimport or a merged hierarchy can
    /// take a part away, and the rest of the scene still opens. The Problems list names the nodes that lost theirs.
    /// </summary>
    private Node? ResolvePart(string key)
    {
        if (!key.StartsWith("glb:", StringComparison.Ordinal)) return null;
        if (!ModelPartKey.TryParse(key, out var part)) throw new InvalidDataException($"Invalid GLB part key '{key}'.");
        return ReadModel(part.Asset).FindPart(part.Path);
    }

    private Material? ResolvePartMaterial(string key) =>
        ResolvePart(key) is { } node && ModelPartKey.TryParse(key, out var part) ? ReadModel(part.Asset).MaterialOf(node, part.Variant) : null;

    private Model ReadModel(string key)
    {
        if (_models.TryGetValue(key, out var model)) return model;
        return _models[key] = Model.Create(device, renderer, assets.Read(key), ResolveAssetMaterial);
    }

    public Texture? ResolveTexture(string key, bool? srgb = null, bool normal = false)
    {
        var color = srgb ?? assets.PreferredSrgb(key);
        if (_textures.TryGetValue((key, color, normal), out var texture)) return texture;
        if (assets.TextureOpener(key, color, normal) is not { } open) return null;
        using var stream = open();
        texture = Texture.FromStream(device, stream, color, key, key, reopen: open);
        return _textures[(key, color, normal)] = texture;
    }

    private Material ResolveSurface(SurfaceSettings surface)
    {
        if (_surfaces.TryGetValue(surface, out var material)) return material;
        return _surfaces[surface] = CreateSurface(surface);
    }

    /// <summary>
    /// The material of an instance asset, linked to its parent's so a change to that reaches it. A custom shader or surface
    /// graph compiles its blending in, so an instance that changes any of them gets a material of its own.
    /// </summary>
    private Material CreateInstance(SurfaceSettings surface, Material parent)
    {
        var owned = surface.Overridden;
        if ((owned & (MaterialProperties.Graph | MaterialProperties.Shader)) != 0 || (owned & MaterialProperties.AlphaMode) != 0 && parent.Root is CustomMaterial)
            return CreateSurface(surface);
        var instance = new Material(parent);
        SetValues(instance, surface, owned);
        instance.Parameters?.Apply(surface.ShaderParameters, key => ResolveTexture(key));
        return instance;
    }

    /// <summary>Sets the <paramref name="owned"/> properties of a material, maps included.</summary>
    private void SetValues(Material material, SurfaceSettings surface, MaterialProperties owned)
    {
        foreach (var (map, key) in new (MaterialProperties, string?)[]
        {
            (MaterialProperties.Albedo, surface.Albedo), (MaterialProperties.EmissiveMap, surface.EmissiveMap),
            (MaterialProperties.NormalMap, surface.NormalMap), (MaterialProperties.ClearCoatNormalMap, surface.ClearCoatNormalMap),
            (MaterialProperties.MetallicRoughnessMap, surface.MetallicRoughnessMap), (MaterialProperties.OcclusionMap, surface.OcclusionMap),
            (MaterialProperties.HeightMap, surface.HeightMap), (MaterialProperties.ToonRamp, surface.ToonRamp),
        })
            if ((owned & map) != 0)
                material.SetMap(map, map switch
                {
                    MaterialProperties.Albedo => AlbedoOf(surface),
                    MaterialProperties.EmissiveMap => key is null ? null : ResolveTexture(key),
                    MaterialProperties.NormalMap or MaterialProperties.ClearCoatNormalMap => NormalTexture(key),
                    _ => LinearTexture(key),
                });
        if ((owned & MaterialProperties.BaseColor) != 0) material.BaseColor = surface.BaseColor;
        Apply(material, surface, owned);
    }

    private Texture AlbedoOf(SurfaceSettings surface)
    {
        _white ??= Texture.SolidColor(device, Vector4.One);
        return surface.Albedo is { } key ? ResolveTexture(key) ?? _white : _white;
    }

    private Texture? NormalTexture(string? key) => key is null ? null : ResolveTexture(key, srgb: false, normal: true);
    private Texture? LinearTexture(string? key) => key is null ? null : ResolveTexture(key, srgb: false);

    private Material CreateSurface(SurfaceSettings surface, Texture? albedoOverride = null)
    {
        var albedo = albedoOverride ?? AlbedoOf(surface);
        var (normal, metallicRoughness) = (NormalTexture(surface.NormalMap), LinearTexture(surface.MetallicRoughnessMap));
        var (occlusion, emissive) = (LinearTexture(surface.OcclusionMap), surface.EmissiveMap is { } emission ? ResolveTexture(emission) : null);
        Material material;
        if (surface.Shader is { } shader)
        {
            var (path, read) = assets.ShaderSource(shader);
            material = renderer.CreateShaderMaterial(path, read, albedo, surface.BaseColor, normal, metallicRoughness, occlusion, emissive);
            material.Parameters!.Apply(surface.AllShaderParameters, key => ResolveTexture(key));
        }
        else if (surface.Graph is { } graph)
            material = renderer.CreateGraphMaterial(graph, albedo, surface.BaseColor, normal, metallicRoughness, occlusion, emissive);
        else material = renderer.CreateMaterial(albedo, surface.BaseColor, normal, metallicRoughness, occlusion, emissive,
            surface.ClearCoatNormalMap is { } coat ? new MaterialLayerMaps(ClearCoatNormal: NormalTexture(coat)) : null,
            toonRamp: LinearTexture(surface.ToonRamp), heightMap: LinearTexture(surface.HeightMap));
        Apply(material, surface, MaterialProperties.All);
        return material;
    }

    /// <summary>Sets the <paramref name="properties"/> that are not textures or the base colour.</summary>
    private static void Apply(Material material, SurfaceSettings surface, MaterialProperties properties)
    {
        if (Has(MaterialProperties.Displacement))
            material.Displacement = new DisplacementSettings
            {
                Mode = surface.DisplacementMode,
                HeightScale = surface.HeightScale,
                MidLevel = surface.HeightMidLevel,
                ParallaxDepthWrite = surface.ParallaxDepthWrite,
                MaxTessellationFactor = surface.MaxTessellationFactor,
            };
        if (Has(MaterialProperties.Uv)) material.SetUv(surface.BaseUv, properties);
        if (Has(MaterialProperties.NormalUv)) material.NormalUv = surface.OwnNormalUv;
        if (Has(MaterialProperties.Layers)) material.Layers = surface.Layers ?? MaterialLayers.Default;
        if (Has(MaterialProperties.Projection)) material.Projection = surface.Projection;
        if (Has(MaterialProperties.TriplanarScale)) material.TriplanarScale = surface.TriplanarScale;
        if (Has(MaterialProperties.TriplanarSharpness)) material.TriplanarSharpness = surface.TriplanarSharpness;
        if (Has(MaterialProperties.Metallic)) material.Metallic = surface.Metallic;
        if (Has(MaterialProperties.Roughness)) material.Roughness = surface.Roughness;
        if (Has(MaterialProperties.AlphaMode)) material.AlphaMode = surface.AlphaMode;
        if (Has(MaterialProperties.AlphaCutoff)) material.AlphaCutoff = surface.AlphaCutoff;
        if (Has(MaterialProperties.NormalStrength)) material.NormalStrength = surface.NormalStrength;
        if (Has(MaterialProperties.EmissiveColor)) material.EmissiveColor = surface.EmissiveColor;
        if (Has(MaterialProperties.OcclusionStrength)) material.OcclusionStrength = surface.OcclusionStrength;
        if (Has(MaterialProperties.ShadingModel)) material.ShadingModel = surface.ShadingModel;
        if (Has(MaterialProperties.ToonBands)) material.ToonBands = surface.ToonBands;
        if (Has(MaterialProperties.ToonShadowThreshold)) material.ToonShadowThreshold = surface.ToonShadowThreshold;
        if (Has(MaterialProperties.ToonSpecularStrength)) material.ToonSpecularStrength = surface.ToonSpecularStrength;
        if (Has(MaterialProperties.ToonRimStrength)) material.ToonRimStrength = surface.ToonRimStrength;
        if (Has(MaterialProperties.OutlineWidth)) material.OutlineWidth = surface.OutlineWidth;
        if (Has(MaterialProperties.OutlineColor)) material.OutlineColor = surface.OutlineColor;
        if (Has(MaterialProperties.VertexColors)) material.VertexColors = surface.VertexColors;

        bool Has(MaterialProperties property) => (properties & property) != 0;
    }

    public void ApplyTexturePaint(Node node)
    {
        _paintBindings.TryGetValue(node, out var binding);
        if (node.Components?.Paint is not { } settings)
        {
            Discard();
            return;
        }
        var surface = node.Components.Surface
            ?? (node.Components.MeshRenderer?.Material is { } key && key.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal)
                ? ReadSharedMaterial(key[MaterialAssets.Prefix.Length..]).Settings : new SurfaceSettings());
        if (binding is not null && binding.Surface == surface
            && binding.Paint with { Strokes = null } == settings with { Strokes = null }
            && (settings.Strokes ?? []).AsSpan().StartsWith(binding.Paint.Strokes ?? []))
        {
            foreach (var stroke in (settings.Strokes ?? []).AsSpan(binding.Paint.Strokes?.Length ?? 0))
                TexturePainting.Apply(binding.Texture, stroke);
            binding.Paint = settings;
            if (node.MeshRenderer is { } bound) bound.Material = binding.Material;
            return;
        }
        var pixels = assets.PaintPixels(settings, surface.Albedo);
        var texture = new DynamicTexture(device, settings.Resolution, settings.Resolution, pixels);
        PaintBinding created;
        try
        {
            foreach (var stroke in settings.Strokes ?? []) TexturePainting.Apply(texture, stroke);
            created = new PaintBinding(settings, surface, texture, CreateSurface(surface.AtMeshUvs(), texture));
        }
        catch
        {
            texture.Dispose();
            throw;
        }
        Discard();
        _paintBindings.Add(node, created);
        _paintResources.Add(created);
        if (node.MeshRenderer is { } renderer) renderer.Material = created.Material;

        void Discard()
        {
            if (binding is null) return;
            device.WaitIdle();
            binding.Dispose();
            _paintResources.Remove(binding);
            _paintBindings.Remove(node);
        }
    }

    public void ReleasePaint(Node subtree) => ReleasePaint(SceneEditing.Traverse(subtree));

    private void ReleasePaint(IEnumerable<Node> nodes)
    {
        foreach (var node in nodes)
            if (_paintBindings.TryGetValue(node, out var binding))
            {
                binding.Dispose();
                _paintResources.Remove(binding);
                _paintBindings.Remove(node);
            }
    }

    private Mesh? ResolveSpline(PathSettings settings)
    {
        var key = JsonSerializer.Serialize(settings, Workspace.Json);
        if (_splineMeshes.TryGetValue(key, out var cached)) return cached;
        var mesh = PathEditing.BuildMesh(settings, assets);
        return _splineMeshes[key] = mesh is { Indices.Count: > 0 } ? Mesh.Create(device, mesh) : null;
    }

    private CubeTexture ResolveCube(string key)
    {
        if (_cubes.TryGetValue(key, out var texture)) return texture;
        return _cubes[key] = assets.LoadCube(key);
    }

    private EnvironmentMap ResolveSkybox(string key)
    {
        if (_skyboxes.TryGetValue(key, out var skybox)) return skybox;
        return _skyboxes[key] = new EnvironmentMap(device, assets.ReadHdr(key));
    }

    public void Dispose()
    {
        foreach (var binding in _sharedMaterials.Values) binding.Material.Dispose();
        foreach (var material in _materials.Values) material.Dispose();
        foreach (var material in _surfaces.Values) material.Dispose();
        foreach (var mesh in _primitives.Values) mesh.Dispose();
        foreach (var mesh in _splineMeshes.Values) mesh?.Dispose();
        foreach (var model in _models.Values) model.Dispose();
        foreach (var texture in _textures.Values) texture.Dispose();
        foreach (var skybox in _skyboxes.Values) skybox.Dispose();
        foreach (var paint in _paintResources) paint.Dispose();
        _terrain?.Dispose();
        _white?.Dispose();
    }
}
