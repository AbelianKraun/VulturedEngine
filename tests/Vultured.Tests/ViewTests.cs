using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured.Tests;

public class ViewTests
{
    [Theory]
    [InlineData(2, 1)]
    [InlineData(2, 2)]
    public void Split_tiles_cover_an_odd_sized_output_once(int columns, int rows)
    {
        var extent = new Extent2D(801, 603);
        var pixels = new byte[extent.Width * extent.Height];
        for (var y = 0; y < rows; y++)
        for (var x = 0; x < columns; x++)
        {
            var area = new ViewportRect((float)x / columns, (float)y / rows, 1f / columns, 1f / rows).Resolve(extent);
            for (var row = 0; row < area.Extent.Height; row++)
            for (var column = 0; column < area.Extent.Width; column++)
                pixels[(area.Offset.Y + row) * extent.Width + area.Offset.X + column]++;
        }

        Assert.All(pixels, pixel => Assert.Equal(1, pixel));
    }

    [Fact]
    public void Viewport_is_relative_to_its_target_and_can_round_to_zero_pixels()
    {
        var area = new ViewportRect(0.25f, 0.5f, 0.5f, 0.5f).Resolve(new Extent2D(320, 200));
        Assert.Equal(80, area.Offset.X);
        Assert.Equal(100, area.Offset.Y);
        Assert.Equal(160u, area.Extent.Width);
        Assert.Equal(100u, area.Extent.Height);
        Assert.Equal(0u, new ViewportRect(0, 0, 0.1f, 1).Resolve(new Extent2D(1, 200)).Extent.Width);
    }

    [Theory]
    [InlineData(-0.2f, 0, 1, 1)]
    [InlineData(0, 0, 0, 1)]
    [InlineData(0, 0.5f, 1, 0.75f)]
    [InlineData(float.NaN, 0, 1, 1)]
    [InlineData(0, 0, float.PositiveInfinity, 1)]
    public void Viewport_rejects_invalid_coordinates(float x, float y, float width, float height) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ViewportRect(x, y, width, height));

    [Fact]
    public void Each_camera_packs_its_projection_position_and_cluster_parameters_in_std140()
    {
        var camera = new Camera { Position = new Vector3(3, 5, 7), Yaw = 0.6f, Near = 0.5f, Far = 80f };
        var first = Renderer.FrameUniforms.ForCamera(camera, new Extent2D(640, 360));
        var orthographic = new Camera
        {
            Position = Vector3.One, Projection = ProjectionMode.Orthographic,
        };
        var second = Renderer.FrameUniforms.ForCamera(orthographic, new Extent2D(160, 320));
        Assert.Equal(camera.ViewProjection(640f / 360), first.ViewProjection);
        Assert.NotEqual(first.ViewProjection, second.ViewProjection);
        var identity = first.ViewProjection * first.InverseViewProjection;
        Assert.Equal(1f, identity.M11, 4);
        Assert.Equal(1f, identity.M44, 4);

        var firstFloats = MemoryMarshal.Cast<Renderer.FrameUniforms, float>(new ReadOnlySpan<Renderer.FrameUniforms>(in first));
        var secondFloats = MemoryMarshal.Cast<Renderer.FrameUniforms, float>(new ReadOnlySpan<Renderer.FrameUniforms>(in second));
        Assert.Equal(736, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.WeatherProjection)).ToInt32());
        Assert.Equal(800, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.Weather)).ToInt32());
        Assert.Equal(848, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.WeatherDrift)).ToInt32());
        Assert.Equal(864, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.ShadowViewDepth)).ToInt32());
        Assert.Equal(896, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.ReflectionDepth)).ToInt32());
        Assert.Equal(912, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.RayEffects)).ToInt32());
        Assert.Equal(928, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.ProbeOriginSpacing)).ToInt32());
        Assert.Equal(944, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.ProbeCountsDistance)).ToInt32());
        Assert.Equal(976, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.OrthographicViewDepth)).ToInt32());
        Assert.Equal(992, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.DecalView)).ToInt32());
        Assert.Equal(1008, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.ProjectorView)).ToInt32());
        Assert.Equal(1024, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.Projectors)).ToInt32());
        Assert.Equal(1536, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.SoftShadows)).ToInt32());
        Assert.Equal(1552, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.ShadowTiles)).ToInt32());
        Assert.Equal(4752, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.LocalShadows)).ToInt32());
        Assert.Equal(128, Marshal.SizeOf<Renderer.GpuProjector>());
        Assert.Equal(6032, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.ReflectionProbeCount)).ToInt32());
        Assert.Equal(6048, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.ReflectionProbes)).ToInt32());
        Assert.Equal(8096, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.Wind)).ToInt32());
        Assert.Equal(112, Marshal.SizeOf<WindSource>());
        Assert.Equal(9920, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.LightMasks)).ToInt32());
        Assert.Equal(9936, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.Underwater)).ToInt32());
        Assert.Equal(10720, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.CloudShadow)).ToInt32());
        Assert.Equal(10752, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.WeatherLook)).ToInt32());
        Assert.Equal(10784, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.WeatherRegions)).ToInt32());
        Assert.Equal(96, Marshal.SizeOf<GpuWeatherRegion>());
        Assert.Equal(11552, Marshal.OffsetOf<Renderer.FrameUniforms>(nameof(Renderer.FrameUniforms.GroundMarks)).ToInt32());
        Assert.Equal(11648, firstFloats.Length * sizeof(float));
        Assert.Equal(Vector4.Zero, first.OrthographicViewDepth);
        Assert.Equal(new Vector4(0, 0, -1, 1), second.OrthographicViewDepth);
        Assert.Equal(first.ViewProjection.M41, firstFloats[12]);
        Assert.Equal(new float[] { 3, 5, 7, 1 }, firstFloats.Slice(96, 4).ToArray());
        Assert.Equal(new float[] { 1, 1, 1, 1 }, secondFloats.Slice(96, 4).ToArray());
        Assert.Equal(new float[] { 640, 360, 0.5f, LightClusters.Slices / MathF.Log(160) }, firstFloats.Slice(132, 4).ToArray());
        Assert.Equal(new float[] { 160, 320, 0.1f }, secondFloats.Slice(132, 3).ToArray());
    }
}
