using System.Text.Json;
using System.Text.Json.Serialization;
using StbImageSharp;

namespace Vultured;

public sealed record ImportRecipe(bool Srgb = true, bool NormalMap = false, bool Lossless = false,
    Bc7Quality Quality = Bc7Quality.Balanced,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TextureSampling? Sampling = null,
    [property: JsonIgnore] SpriteImport? Sprites = null, [property: JsonIgnore] ModelImportSettings? Model = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TextureStreamingSettings? Streaming = null)
{
    /// <summary>The project material with a name, for <see cref="ModelMaterials.UseExisting"/>.</summary>
    [JsonIgnore]
    internal Func<string, string?>? FindMaterial { get; init; }
}

public interface IAssetImporter
{
    IReadOnlyList<string> Extensions { get; }
    ImportRecipe Settings { get; }
    IEnumerable<string> Dependencies(string path) => [];
    NativeAsset Import(string path, ImportRecipe settings);
}

public sealed class AssetImporterRegistry
{
    private readonly Dictionary<string, IAssetImporter> _importers = new(StringComparer.OrdinalIgnoreCase);

    public static AssetImporterRegistry CreateDefault()
    {
        var registry = new AssetImporterRegistry();
        registry.Register(new ModelImporter());
        registry.Register(new RasterImporter());
        registry.Register(new KtxImporter());
        registry.Register(new AtlasImporter());
        registry.Register(new HdrImporter());
        registry.Register(new WaveImporter());
        return registry;
    }

    public void Register(IAssetImporter importer)
    {
        var extensions = importer.Extensions.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (extensions.Any(_importers.ContainsKey))
            throw new ArgumentException("An importer is already registered for this extension.");
        foreach (var extension in extensions) _importers.Add(extension, importer);
    }

    public IAssetImporter? Find(string path) => _importers.GetValueOrDefault(Path.GetExtension(path));
    public NativeAsset Import(string path, ImportRecipe? settings = null)
    {
        var importer = Find(path) ?? throw new NotSupportedException($"No importer for '{path}'.");
        return importer.Import(path, settings ?? importer.Settings);
    }
}

internal sealed class ModelImporter : IAssetImporter
{
    public IReadOnlyList<string> Extensions { get; } = [".gltf", ".glb", ".obj"];
    public ImportRecipe Settings { get; } = new();

    public IEnumerable<string> Dependencies(string path)
    {
        if (Path.GetExtension(path).Equals(".obj", StringComparison.OrdinalIgnoreCase))
            return ObjImporter.Dependencies(path);
        if (!Path.GetExtension(path).Equals(".gltf", StringComparison.OrdinalIgnoreCase)) return [];
        using var input = File.OpenRead(path);
        using var json = JsonDocument.Parse(input);
        var files = new List<string>();
        foreach (var section in new[] { "buffers", "images" })
            if (json.RootElement.TryGetProperty(section, out var elements))
                foreach (var element in elements.EnumerateArray())
                    if (element.TryGetProperty("uri", out var value) && value.GetString() is { } uri
                        && !uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                        files.Add(SourceFile.Relative(path, Uri.UnescapeDataString(uri)));
        return files;
    }

    public NativeAsset Import(string path, ImportRecipe settings)
    {
        foreach (var file in Dependencies(path))
            if (!File.Exists(file)) throw new FileNotFoundException("Missing model dependency.", file);
        var model = ReadSource(path, null);
        model = ModelProcessor.Apply(model, settings.Model ?? new(), settings.FindMaterial);
        return new ModelAsset(CookModel(ModelReport.WithSizeWarning(model), settings.Quality));
    }

    /// <param name="missing">Called with each image that is not there. Null fails at the first one instead.</param>
    internal static ImportedModel ReadSource(string path, Action<string>? missing) =>
        Path.GetExtension(path).Equals(".obj", StringComparison.OrdinalIgnoreCase) ? ObjImporter.Read(path, missing) : GltfImporter.Read(path, missing);

    private static ImageResult Decode(ImportedImage image)
    {
        using var input = new MemoryStream(image.Content, writable: false);
        try { return CookedTexture.ReadImage(input); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Without the name, a file with many images says little.
            throw new InvalidDataException($"The image '{image.Name}' cannot be decoded. {error.Message}", error);
        }
    }

    private static ImportedModel CookModel(ImportedModel model, Bc7Quality quality)
    {
        var normal = new HashSet<int>();
        var linear = new HashSet<int>();
        var color = new HashSet<int>();
        foreach (var material in model.Materials)
        {
            normal.Add(material.NormalImage);
            if (material.LayerMaps is { } maps)
            {
                normal.Add(maps.ClearCoatNormal);
                color.Add(maps.SheenColor);
                linear.UnionWith([maps.ClearCoat, maps.ClearCoatRoughness, maps.SheenRoughness, maps.Anisotropy,
                    maps.Transmission, maps.Thickness, maps.Iridescence, maps.IridescenceThickness]);
            }
            color.UnionWith([material.BaseColorImage, material.EmissiveImage]);
            linear.UnionWith([material.MetallicRoughnessImage, material.OcclusionImage]);
        }
        return model with { Images = model.Images.Select((image, index) =>
        {
            using var output = new MemoryStream();
            var isColor = color.Contains(index);
            var isLinear = linear.Contains(index);
            var isNormal = normal.Contains(index);
            CookedTexture.Write(output, Decode(image), isColor, isNormal && !isColor && !isLinear,
                lossless: isNormal && (isColor || isLinear), quality: quality);
            return image with { Content = output.ToArray() };
        }).ToArray() };
    }
}


internal static class SourceFile
{
    public static string Relative(string owner, string reference)
    {
        var segments = reference.Split('/', (char)92);
        if (segments.Any(segment => segment is "" or "." or ".." || segment.Contains(':')))
            throw new InvalidDataException($"Unsupported dependency '{reference}' in '{owner}'.");
        return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(owner))!, reference));
    }
}

