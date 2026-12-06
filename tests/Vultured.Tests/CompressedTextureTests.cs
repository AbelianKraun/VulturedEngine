using System.Buffers.Binary;
using System.Numerics;
using Silk.NET.Vulkan;
using StbImageSharp;

namespace Vultured;

public sealed class CompressedTextureTests
{
    [Theory]
    [InlineData(Bc7Quality.Fast)]
    [InlineData(Bc7Quality.Balanced)]
    [InlineData(Bc7Quality.High)]
    public void Bc7PreservesColorAndIndependentAlphaAtOddDimensions(Bc7Quality quality)
    {
        const int width = 73, height = 49;
        var source = Image(width, height, (x, y) => ((byte)(30 + x * 2), (byte)(230 - y * 3),
            (byte)(40 + x + y), (byte)(20 + y * 4)));
        using var buffer = new MemoryStream();
        CookedTexture.Write(buffer, source, srgb: true, normal: false, quality: quality);
        var expected = buffer.ToArray();
        buffer.SetLength(0);
        CookedTexture.Write(buffer, source, srgb: true, normal: false, quality: quality);
        Assert.Equal(expected, buffer.ToArray());

        buffer.Position = 0;
        var data = CookedTexture.ReadData(buffer);
        Assert.Equal(Format.BC7SrgbBlock, data.Format);
        Assert.Equal(7, data.Levels.Length);
        var decoded = data.DecodeLevel(0);
        Assert.InRange(Psnr(source.Data, decoded), 37.0, double.PositiveInfinity);
        Assert.InRange(decoded[3], 12, 28);
        Assert.InRange(decoded[^1], 204, 220);
    }

    [Theory]
    [InlineData(1, Bc7Quality.Balanced)]
    [InlineData(5, Bc7Quality.Balanced)]
    [InlineData(6, Bc7Quality.Fast)]
    public void EncoderSelectsTheExpectedMode(int mode, Bc7Quality quality)
    {
        var source = Image(4, 4, (x, y) => mode switch
        {
            1 => x < 2 ? ((byte)(14 + 18 * y), (byte)221, (byte)110, (byte)255)
                : ((byte)224, (byte)(31 + 16 * y), (byte)55, (byte)255),
            5 => ((byte)(x * 85), (byte)(x * 85), (byte)(x * 85), (byte)(y * 85)),
            _ => ((byte)(16 + x * 60), (byte)(220 - x * 58), (byte)(16 + x * 44), (byte)255),
        });
        var encoded = new byte[16];
        var decoded = new byte[64];
        Bc7.Encode(source.Data, encoded, quality);
        Assert.Equal(mode, BitOperations.TrailingZeroCount((uint)encoded[0]));
        Bc7.Decode(encoded, decoded);
        Assert.InRange(Psnr(source.Data, decoded), 34.0, double.PositiveInfinity);
    }

    [Theory]
    [InlineData(0, 5, 6)]
    [InlineData(1, 8, 4)]
    [InlineData(2, 9, 6)]
    [InlineData(3, 10, 4)]
    [InlineData(4, 8, 2)]
    [InlineData(5, 8, 2)]
    [InlineData(6, 7, 2)]
    [InlineData(7, 14, 4)]
    public void Bc7DecodesSpecEndpointFieldsForAllModes(int mode, int firstEndpointBit, int endpointCount)
    {
        // All endpoints are green. For the alpha-bearing modes, alpha endpoints stay zero
        // except mode 6, whose independent P-bits are used here to test endpoint expansion.
        int bits = new[] { 4, 6, 5, 7, 5, 7, 7, 5 }[mode];
        UInt128 block = (UInt128)1 << mode;
        for (int e = 0; e < endpointCount; e++)
            block |= (UInt128)((1u << bits) - 1) << (firstEndpointBit + bits * (endpointCount + e));
        if (mode == 6) block |= (UInt128)3 << 63;
        Span<byte> encoded = stackalloc byte[16];
        Span<byte> rgba = stackalloc byte[64];
        BinaryPrimitives.WriteUInt128LittleEndian(encoded, block);
        Bc7.Decode(encoded, rgba);
        byte expectedGreen = mode switch { 0 => 247, 1 => 253, 3 => 254, 7 => 251, _ => 255 };
        byte expectedAlpha = mode < 4 ? (byte)255 : (byte)(mode == 6 ? 1 : 0);
        byte[] expected = [mode == 6 ? (byte)1 : (byte)0, expectedGreen, mode == 6 ? (byte)1 : (byte)0, expectedAlpha];
        for (int i = 0; i < 16; i++) Assert.Equal(expected, rgba.Slice(i * 4, 4).ToArray());
    }

