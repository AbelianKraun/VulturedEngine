using System.Numerics;

namespace Vultured.Tests;

public sealed class ToonTests
{
    [Theory]
    [InlineData(ShadingModel.Lit, false, 3, -1)]
    [InlineData(ShadingModel.Lit, true, 3, -1)]
    [InlineData(ShadingModel.Toon, true, 3, 0)]
    [InlineData(ShadingModel.Toon, false, 1, 2)]
    [InlineData(ShadingModel.Toon, false, 5, 5)]
    [InlineData(ShadingModel.Toon, false, 40, 16)]
    public void RampSelectorMatchesShaderContract(ShadingModel model, bool texture, int bands, float expected) =>
        Assert.Equal(expected, ToonMath.Ramp(model, texture, bands));

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(2.5f, 2.5f)]
    [InlineData(30, 12)]
    [InlineData(float.NaN, 0)]
    [InlineData(float.PositiveInfinity, 0)]
    public void OutlineWidthIsFiniteAndBounded(float value, float expected) =>
        Assert.Equal(expected, ToonMath.Width(value));

    [Theory]
    [InlineData(ProjectionMode.Perspective, 2)]
    [InlineData(ProjectionMode.Perspective, 60)]
    [InlineData(ProjectionMode.Orthographic, 2)]
    [InlineData(ProjectionMode.Orthographic, 60)]
    public void HullCullingPaddingIsInFramebufferPixels(ProjectionMode mode, float distance)
    {
        var camera = new Camera { Projection = mode, Position = Vector3.Zero };
        var projection = camera.ViewProjection(1280f / 720);
        var ordinary = new Frustum(projection);
        var padded = ToonMath.HullFrustum(projection, 1280, 720);
        var clipW = Vector4.Transform(new Vector4(0, 0, -distance, 1), projection).W;

        foreach (var (axis, extent, scale) in new[]
        {
            (Vector3.UnitX, 1280f, projection.M11),
            (Vector3.UnitY, 720f, projection.M22),
        })
        {
            Vector3 At(float pixels) => new Vector3(0, 0, -distance) + axis * (1 + 2 * pixels / extent) * clipW / scale;
            Assert.False(ordinary.Contains(At(11)));
            Assert.True(padded.Contains(At(11)));
            Assert.False(padded.Contains(At(13)));
        }
    }
}