internal sealed class RasterImporter : IAssetImporter
{
    public IReadOnlyList<string> Extensions { get; } = [".png", ".jpg", ".jpeg", ".tga", ".bmp"];
    public ImportRecipe Settings { get; } = new();
    public NativeAsset Import(string path, ImportRecipe settings)
    {
        using var input = File.OpenRead(path);
        using var output = new MemoryStream();
        var image = ImageResult.FromStream(input, ColorComponents.RedGreenBlueAlpha);
        SpriteSheet? sheet = null;
        if (settings.Sprites is { } sprites) (image, sheet) = sprites.Apply(image, path);
        CookedTexture.Write(output, image, settings.Srgb, settings.NormalMap, settings.Lossless, settings.Quality, settings.Sampling, sheet, settings.Streaming);
        return new TextureAsset(output.ToArray());
    }
}

internal sealed class KtxImporter : IAssetImporter
{
    public IReadOnlyList<string> Extensions { get; } = [".ktx2"];
    public ImportRecipe Settings { get; } = new();
    public NativeAsset Import(string path, ImportRecipe settings)
    {
        var bytes = File.ReadAllBytes(path);
        using var input = new MemoryStream(bytes, writable: false);
        var data = CookedTexture.ReadData(input);
        if (BasisTexture.Is(bytes))
        {
            using var output = new MemoryStream();
            CookedTexture.Write(output, data.DecodeBase(), data.IsSrgb, settings.NormalMap, settings.Lossless, settings.Quality, settings.Sampling,
                streaming: settings.Streaming);
            return new TextureAsset(output.ToArray());
        }
        // The file's own mip levels stay: only turning them off changes them.
        if (settings.Sampling is { } sampling) bytes = CookedTexture.Resample(bytes, sampling with { Mipmaps = sampling.Mipmaps && data.Levels.Length > 1 });
        return new TextureAsset(settings.Streaming is { } streaming ? CookedTexture.WithStreaming(bytes, streaming) : bytes);
    }
}

internal sealed class HdrImporter : IAssetImporter
{
    public IReadOnlyList<string> Extensions { get; } = [".hdr"];
    public ImportRecipe Settings { get; } = new(Srgb: false, Lossless: true);
    public NativeAsset Import(string path, ImportRecipe settings)
    {
        using var input = File.OpenRead(path);
        var image = HdrImage.Read(input);
        return new HdrTextureAsset(image.Width, image.Height, image.Rgba);
    }
}

internal sealed class WaveImporter : IAssetImporter
{
    public IReadOnlyList<string> Extensions { get; } = [".wav"];
    public ImportRecipe Settings { get; } = new();
    public NativeAsset Import(string path, ImportRecipe settings) => new AudioAsset(WavFile.Parse(File.ReadAllBytes(path)));
}
