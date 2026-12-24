using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using StbImageSharp;

namespace Vultured;

/// <summary>
/// Import setting that cuts an image into named regions: a grid of equal cells, <see cref="Regions"/>, or the frames and
/// tags of an <see cref="Aseprite"/> sheet. With
/// <see cref="Extrude"/> or <see cref="Padding"/> the regions are packed again into a new image with room around each.
/// </summary>
public sealed record SpriteImport
{
    /// <summary>Size of a grid cell in pixels. Not used with <see cref="Regions"/>.</summary>
    public int CellWidth { get; init; }
    public int CellHeight { get; init; }
    /// <summary>Pixels before the first cell.</summary>
    public int OffsetX { get; init; }
    public int OffsetY { get; init; }
    /// <summary>Pixels between two cells.</summary>
    public int SpacingX { get; init; }
    public int SpacingY { get; init; }
    /// <summary>Start of the names of grid cells, before their number.</summary>
    public string Prefix { get; init; } = "";
    /// <summary>Leaves out grid cells that are fully transparent. The others keep their number.</summary>
    public bool SkipEmpty { get; init; } = true;
    /// <summary>Pivot of every grid cell, from (0, 0) at the bottom left to (1, 1).</summary>
    public Vector2 Pivot { get; init; } = new(0.5f);
    /// <summary>Nine-slice borders of every grid cell in pixels: left, top, right, bottom.</summary>
    public Vector4 Borders { get; init; }
    /// <summary>Explicit regions in pixels of the source image, instead of a grid.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SpriteRegion[]? Regions { get; init; }
    /// <summary>
    /// The JSON file Aseprite exported with this image, relative to the image's folder. It gives the regions and the clips
    /// (<see cref="AsepriteSheet"/>), with <see cref="Pivot"/> as the pivot of the canvas, and exporting again imports again.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Aseprite { get; init; }
    /// <summary>Clips of the regions, for every Sprite animator that shows this image.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SpriteClip[]? Clips { get; init; }
    /// <summary>Copies of each region's edge pixels around it, so filtering and mipmaps blend with its own colours.</summary>
    public int Extrude { get; init; }
    /// <summary>Transparent pixels between regions.</summary>
    public int Padding { get; init; }

    internal const int MaxMargin = 64;

