using StbImageSharp;

namespace Vultured.Tests;

public sealed class WebAssetSizeTests
{
    [Fact]
    public void WebExportKeepsTheCookedSmallerMipLevelsOfColourMaps()
    {
        var pixels = new byte[64 * 32 * 4];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i * 7);
        using var cooked = new MemoryStream();
        CookedTexture.Write(cooked, new ImageResult { Width = 64, Height = 32, Data = pixels, Comp = ColorComponents.RedGreenBlueAlpha },
            srgb: true, normal: false);
        var original = Read(cooked.ToArray());

        var model = new ImportedModel("crate", [], [], [], [], [new ImportedImage("albedo", cooked.ToArray())], [], []);
        var reduced = (ModelAsset)WebAssetSize.Reduce(new ModelAsset(model), 16, 4);
        var limited = Read(reduced.Model.Images[0].Content);
        Assert.Equal((16, 8), (limited.Width, limited.Height));
        Assert.Equal(original.Format, limited.Format);
        Assert.Equal(original.Levels.Length - 2, limited.Levels.Length);
        Assert.Equal(original.Levels[2], limited.Levels[0]);
        Assert.Equal(original.Levels[^1], limited.Levels[^1]);

        var texture = new TextureAsset(cooked.ToArray());
        Assert.Same(texture, WebAssetSize.Reduce(texture, 64, 4));

        using var linear = new MemoryStream();
        CookedTexture.Write(linear, new ImageResult { Width = 64, Height = 32, Data = pixels, Comp = ColorComponents.RedGreenBlueAlpha },
            srgb: false, normal: false);
        var data = Read(((TextureAsset)WebAssetSize.Reduce(new TextureAsset(linear.ToArray()), 64, 4)).Ktx2);
        Assert.Equal((4, 2), (data.Width, data.Height));
    }

    private static CookedTexture.Data Read(byte[] ktx)
    {
        using var stream = new MemoryStream(ktx);
        return CookedTexture.ReadData(stream);
    }
}
