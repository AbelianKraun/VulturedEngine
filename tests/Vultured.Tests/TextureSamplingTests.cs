using StbImageSharp;
using Vultured.Player;

namespace Vultured.Tests;

public sealed class TextureSamplingTests : IDisposable
{
    private readonly DirectoryInfo _project = Directory.CreateTempSubdirectory("vultured-sampling-");

    public void Dispose() => _project.Delete(recursive: true);

    [Fact]
    public void Defaults_leave_cooked_files_and_import_caches_as_they_were()
    {
        Assert.Equal(Cook(null), Cook(TextureSampling.Default));
        Assert.Equal(0, BitConverter.ToInt32(Cook(null), 60)); // no key/value data
        Assert.DoesNotContain("Sampling", System.Text.Json.JsonSerializer.Serialize(new ImportRecipe()));
    }

    [Theory]
    [InlineData(TextureFilter.Point, TextureWrap.Clamp, false)]
    [InlineData(TextureFilter.Point, TextureWrap.Repeat, true)]
    [InlineData(TextureFilter.Linear, TextureWrap.Mirror, true)]
    [InlineData(TextureFilter.Linear, TextureWrap.Repeat, false)]
    public void A_cooked_texture_carries_its_sampling_through_seekable_and_forward_streams(TextureFilter filter, TextureWrap wrap, bool mipmaps)
    {
        var sampling = new TextureSampling(filter, wrap, mipmaps);
        foreach (var lossless in (bool[])[true, false])
        {
            var bytes = Cook(sampling, lossless);
            var plain = Read(Cook(null, lossless));
            using var forward = new System.IO.Compression.DeflateStream(new MemoryStream(Deflate(bytes)), System.IO.Compression.CompressionMode.Decompress);
            foreach (var data in (CookedTexture.Data[])[Read(bytes), CookedTexture.ReadData(forward)])
            {
                Assert.Equal(sampling, data.Sampling);
                Assert.Equal(mipmaps ? plain.Levels.Length : 1, data.Levels.Length);
                Assert.Equal(plain.Levels[0], data.Levels[0]);
                Assert.Equal(sampling, data.WithColorSpace(false).Sampling);
            }
        }
    }

    [Fact]
    public void A_script_can_replace_the_sampling_of_a_loaded_texture()
    {
        var full = Read(Cook(null));
        var pixelArt = full.WithSampling(TextureSampling.PixelArt);
        Assert.Equal(TextureSampling.PixelArt, pixelArt.Sampling);
        Assert.Equal(full.Levels[0], Assert.Single(pixelArt.Levels));
        var restored = pixelArt.WithSampling(TextureSampling.Default);
        Assert.Equal(full.Levels.Length, restored.Levels.Length);
        Assert.Equal(full.IsSrgb, restored.IsSrgb);
    }

    [Fact]
    public void Import_settings_reach_the_cooked_texture_and_its_web_size()
    {
        var assets = Project(out var key);
        var before = assets.Cook(key);
        assets.SetImportSettings(key, assets.ImportSettings(key) with
        {
            Filter = TextureFilter.Point, Wrap = TextureWrap.Clamp, Mipmaps = false, Lossless = true, WebMaxSize = 0,
        });
        Assert.NotEqual(before, assets.Cook(key));
        Assert.Equal(TextureSampling.PixelArt, Read(((TextureAsset)assets.LoadImported(key)).Ktx2).Sampling);
        var reopened = new ProjectAssets(Path.Combine(_project.FullName, "Assets")).ImportSettings(key);
        Assert.Equal(TextureSampling.PixelArt, reopened.Sampling);
        Assert.Equal(0, reopened.WebMaxSize);

        assets.SetImportSettings(key, new());
        Assert.Equal(before, assets.Cook(key));
        Assert.Throws<ArgumentException>(() => assets.SetImportSettings(key, new(WebMaxSize: -4)));
        Assert.Throws<ArgumentException>(() => assets.SetImportSettings(key, new(Filter: (TextureFilter)9)));
    }

    [Fact]
    public void Web_export_keeps_point_filtered_images_and_honours_a_size_per_asset()
    {
        var pixelArt = Native(Cook(TextureSampling.PixelArt, lossless: false, size: 1024));
        var linear = Native(Cook(null, lossless: false, size: 1024));
        Assert.Equal(1024, Width(WebAssetSize.Reduce(pixelArt, Scratch())));
        Assert.Equal(512, Width(WebAssetSize.Reduce(linear, Scratch())));
        Assert.Equal(1024, Width(WebAssetSize.Reduce(linear, Scratch(), maxSize: 0)));
        Assert.Equal(1024, Width(WebAssetSize.Reduce(linear, Scratch(), maxSize: 2048)));
        Assert.Equal(128, Width(WebAssetSize.Reduce(linear, Scratch(), maxSize: 128)));

        // Without stored mip levels the smaller size is made from the image, and stays sampled the same way.
        var small = Load(WebAssetSize.Reduce(pixelArt, Scratch(), maxSize: 256));
        Assert.Equal((256, 1), (small.Width, small.Levels.Length));
        Assert.Equal(TextureSampling.PixelArt, small.Sampling);
        Assert.True(small.IsCompressed && small.IsSrgb);
    }

    private string Scratch() => Path.Combine(_project.FullName, Guid.NewGuid().ToString("N"));

    private string Native(byte[] ktx)
    {
        var path = Scratch();
        using var output = File.Create(path);
        NativeAssetFile.Write(output, new TextureAsset(ktx));
        return path;
    }

    private static int Width(string path) => Load(path).Width;

    private static CookedTexture.Data Load(string path)
    {
        using var input = File.OpenRead(path);
        return Read(((TextureAsset)NativeAssetFile.Read(input)).Ktx2);
    }

    private ProjectAssets Project(out string key)
    {
        key = "sprite.png";
        var assets = new ProjectAssets(_project.CreateSubdirectory("Assets").FullName);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "AssetFormats", "swatch.png"), assets.TextureFile(key));
        return assets;
    }

    private static byte[] Cook(TextureSampling? sampling, bool lossless = true, int size = 16)
    {
        var pixels = new byte[size * size * 4];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = i % 4 == 3 ? (byte)255 : (byte)(i * 7 + i / 64);
        using var output = new MemoryStream();
        CookedTexture.Write(output, new ImageResult { Width = size, Height = size, Data = pixels, Comp = ColorComponents.RedGreenBlueAlpha },
            srgb: true, normal: false, lossless, sampling: sampling);
        return output.ToArray();
    }

    private static CookedTexture.Data Read(byte[] ktx) => CookedTexture.ReadData(new MemoryStream(ktx));

    private static byte[] Deflate(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var deflate = new System.IO.Compression.DeflateStream(output, System.IO.Compression.CompressionLevel.Fastest)) deflate.Write(bytes);
        return output.ToArray();
    }
}
