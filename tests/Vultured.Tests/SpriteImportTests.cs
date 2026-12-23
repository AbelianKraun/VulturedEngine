using System.Numerics;
using System.Text.Json;
using StbImageSharp;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Images cut into named regions and folders packed into atlases, from the project files to the cooked texture.</summary>
public sealed class SpriteImportTests : IDisposable
{
    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory("vultured-sprites-");
    private readonly ProjectAssets _assets;

    public SpriteImportTests() => _assets = new(_project.CreateSubdirectory("Assets").FullName);

    public void Dispose() => _project.Delete(recursive: true);

    /// <summary>Each cell one colour: red counts the columns and green the rows.</summary>
    private static ImageResult Cells(int columns, int rows, int cell)
    {
        var (width, height) = (columns * cell, rows * cell);
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 3]) = ((byte)(i % width / cell * 40 + 40), (byte)(i / width / cell * 40 + 40), 255);
        return new ImageResult { Width = width, Height = height, Data = pixels, Comp = ColorComponents.RedGreenBlueAlpha };
    }

    private string Png(string key, ImageResult image)
    {
        PngEncoder.Save(_assets.TextureFile(key), image.Width, image.Height, image.Data);
        return key;
    }

    private CookedTexture.Data Cooked(string key) =>
        CookedTexture.ReadData(new MemoryStream(((TextureAsset)_assets.LoadImported(key)).Ktx2));

    private static (byte R, byte G, byte A) Texel(CookedTexture.Data data, int x, int y)
    {
        var pixels = data.DecodeLevel(0);
        var i = (y * data.Width + x) * 4;
        return (pixels[i], pixels[i + 1], pixels[i + 3]);
    }

    [Fact]
    public void A_grid_names_its_cells_and_skips_the_empty_ones()
    {
        var image = Cells(3, 2, 8);
        for (var y = 0; y < 8; y++) image.Data.AsSpan((y * 24 + 8) * 4, 32).Clear();
        var (same, sheet) = new SpriteImport { CellWidth = 8, CellHeight = 8, Prefix = "hero/", Pivot = new(0.5f, 0), Borders = new(1, 2, 3, 4) }.Apply(image);
        Assert.Same(image, same);
        Assert.Equal(["hero/0", "hero/2", "hero/3", "hero/4", "hero/5"], sheet.Regions.Select(region => region.Name));
        Assert.Equal(new SpriteRegion("hero/4", 8, 8, 8, 8) { Pivot = new(0.5f, 0), Borders = new(1, 2, 3, 4) }, sheet.Find("hero/4"));
        Assert.Throws<ArgumentException>(() => new SpriteImport { CellWidth = 64, CellHeight = 64 }.Apply(image));
        Assert.Throws<ArgumentException>(() => new SpriteImport().Apply(image));

        var spaced = SpriteSheet.Grid(22, 9, 6, 6, offsetX: 1, offsetY: 2, spacingX: 1);
        Assert.Equal([1, 8, 15], spaced.Regions.Select(region => region.X));
        Assert.All(spaced.Regions, region => Assert.Equal(2, region.Y));
    }

    [Fact]
    public void Extrusion_surrounds_each_region_with_its_own_edge_colour()
    {
        var (packed, sheet) = new SpriteImport { CellWidth = 8, CellHeight = 8, Extrude = 2, Padding = 1 }.Apply(Cells(3, 2, 8));
        Assert.Equal(6, sheet.Regions.Count);
        foreach (var region in sheet.Regions)
        {
            var index = int.Parse(region.Name);
            var color = ((byte)(index % 3 * 40 + 40), (byte)(index / 3 * 40 + 40), (byte)255);
            for (var y = region.Y - 2; y < region.Y + region.Height + 2; y++)
            for (var x = region.X - 2; x < region.X + region.Width + 2; x++)
            {
                var i = (y * packed.Width + x) * 4;
                Assert.Equal(color, (packed.Data[i], packed.Data[i + 1], packed.Data[i + 3]));
            }
        }
    }

    [Fact]
    public void Import_settings_write_the_regions_into_the_cooked_texture()
    {
        var key = Png("tiles.png", Cells(4, 1, 16));
        Assert.Null(_assets.ReadSprites(key));
        var before = _assets.Cook(key);
        var region = new SpriteRegion("left half", 0, 0, 32, 16) { Pivot = new(0, 1), Borders = new(1, 2, 3, 4) };
        _assets.SetImportSettings(key, _assets.ImportSettings(key) with { Lossless = true, Sprites = new() { Regions = [region] } });
        var cooked = _assets.Cook(key);
        Assert.NotEqual(before, cooked);
        Assert.Equal(region, _assets.ReadSprites(key)!.Find("left half"));

        // A pivot alone is a new import, and another session reads the same settings.
        _assets.SetImportSettings(key, _assets.ImportSettings(key) with { Sprites = new() { Regions = [region with { Pivot = Vector2.One }] } });
        Assert.NotEqual(cooked, _assets.Cook(key));
        var reopened = new ProjectAssets(Path.Combine(_project.FullName, "Assets"));
        Assert.Equal(Vector2.One, reopened.ImportSettings(key).Sprites!.Regions![0].Pivot);

        Assert.Throws<ArgumentException>(() => _assets.SetImportSettings(key, _assets.ImportSettings(key) with { Sprites = new() }));
        Assert.ThrowsAny<Exception>(() => _assets.SetImportSettings(key,
            _assets.ImportSettings(key) with { Sprites = new() { Regions = [new("outside", 60, 0, 16, 16)] } }));
        Assert.Equal("left half", Assert.Single(_assets.ReadSprites(key)!.Regions).Name);
    }

    [Fact]
    public void An_atlas_packs_a_folder_and_follows_its_images()
    {
        Png("hero/walk/0.png", Cells(1, 1, 16));
        Png("hero/walk/1.png", Cells(2, 1, 16));
        Png("hero/head.png", Cells(1, 3, 8));
        _assets.WriteAtlas("hero.atlas", new()
        {
            Folder = "hero", Extrude = 1, Padding = 2, Pivot = new(0.5f, 0), Sprites = new() { ["head"] = new() { Pivot = Vector2.Zero, Borders = new(1) } },
        }, overwrite: false);

        var data = Cooked("hero.atlas");
        Assert.Equal(TextureSampling.PixelArt, data.Sampling);
        var sheet = data.Sprites!;
        Assert.Equal(["head", "walk/0", "walk/1"], sheet.Regions.Select(region => region.Name).Order(StringComparer.Ordinal));
        Assert.Equal((data.Width, data.Height), (sheet.Width, sheet.Height));
        var wide = sheet.Find("walk/1")!;
        Assert.Equal((32, 16, new Vector2(0.5f, 0)), (wide.Width, wide.Height, wide.Pivot));
        Assert.Equal((Vector2.Zero, new Vector4(1)), (sheet.Find("head")!.Pivot, sheet.Find("head")!.Borders));
        Assert.Equal((40, 40, 255), Texel(data, wide.X - 1, wide.Y - 1));
        Assert.Equal((80, 40, 255), Texel(data, wide.X + 32, wide.Y + 16));
        foreach (var a in sheet.Regions)
        foreach (var b in sheet.Regions.Where(b => b != a))
            Assert.True(a.X + a.Width + 4 <= b.X || b.X + b.Width + 4 <= a.X || a.Y + a.Height + 4 <= b.Y || b.Y + b.Height + 4 <= a.Y,
                $"{a.Name} and {b.Name} keep both extrusions and the padding between them.");

        var before = _assets.Cook("hero.atlas");
        Png("hero/tail.png", Cells(1, 1, 4));
        Assert.NotEqual(before, _assets.Cook("hero.atlas"));
        Assert.NotNull(_assets.ReadSprites("hero.atlas")!.Find("tail"));

        Assert.ThrowsAny<Exception>(() => _assets.WriteAtlas("empty.atlas", new() { Folder = "nowhere" }, overwrite: false));
        Assert.False(File.Exists(_assets.TextureFile("empty.atlas")));
    }

    /// <summary>A sprite reads a region the way a material's identity mapping reads a mesh: U to the right, V down the image.</summary>
    [Fact]
    public void A_sprite_follows_the_import_settings_and_the_uv_direction_of_materials()
    {
        var key = Png("sheet.png", Cells(4, 2, 16));
        _assets.SetImportSettings(key, new(Lossless: true, Filter: TextureFilter.Point, Wrap: TextureWrap.Clamp, Mipmaps: false)
        {
            Sprites = new() { CellWidth = 16, CellHeight = 16 },
        });
        var data = Cooked(key);
        Assert.Equal(TextureSampling.PixelArt, data.Sampling);
        using var texture = new DynamicTexture(data.Width, data.Height) { Sprites = data.Sprites };
        var node = new Scene().CreateSprite("Cell", default, new() { Region = "6", PixelsPerUnit = 16 });
        node.Runtime.Sprite!.Texture = texture;
        Assert.True(node.Runtime.Sprite.Refresh(null));

        var quad = Assert.Single(node.Runtime.Sprite.Quads.ToArray());
        var identity = TextureMapping.Identity.Uv;
        Assert.Equal(new Vector4(1, 0, 0, 1), identity);
        var (left, bottom, right, top) = (quad.Uv.X, quad.Uv.Y, quad.Uv.Z, quad.Uv.W);
        Assert.Equal((0.5f, 1f, 0.75f, 0.5f), (left, bottom, right, top));
        Assert.Equal((120, 80, 255), Texel(data, (int)((left + right) / 2 * data.Width), (int)((top + bottom) / 2 * data.Height)));
    }

    [Fact]
    public void A_moved_atlas_still_packs_its_folder_and_an_image_lists_its_atlas()
    {
        Png("Art/hero/head.png", Cells(1, 1, 8));
        _assets.WriteAtlas("Art/hero.atlas", new() { Folder = "hero", Padding = 3 }, overwrite: false);
        _assets.WriteAtlas("Art/hero/own.atlas", new(), overwrite: false);
        _assets.NewFolder("", "Other");
        Assert.Equal(["Assets/Art/hero.atlas", "Assets/Art/hero/own.atlas"], _assets.ReferencesTo("Art/hero/head.png"));

        _assets.MoveAsset("Art/hero.atlas", "units.atlas");
        Assert.Equal(("Art/hero", 3), (_assets.ReadAtlas("units.atlas").Folder, _assets.ReadAtlas("units.atlas").Padding));
        Assert.NotNull(_assets.ReadSprites("units.atlas")!.Find("head"));
        _assets.MoveAsset("Art/hero/own.atlas", "Art/own.atlas");
        Assert.Equal("hero", _assets.ReadAtlas("Art/own.atlas").Folder);
        _assets.MoveAsset("Art/own.atlas", "Art/hero/own.atlas");
        Assert.Equal("", _assets.ReadAtlas("Art/hero/own.atlas").Folder);

        // An atlas cannot read a folder beside or above its own.
        Assert.Contains("Art/hero", Assert.Throws<InvalidOperationException>(() => _assets.MoveAsset("units.atlas", "Other/units.atlas")).Message);
        Assert.NotNull(_assets.ReadSprites("units.atlas")!.Find("head"));

        // An atlas whose folder is gone does not stop other moves.
        File.WriteAllText(_assets.TextureFile("broken.atlas"), "{ \"folder\": \"nowhere\" }");
        _assets.MoveAsset("Art/hero/head.png", "Art/hero/face.png");
        Assert.NotNull(_assets.ReadSprites("units.atlas")!.Find("face"));
    }

    [Fact]
    public void A_smaller_web_texture_keeps_the_regions_in_imported_pixels()
    {
        using var stream = new MemoryStream();
        var sheet = SpriteSheet.Grid(256, 128, 64, 64);
        CookedTexture.Write(stream, Cells(4, 2, 64), srgb: true, normal: false, lossless: true, sprites: sheet);
        var data = CookedTexture.ReadData(new MemoryStream(stream.ToArray()));
        Assert.Equal(sheet.Regions, data.Sprites!.Regions);

        string Native(byte[] ktx)
        {
            var path = Path.Combine(_project.FullName, Guid.NewGuid().ToString("N"));
            using var output = File.Create(path);
            NativeAssetFile.Write(output, new TextureAsset(ktx));
            return path;
        }
        var scratch = Path.Combine(_project.FullName, "reduced");
        using var input = File.OpenRead(WebAssetSize.Reduce(Native(stream.ToArray()), scratch, maxSize: 128));
        var reduced = CookedTexture.ReadData(new MemoryStream(((TextureAsset)NativeAssetFile.Read(input)).Ktx2));
        Assert.Equal((128, 256), (reduced.Width, reduced.Sprites!.Width));
        Assert.Equal(sheet.Regions, reduced.Sprites.Regions);
    }

    [Fact]
    public void Project_layers_keep_the_sorting_layers()
    {
        var layers = ProjectLayers.Default with { SortingLayers = ["Ground", "Default", "Interface"] };
        layers.Validate();
        Assert.Equal(2, layers.Sorting().IndexOf("Interface"));
        Assert.Equal(["Default"], ProjectLayers.Default.Sorting().Names);
        Assert.DoesNotContain("SortingLayers", JsonSerializer.Serialize(ProjectLayers.Default));
        Assert.Throws<ArgumentException>((ProjectLayers.Default with { SortingLayers = ["Ground"] }).Validate);
    }
}
