using System.Numerics;

namespace Vultured.Tests;

public class ShadowCascadeTests
{
    private const uint MapSize = 2048;
    private const float Aspect = 16f / 9f;
    private static readonly Vector3 Sun = Vector3.Normalize(new Vector3(-0.7f, -1f, 0.35f));

    private static Camera CameraAt(Vector3 position, float yaw, float pitch) =>
        new() { Position = position, Yaw = yaw, Pitch = pitch };

    [Fact]
    public void SplitsIncreaseAndEndAtShadowDistance()
    {
        Span<float> splits = stackalloc float[ShadowCascades.Count];
        ShadowCascades.ComputeSplits(0.1f, 60f, splits);

        Assert.True(splits[0] > 0.1f);
        for (var i = 1; i < splits.Length; i++) Assert.True(splits[i] > splits[i - 1]);
        Assert.Equal(60f, splits[^1]);
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(1.3f, -0.4f)]
    [InlineData(-2.5f, 0.9f)]
    public void EverySliceCornerLandsInsideItsCascade(float yaw, float pitch)
    {
        var camera = CameraAt(new Vector3(12.3f, 4f, -7.7f), yaw, pitch);
        Span<float> splits = stackalloc float[ShadowCascades.Count];
        ShadowCascades.ComputeSplits(camera.Near, 60f, splits);
        Span<Vector3> corners = stackalloc Vector3[8];

        var near = camera.Near;
        foreach (var far in splits)
        {
            var cascade = ShadowCascades.Fit(camera, Aspect, near, far, Sun, MapSize, casterReach: 60f);
            ShadowCascades.SliceCorners(camera, Aspect, near, far, corners);
            foreach (var corner in corners)
            {
                var clip = Vector4.Transform(new Vector4(corner, 1), cascade.ViewProjection);
                const float e = 1e-3f;
                Assert.InRange(clip.X / clip.W, -1 - e, 1 + e);
                Assert.InRange(clip.Y / clip.W, -1 - e, 1 + e);
                Assert.InRange(clip.Z / clip.W, -e, 1 + e);
            }
            near = far;
        }
    }

    [Fact]
    public void LightSpaceOriginIsAWholeNumberOfTexels()
    {
        // Moving the camera must shift the shadow map in whole texels only, or the edges shimmer.
        var camera = CameraAt(new Vector3(3f, 2f, 5f), 0.4f, -0.2f);
        for (var step = 0; step < 20; step++)
        {
            camera.Position += new Vector3(0.037f, 0.011f, -0.053f);
            var cascade = ShadowCascades.Fit(camera, Aspect, 8f, 30f, Sun, MapSize, casterReach: 60f);

            AssertWhole(cascade.View.M41 / cascade.TexelSize);
            AssertWhole(cascade.View.M42 / cascade.TexelSize);
        }
    }

    [Fact]
    public void SubTexelCameraMoveLeavesTheCascadeUnchanged()
    {
        // Texel snapping is what keeps shadow edges still: a move far below one texel changes nothing.
        var camera = CameraAt(new Vector3(3.2f, 2.2f, 4.2f), 0.4f, -0.2f);
        var a = ShadowCascades.Fit(camera, Aspect, 0.1f, 8f, Sun, MapSize, casterReach: 60f);
        camera.Position += camera.Right * (a.TexelSize * 0.01f);
        var b = ShadowCascades.Fit(camera, Aspect, 0.1f, 8f, Sun, MapSize, casterReach: 60f);

        Assert.Equal(a.View.M41, b.View.M41, 3);
        Assert.Equal(a.View.M42, b.View.M42, 3);
    }

    [Fact]
    public void TurningTheCameraKeepsTheCascadeSize()
    {
        var a = ShadowCascades.Fit(CameraAt(Vector3.Zero, 0f, 0f), Aspect, 8f, 30f, Sun, MapSize, 60f);
        var b = ShadowCascades.Fit(CameraAt(Vector3.Zero, 2f, 0.7f), Aspect, 8f, 30f, Sun, MapSize, 60f);

        Assert.Equal(a.TexelSize, b.TexelSize, 5);
    }

    private static void AssertWhole(float texels) =>
        Assert.True(MathF.Abs(texels - MathF.Round(texels)) < 0.01f, $"{texels} is not a whole number of texels");
}