    [Theory]
    [InlineData(Format.BC1RgbaSrgbBlock, 8, 0)]
    [InlineData(Format.BC1RgbUnormBlock, 8, 255)]
    [InlineData(Format.BC3SrgbBlock, 16, 77)]
    public void LegacyBlocksDecodeWithTheCorrectAlphaRule(Format format, int blockSize, int alpha)
    {
        var block = new byte[blockSize];
        if (blockSize == 16) block[0] = 77;
        else BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(4), uint.MaxValue);

        var data = new CookedTexture.Data(format, 4, 4, [block]);
        var rgba = data.DecodeLevel(0);
        for (int i = 0; i < rgba.Length; i += 4)
        {
            Assert.Equal(0, rgba[i]);
            Assert.Equal(alpha, rgba[i + 3]);
        }
    }

    [Fact]
    public void InvalidLevelIndexCannotAliasMipData()
    {
        var source = Image(5, 7, (_, _) => (35, 44, 71, 255));
        using var file = new MemoryStream();
        CookedTexture.Write(file, source, true, false);
        var bytes = file.GetBuffer();
        long baseOffset = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(80));
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(104), baseOffset);
        file.Position = 0;
        Assert.Throws<InvalidDataException>(() => CookedTexture.ReadData(file));
    }

    [Fact]
    public void Ktx2PassesThroughTheCookerAndPackWithEveryMip()
    {
        var folder = Directory.CreateTempSubdirectory("vultured-ktx2-tests-");
        try
        {
            var assets = new Vultured.Player.ProjectAssets(folder.FullName);
            const string key = "swatch.ktx2";
            var input = assets.TextureFile(key);
            using (var file = File.Create(input))
                CookedTexture.Write(file, Image(5, 7, (_, _) => (55, 96, 182, 255)), true, false);
            assets.ValidateImage(key);
            Assert.Contains(key, assets.ListImages());
            var preview = Editor.AssetPreview.Read(assets, new Vultured.Player.PrefabAssets(assets), key);
            Assert.Contains("BC7", preview.Details);
            Assert.Equal(5 * 7, preview.Pixels!.Length);
            var cache = new Vultured.Player.CookCache(Path.Combine(folder.FullName, "cache"));
            var asset = new Vultured.Player.BuildAsset(key, Vultured.Player.BuildAssetKind.Color);
            var cooked = cache.Asset(asset, assets);
            using (var native = File.OpenRead(cooked))
                Assert.Equal(File.ReadAllBytes(input), Assert.IsType<TextureAsset>(NativeAssetFile.Read(native)).Ktx2);

            string package = Path.Combine(folder.FullName, "game.pack");
            Vultured.Player.AssetPack.Write(package, new Dictionary<string, string> { [asset.Entry] = cooked }, default);
            using var pack = new Vultured.Player.AssetPack(package);
            var packagedAssets = new Vultured.Player.ProjectAssets(folder.FullName, pack);
            using var stream = packagedAssets.OpenTexture(key, true)!;
            var data = CookedTexture.ReadData(stream);
            Assert.Equal(Format.BC7SrgbBlock, data.Format);
            Assert.Equal([64, 16, 16], data.Levels.Select(level => level.Length));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static double Psnr(byte[] original, byte[] decoded)
    {
        double squaredError = 0;
        for (int i = 0; i < original.Length; i++)
        {
            int error = original[i] - decoded[i];
            squaredError += error * error;
        }
        return 10 * Math.Log10(255 * 255 / (squaredError / original.Length));
    }

    private static ImageResult Image(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> pixel)
    {
        var rgba = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = (y * width + x) * 4;
            (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = pixel(x, y);
        }
        return new ImageResult { Width = width, Height = height, Data = rgba, Comp = ColorComponents.RedGreenBlueAlpha };
    }
}
