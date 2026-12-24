using ImageComparer = Vultured.Testing.ImageComparer;
using Picture = Vultured.Testing.Picture;

namespace Vultured.Tests;

public class ImageComparerTests
{
    private static Picture Flat(int w, int h, byte value)
    {
        var data = new byte[w * h * 4];
        Array.Fill(data, value);
        return new Picture(w, h, data);
    }

    [Fact]
    public void IdenticalPicturesMatchWithInfinitePsnr()
    {
        var result = ImageComparer.Compare(Flat(4, 4, 100), Flat(4, 4, 100), 0, out _);
        Assert.Equal(0, result.DifferingPixels);
        Assert.Equal(double.PositiveInfinity, result.Psnr);
    }

    [Fact]
    public void ThresholdDecidesWhichPixelsDiffer()
    {
        var a = Flat(2, 2, 100);
        var b = Flat(2, 2, 105);
        Assert.Equal(0, ImageComparer.Compare(a, b, 5, out _).DifferingPixels);
        Assert.Equal(4, ImageComparer.Compare(a, b, 4, out _).DifferingPixels);
    }

    [Fact]
    public void PsnrFollowsMeanSquaredError()
    {
        // Every colour channel off by 1: MSE 1, so 10 * log10(255^2) = 48.13 dB.
        var result = ImageComparer.Compare(Flat(8, 8, 10), Flat(8, 8, 11), 0, out _);
        Assert.Equal(48.13, result.Psnr, 2);
        Assert.Equal(1, result.MaxChannelDifference);
    }

    [Fact]
    public void DiffMarksOnlyTheChangedPixel()
    {
        var a = Flat(2, 1, 90);
        var b = Flat(2, 1, 90);
        b.Rgba[4] = 200;
        var result = ImageComparer.Compare(a, b, 8, out var diff, makeDiff: true);
        Assert.Equal(1, result.DifferingPixels);
        Assert.True(diff!.Rgba[4] > 128 && diff.Rgba[5] == 0);
        Assert.Equal(30, diff.Rgba[0]);
    }

    [Fact]
    public void DifferentSizesAreRejected() =>
        Assert.Throws<ArgumentException>(() => ImageComparer.Compare(Flat(2, 2, 0), Flat(3, 2, 0), 0, out _));

    [Fact]
    public void PngEncoderOutputLoadsBack()
    {
        var path = Path.Combine(Path.GetTempPath(), $"png-roundtrip-{Environment.ProcessId}.png");
        try
        {
            var picture = new Picture(3, 2, [.. Enumerable.Range(0, 24).Select(i => (byte)(i * 10))]);
            PngEncoder.Save(path, 3, 2, picture.Rgba);
            Assert.Equal(picture.Rgba, Picture.Load(path).Rgba);
        }
        finally { File.Delete(path); }
    }
}
