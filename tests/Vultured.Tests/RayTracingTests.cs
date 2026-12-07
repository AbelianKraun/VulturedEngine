using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured.Tests;

public sealed class RayTracingTests
{
    [Fact]
    public void InstanceMatchesVulkanSixtyFourByteLayout()
    {
        var world = new Matrix4x4(1, 2, 3, 0, 4, 5, 6, 0, 7, 8, 9, 0, 10, 11, 12, 1);
        var instance = new RayInstance(world, 0xabcdef, 0x42, 0x03, 0xffeeddccbbaa9900);
        var bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<RayInstance>(in instance));
        Assert.Equal(64, bytes.Length);
        Assert.Equal(new float[] { 1, 4, 7, 10, 2, 5, 8, 11, 3, 6, 9, 12 },
            MemoryMarshal.Cast<byte, float>(bytes[..48]).ToArray());
        Assert.Equal(0x42abcdefu, MemoryMarshal.Read<uint>(bytes[48..]));
        Assert.Equal(0x03000000u, MemoryMarshal.Read<uint>(bytes[52..]));
        Assert.Equal(0xffeeddccbbaa9900ul, MemoryMarshal.Read<ulong>(bytes[56..]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RayInstance(world, 0x1000000, 0, 0, 0));
    }

    [Fact]
    public void ProbeGridRoundTripsNonCubicCoordinatesWithoutAtlasOverlap()
    {
        var grid = new ProbeGrid(new Vector3(-2, 1, 4), 0.75f, 5, 3, 7);
        var tiles = new HashSet<(int, int)>();
        for (var index = 0; index < grid.Count; index++)
        {
            var (x, y, z) = grid.Coordinates(index);
            Assert.Equal(index, grid.Index(x, y, z));
            Assert.Equal(grid.Origin + new Vector3(x, y, z) * grid.Spacing, grid.Position(index));
            var tile = grid.AtlasTile(index);
            Assert.True(tiles.Add(tile));
            Assert.InRange(tile.X, 0, grid.AtlasWidth - ProbeGrid.TileSize);
            Assert.InRange(tile.Y, 0, grid.AtlasHeight - ProbeGrid.TileSize);
        }
        Assert.Equal(97, grid.Index(2, 1, 6));
        Assert.Equal((16, 152), grid.AtlasTile(97));
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.Index(5, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.Coordinates(-1));
    }

    [Fact]
    public void SceneRoundTripsAuthoredProbeVolumeAndRayMask()
    {
        var probes = new ProbeGrid(new(-2, 1, 4), 0.75f, 5, 3, 7);
        var scene = new Scene();
        scene.Rendering.RayTracing.DiffuseGlobalIllumination = true;
        scene.Rendering.RayTracing.Probes = probes;
        scene.Root.Add(new Node("Ray visibility") { Components = new() { MeshRenderer = new() { RayMask = 7 } } });

        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);

        Assert.True(loaded.Rendering.RayTracing.DiffuseGlobalIllumination);
        Assert.Equal(probes, loaded.Rendering.RayTracing.Probes);
        Assert.Equal(7, loaded.Root.Children.Single().MeshRenderer!.Settings.RayMask);
    }

    [Theory]
    [InlineData(0, 0, 1, 0.5f, 0.5f)]
    [InlineData(0, 0, -1, 1f, 1f)]
    [InlineData(1, 0, 0, 1f, 0.5f)]
    [InlineData(0, -1, 0, 0.5f, 0f)]
    [InlineData(-1, 2, -3, 1f / 6f, 11f / 12f)]
    public void OctahedralMappingMatchesAxesAndFoldedHemisphere(float x, float y, float z, float u, float v)
    {
        var direction = new Vector3(x, y, z);
        var uv = ProbeOctahedral.Encode(direction);
        Assert.InRange(Vector2.Distance(uv, new Vector2(u, v)), 0, 1e-6f);
        Assert.InRange(Vector3.Distance(ProbeOctahedral.Decode(uv), Vector3.Normalize(direction)), 0, 1e-6f);
    }

    [Fact]
    public void OctahedralMappingRoundTripsTheTileTexelCenters()
    {
        for (var y = 0; y < 8; y++)
        for (var x = 0; x < 8; x++)
        {
            var uv = new Vector2(x + 0.5f, y + 0.5f) / 8;
            Assert.InRange(Vector2.Distance(uv, ProbeOctahedral.Encode(ProbeOctahedral.Decode(uv))), 0, 1e-6f);
        }
    }
}
