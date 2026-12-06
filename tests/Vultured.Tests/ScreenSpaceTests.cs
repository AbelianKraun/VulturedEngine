using System.Numerics;

namespace Vultured.Tests;

public sealed class ScreenSpaceTests
{
    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(1.5707963f, 0f)]
    [InlineData(0.7f, 0.4f)]
    [InlineData(-1.3f, -0.5f)]
    public void GtaoHorizonIntegralMatchesQuadrature(float horizon, float normalAngle)
    {
        const int steps = 4096;
        var step = MathF.Abs(horizon) / steps;
        var sign = MathF.Sign(horizon);
        var expected = 0f;
        for (var i = 0; i < steps; i++)
        {
            var angle = sign * (i + 0.5f) * step;
            expected += MathF.Cos(angle - normalAngle) * MathF.Abs(MathF.Sin(angle)) * step;
        }

        Assert.InRange(MathF.Abs(expected - ScreenSpaceMath.HorizonIntegral(horizon, normalAngle)), 0f, 1e-5f);
    }

    [Fact]
    public void GtaoFrontFacingSliceHasFullVisibilityWithoutOccluders()
    {
        var halfPi = MathF.PI / 2f;
        Assert.Equal(1f, ScreenSpaceMath.HorizonIntegral(-halfPi, 0f) + ScreenSpaceMath.HorizonIntegral(halfPi, 0f), 5);
        Assert.Equal(0f, ScreenSpaceMath.HorizonIntegral(0f, 0f));
    }

    [Theory]
    [InlineData(1u, 1u, 1)]
    [InlineData(3u, 1u, 2)]
    [InlineData(1u, 13u, 4)]
    [InlineData(1920u, 1080u, 11)]
    [InlineData(1024u, 1024u, 11)]
    public void HiZMipChainEndsAtOneByOne(uint width, uint height, int count)
    {
        Assert.Equal(count, ScreenSpaceMath.MipCount(width, height));
        Assert.Equal(1u, ScreenSpaceMath.MipSize(width, count - 1));
        Assert.Equal(1u, ScreenSpaceMath.MipSize(height, count - 1));
        if (count > 1)
            Assert.True(ScreenSpaceMath.MipSize(Math.Max(width, height), count - 2) > 1);
    }

    [Theory]
    [InlineData(1u, 1u, 0u, 0u, 1u)]
    [InlineData(8u, 4u, 3u, 6u, 8u)]
    [InlineData(5u, 2u, 0u, 0u, 3u)]
    [InlineData(5u, 2u, 1u, 2u, 5u)]
    [InlineData(7u, 3u, 1u, 2u, 5u)]
    public void HiZReductionIncludesEveryOverlappingSourceTexel(uint source, uint destination, uint cell, uint start, uint end)
    {
        Assert.Equal((start, end), ScreenSpaceMath.MipFootprint(cell, source, destination));
    }

    [Theory]
    [InlineData(-0.2f, 0.5f, 0f)]
    [InlineData(0f, 0.5f, 0f)]
    [InlineData(0.04f, 0.5f, 0.5f)]
    [InlineData(0.5f, 0.96f, 0.5f)]
    [InlineData(0.5f, 0.5f, 1f)]
    public void SsrEdgeFadeUsesTheNearestBorder(float x, float y, float expected) =>
        Assert.Equal(expected, ScreenSpaceMath.ReflectionEdgeFade(new Vector2(x, y)), 5);

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(0.35f, 1f)]
    [InlineData(0.5f, 0.5f)]
    [InlineData(0.65f, 0f)]
    [InlineData(1f, 0f)]
    public void SsrRoughnessFadeReachesIblAtTheCutoff(float roughness, float expected) =>
        Assert.Equal(expected, ScreenSpaceMath.ReflectionRoughnessFade(roughness), 5);
}
