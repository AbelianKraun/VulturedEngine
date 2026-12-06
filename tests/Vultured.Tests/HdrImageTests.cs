namespace Vultured.Tests;

public class HdrImageTests
{
    // Minimal uncompressed Radiance file: 2x1 pixels (widths under 8 are stored without run-length coding).
    private static MemoryStream TinyHdr(params byte[] rgbe)
    {
        var header = "#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 1 +X 2\n"u8.ToArray();
        return new MemoryStream([.. header, .. rgbe]);
    }

    [Fact]
    public void Decodes_rgbe_pixels_to_linear_floats()
    {
        // mantissa / 256 * 2^(exponent - 128): (128,64,32,129) -> (1, 0.5, 0.25); (128,128,128,131) -> 4.
        using var stream = TinyHdr(128, 64, 32, 129, 128, 128, 128, 131);

        var image = HdrImage.Read(stream);

        Assert.Equal(2, image.Width);
        Assert.Equal(1, image.Height);
        Assert.Equal(1f, image.Rgba[0], 0.02f);
        Assert.Equal(0.5f, image.Rgba[1], 0.02f);
        Assert.Equal(0.25f, image.Rgba[2], 0.02f);
        Assert.Equal(1f, image.Rgba[3]);
        Assert.Equal(4f, image.Rgba[4], 0.05f);
    }

    [Fact]
    public void Half_conversion_stays_finite_for_very_bright_pixels()
    {
        var image = new HdrImage(1, 1, [1e9f, -1f, float.NaN, 1f]);

        var half = image.ToHalf();

        Assert.All(half, h => Assert.True(Half.IsFinite(h)));
        Assert.Equal(Half.Zero, half[1]);
    }
}