    internal void Validate()
    {
        if (Extrude is < 0 or > MaxMargin || Padding is < 0 or > MaxMargin)
            throw new ArgumentException($"Sprite extrusion and padding go from 0 to {MaxMargin} pixels.");
        if (Aseprite is not null && (Regions is not null || !Aseprite.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("An Aseprite sheet is a .json file beside the image, and gives the regions itself.");
        SpriteClip.Validate(Clips ?? []);
        if (Aseprite is null && Regions is null && (CellWidth < 1 || CellHeight < 1)) throw new ArgumentException("A sprite grid needs a cell size.");
        foreach (var region in Regions ?? []) SpriteSheet.Validate(region);
    }

    /// <summary>The regions of <paramref name="image"/>, and the image to store: the same one, or a packed one.</summary>
    /// <param name="path">The image file, which <see cref="Aseprite"/> is relative to.</param>
    internal (ImageResult Image, SpriteSheet Sheet) Apply(ImageResult image, string path = "")
    {
        Validate();
        var aseprite = Aseprite is null ? null : AsepriteSheet.Parse(File.ReadAllText(SourceFile.Relative(path, Aseprite)), Pivot);
        if (aseprite is not null && (aseprite.Width, aseprite.Height) != (image.Width, image.Height))
            throw new ArgumentException($"'{Aseprite}' describes a {aseprite.Width}x{aseprite.Height} image, and this one is {image.Width}x{image.Height}. Export both together.");
        var regions = aseprite?.Regions.ToArray() ?? Regions ?? SpriteSheet.Grid(image.Width, image.Height, CellWidth, CellHeight, Prefix, OffsetX, OffsetY, SpacingX, SpacingY)
            .Regions.Where(region => !SkipEmpty || !IsEmpty(image, region))
            .Select(region => region with { Pivot = Pivot, Borders = Borders }).ToArray();
        if (regions.Length == 0 && Regions is null) throw new ArgumentException($"The sprite grid finds no cell in the {image.Width}x{image.Height} image.");
        // A clip written here replaces the sheet's of the same name.
        var clips = (Clips ?? []).Concat(aseprite?.Clips.Where(clip => Clips?.Any(own => own.Name == clip.Name) != true) ?? []).ToArray();
        var sheet = new SpriteSheet(image.Width, image.Height, regions, clips);
        if (Extrude == 0 && Padding == 0 || regions.Length == 0) return (image, sheet);
        var (packed, moved) = SpritePacker.Pack([.. regions.Select(region => (region, image))], Extrude, Padding, SpritePacker.MaxSize);
        return (packed, new(moved.Width, moved.Height, moved.Regions, clips));
    }

    private static bool IsEmpty(ImageResult image, SpriteRegion region)
    {
        for (var y = region.Y; y < region.Y + region.Height; y++)
            for (var x = region.X; x < region.X + region.Width; x++)
                if (image.Data[(y * image.Width + x) * 4 + 3] != 0) return false;
        return true;
    }
}

/// <summary>Places image rectangles in one texture. The same names and sizes always give the same layout, so a set of normal maps matches its colours.</summary>
internal static class SpritePacker
{
    public const int MaxSize = 16384;

    /// <param name="sources">Each region with the image its pixels come from.</param>
    public static (ImageResult Image, SpriteSheet Sheet) Pack((SpriteRegion Region, ImageResult Image)[] sources, int extrude, int padding, int maxSize)
    {
        var sizes = sources.Select(source => (Width: source.Region.Width + 2 * extrude, Height: source.Region.Height + 2 * extrude)).ToArray();
        var order = Enumerable.Range(0, sources.Length).OrderByDescending(index => sizes[index].Height)
            .ThenByDescending(index => sizes[index].Width).ThenBy(index => sources[index].Region.Name, StringComparer.Ordinal).ToArray();
        var positions = new (int X, int Y)[sources.Length];
        var (width, height) = Fit(sizes, order, padding, maxSize, positions);

        var pixels = new byte[width * height * 4];
        var regions = new SpriteRegion[sources.Length];
        for (var index = 0; index < sources.Length; index++)
        {
            var (region, image) = sources[index];
            var (left, top) = positions[index];
            for (var y = 0; y < sizes[index].Height; y++)
            {
                var row = (region.Y + Math.Clamp(y - extrude, 0, region.Height - 1)) * image.Width + region.X;
                for (var x = 0; x < sizes[index].Width; x++)
                    image.Data.AsSpan((row + Math.Clamp(x - extrude, 0, region.Width - 1)) * 4, 4)
                        .CopyTo(pixels.AsSpan(((top + y) * width + left + x) * 4, 4));
            }
            regions[index] = region with { X = left + extrude, Y = top + extrude };
        }
        return (new ImageResult { Width = width, Height = height, Data = pixels, Comp = ColorComponents.RedGreenBlueAlpha, SourceComp = ColorComponents.RedGreenBlueAlpha },
            new SpriteSheet(width, height, regions));
    }

    /// <summary>The smallest power-of-two texture whose rows, filled tallest first, hold every rectangle.</summary>
    private static (int Width, int Height) Fit((int Width, int Height)[] sizes, int[] order, int padding, int maxSize, (int X, int Y)[] positions)
    {
        var sides = Enumerable.Range(0, 15).Select(power => 1 << power).Where(side => side <= maxSize).ToArray();
        var candidates = from width in sides from height in sides orderby (long)width * height, Math.Abs(width - height), width select (width, height);
        var area = sizes.Sum(size => (long)size.Width * size.Height);
        foreach (var (width, height) in candidates)
            if ((long)width * height >= area && Place(width, height)) return (width, height);
        throw new ArgumentException($"The sprites do not fit in a {maxSize}x{maxSize} texture. Use fewer or smaller images.");

        bool Place(int width, int height)
        {
            var (x, y, row) = (0, 0, 0);
            foreach (var index in order)
            {
                var size = sizes[index];
                if (x + size.Width > width) (x, y, row) = (0, y + row + padding, 0);
                if (size.Width > width || y + size.Height > height) return false;
                positions[index] = (x, y);
                x += size.Width + padding;
                row = Math.Max(row, size.Height);
            }
            return true;
        }
    }
}

/// <summary>Pivot and nine-slice borders of one image of an atlas.</summary>
public sealed record AtlasSprite
{
    public Vector2 Pivot { get; init; } = new(0.5f);
    /// <summary>Borders in pixels: left, top, right, bottom.</summary>
    public Vector4 Borders { get; init; }
}

/// <summary>
/// The content of an <c>.atlas</c> file, which packs a folder of images into one texture when it is imported. Each image
/// becomes a region named by its path in the folder, without extension.
/// </summary>
public sealed record SpriteAtlas
{
    public const string Extension = ".atlas";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { IncludeFields = true, WriteIndented = true };

    /// <summary>Folder of the images, relative to the folder of the atlas file. Its subfolders are included.</summary>
    public string Folder { get; init; } = "";
    /// <summary>Packs only these images, by region name. Null packs every image of the folder.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Images { get; init; }
    /// <summary>Copies of each image's edge pixels around it.</summary>
    public int Extrude { get; init; } = 1;
    /// <summary>Transparent pixels between images.</summary>
    public int Padding { get; init; } = 2;
    /// <summary>Longest side of the packed texture.</summary>
    public int MaxSize { get; init; } = 4096;
    /// <summary>Pivot of the images that <see cref="Sprites"/> does not name.</summary>
    public Vector2 Pivot { get; init; } = new(0.5f);
    /// <summary>Pivot and borders by region name.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, AtlasSprite>? Sprites { get; init; }

    internal static SpriteAtlas Read(string path)
    {
        SpriteAtlas? atlas;
        try { atlas = JsonSerializer.Deserialize<SpriteAtlas>(File.ReadAllBytes(path), Json); }
        catch (JsonException error) { throw new InvalidDataException($"Invalid sprite atlas '{Path.GetFileName(path)}': {error.Message}", error); }
        if (atlas is null) throw new InvalidDataException($"Invalid sprite atlas '{Path.GetFileName(path)}'.");
        atlas.Validate();
        return atlas;
    }

    internal void Validate()
    {
        if (Extrude is < 0 or > SpriteImport.MaxMargin || Padding is < 0 or > SpriteImport.MaxMargin)
            throw new ArgumentException($"Sprite extrusion and padding go from 0 to {SpriteImport.MaxMargin} pixels.");
        if (MaxSize is < 16 or > SpritePacker.MaxSize) throw new ArgumentException($"The atlas size goes from 16 to {SpritePacker.MaxSize} pixels.");
    }

    /// <summary>The region name of an image file in <paramref name="folder"/>.</summary>
    internal static string NameOf(string folder, string file) => Path.ChangeExtension(Path.GetRelativePath(folder, file), null).Replace('\\', '/');

    /// <summary>Whether the atlas in the file <paramref name="path"/> packs the image file <paramref name="image"/>.</summary>
    internal bool Packs(string path, string image) => FolderOf(path) is var folder
        && image.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && Images?.Contains(NameOf(folder, image), StringComparer.Ordinal) != false;

    /// <summary>The names in <see cref="Images"/> that no image file in the folder has.</summary>
    internal string[] Missing(string path)
    {
        if (Images is null) return [];
        var folder = FolderOf(path);
        var found = new AtlasImporter().Dependencies(path).Select(file => NameOf(folder, file)).ToHashSet(StringComparer.Ordinal);
        return [.. Images.Where(name => !found.Contains(name))];
    }

    internal string FolderOf(string path) => Folder.Trim('/', '\\') is { Length: > 0 } folder
        ? SourceFile.Relative(path, folder) : Path.GetDirectoryName(Path.GetFullPath(path))!;
}

internal sealed class AtlasImporter : IAssetImporter
{
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".tga", ".bmp"];

    public IReadOnlyList<string> Extensions { get; } = [SpriteAtlas.Extension];
    public ImportRecipe Settings { get; } = new();

    public IEnumerable<string> Dependencies(string path)
    {
        var atlas = SpriteAtlas.Read(path);
        var folder = atlas.FolderOf(path);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"The sprite atlas '{Path.GetFileName(path)}' has no folder '{folder}'.");
        return Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .Where(file => ImageExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)
                && atlas.Images?.Contains(SpriteAtlas.NameOf(folder, file), StringComparer.Ordinal) != false).Order(StringComparer.Ordinal);
    }

    public NativeAsset Import(string path, ImportRecipe settings)
    {
        var atlas = SpriteAtlas.Read(path);
        var folder = atlas.FolderOf(path);
        var sources = Dependencies(path).Select(file =>
        {
            using var input = File.OpenRead(file);
            var image = ImageResult.FromStream(input, ColorComponents.RedGreenBlueAlpha);
            var name = SpriteAtlas.NameOf(folder, file);
            var sprite = atlas.Sprites?.GetValueOrDefault(name) ?? new() { Pivot = atlas.Pivot };
            return (new SpriteRegion(name, 0, 0, image.Width, image.Height) { Pivot = sprite.Pivot, Borders = sprite.Borders }, image);
        }).ToArray();
        if (sources.Length == 0) throw new InvalidDataException($"The folder of the sprite atlas '{Path.GetFileName(path)}' has no images.");
        var (packed, sheet) = SpritePacker.Pack(sources, atlas.Extrude, atlas.Padding, atlas.MaxSize);
        using var output = new MemoryStream();
        CookedTexture.Write(output, packed, settings.Srgb, settings.NormalMap, settings.Lossless, settings.Quality, settings.Sampling, sheet, settings.Streaming);
        return new TextureAsset(output.ToArray());
    }
}
