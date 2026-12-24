using System.Security.Cryptography;

namespace Vultured.Tests;

/// <summary>WebP and Basis Universal images. <c>tools/gen-compressed-models.py</c> writes them.</summary>
public sealed class CompressedImageTests
{
    internal static string Fixture(string name) => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(GltfImporterTests.PyramidPath())!,
        "..", "..", "..", "tests", "Vultured.Tests", "CompressedModels", name));

    /// <summary>The hashes are of the pixels from libwebp 1.x and from the transcoder of Basis Universal.</summary>
    [Theory]
    [InlineData("lossy-alpha.webp", "159282bbfedc335440eab626bb0e3a3d2012c71d20242d325d47a2922ecd61a1")]
    [InlineData("lossless-alpha.webp", "4df493c224f2b80fedb1b18c3f6fdf1f28d4c1c15f3f01fb127a1971e4e1f1da")]
    [InlineData("uastc-modes.ktx2", "f349c05359e417fdfe9d70f99933e9a7df6e16c90b6cda894ca5f5d76a1fca39")]
    [InlineData("etc1s-alpha.ktx2", "46932da5899fe95475a1a3f51b5c40117ebef2ddecad3eab022262e622280588")]
    public void Images_decode_to_the_pixels_of_the_reference_decoder(string file, string hash)
    {
        using var stream = File.OpenRead(Fixture(file));
        Assert.Equal(hash, Convert.ToHexStringLower(SHA256.HashData(CookedTexture.ReadImage(stream).Data)));
    }

    [Fact]
    public void A_basis_texture_asset_cooks_to_a_block_format()
    {
        var asset = (TextureAsset)new KtxImporter().Import(Fixture("etc1s-alpha.ktx2"), new ImportRecipe());

        using var stream = new MemoryStream(asset.Ktx2);
        var data = CookedTexture.ReadData(stream);

        Assert.Equal((90, 61), (data.Width, data.Height));
        Assert.False(BasisTexture.Is(asset.Ktx2));
    }
}
