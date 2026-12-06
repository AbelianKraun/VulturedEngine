using System.Numerics;

namespace Vultured.Tests;

public class AreaLightTests
{
    [Fact]
    public void Rect_bounding_sphere_contains_everything_within_range_of_the_rectangle()
    {
        var center = new Vector3(2, 3, 4);
        var right = new Vector3(1.5f, 0, 0);
        var up = new Vector3(0, 0.5f, 0);
        var sphere = RectBounds.BoundingSphere(center, right, up, 6f);
        Assert.Equal(center, sphere.Center);
        var rng = new Random(3);
        for (var i = 0; i < 2000; i++)
        {
            var onRect = center + right * (float)(rng.NextDouble() * 2 - 1) + up * (float)(rng.NextDouble() * 2 - 1);
            var direction = Vector3.Normalize(new Vector3((float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f));
            var reached = onRect + direction * (float)(rng.NextDouble() * 6);
            Assert.True(Vector3.Distance(reached, sphere.Center) <= sphere.Radius + 1e-4f);
        }
    }

    [Fact]
    public void Rect_light_lands_in_the_cluster_in_front_of_it()
    {
        var view = new ClusterView(MathF.Tan(0.45f), 16f / 9f, 0.1f, 100f);
        var sphere = RectBounds.BoundingSphere(new Vector3(0, 0, -10), Vector3.UnitX * 2, Vector3.UnitY, 3f);
        var ranges = new ClusterRange[LightClusters.Count];
        var indices = new uint[4096];
        var used = new ClusterAssigner().Assign(in view, [sphere], ranges, indices);
        Assert.True(used > 0);
        var hit = LightClusters.Index(LightClusters.TilesX / 2, LightClusters.TilesY / 2, LightClusters.SliceOf(10f, 0.1f, 100f));
        Assert.Equal(1u, ranges[hit].Count);
    }

    [Fact]
    public void Packing_a_rect_light_stores_its_normal_extents_colour_and_flags()
    {
        var light = new RectLight(new Vector3(1, 2, 3), Vector3.UnitX * 2, Vector3.UnitY, new Vector3(1, 0.5f, 0.25f), 4f, 12f, true);
        var gpu = LightPacking.Rect(in light, 5);
        Assert.Equal(new Vector4(1, 2, 3, 12), gpu.PositionRange);
        Assert.Equal(new Vector4(4, 2, 1, 0), gpu.ColorOffset);
        Assert.Equal(new Vector4(0, 0, 1, 0), gpu.DirectionScale); // right x up
        Assert.Equal(new Vector4(GpuLight.KindRect, 5, -1, 1), gpu.Extra);
        Assert.Equal(new Vector4(2, 0, 0, 0), gpu.AxisA);
        Assert.Equal(new Vector4(0, 1, 0, 0), gpu.AxisB);
    }

    [Fact]
    public void Packing_a_spot_cookie_maps_the_cone_edge_to_the_image_edge()
    {
        const float outer = 0.5f;
        var light = new SpotLight(Vector3.Zero, new Vector3(0, -0.3f, -1), Vector3.One, OuterAngle: outer);
        var gpu = LightPacking.Spot(in light, 2);
        Assert.Equal(2f, gpu.Extra.Y);
        var direction = Vector3.Normalize(light.Direction);
        var right = new Vector3(gpu.AxisA.X, gpu.AxisA.Y, gpu.AxisA.Z);
        var up = new Vector3(gpu.AxisB.X, gpu.AxisB.Y, gpu.AxisB.Z);
        // A ray on the cone's edge towards the image's right reaches x = 1; the axes stay perpendicular to the direction.
        var edge = Vector3.Normalize(direction + Vector3.Normalize(right) * MathF.Tan(outer));
        Assert.Equal(1f, Vector3.Dot(edge, right) / Vector3.Dot(edge, direction), 3);
        Assert.Equal(0f, Vector3.Dot(direction, right), 4);
        Assert.Equal(0f, Vector3.Dot(direction, up), 4);
        Assert.True(Vector3.Dot(Vector3.Normalize(up), Vector3.UnitY) > 0, "image top points up in the world");
    }

    [Fact]
    public void Point_cookie_packs_only_the_cube_layer_and_no_cookie_is_minus_one()
    {
        var point = new PointLight(Vector3.Zero, Vector3.One);
        Assert.Equal(new Vector4(GpuLight.KindPoint, -1, 3, 0), LightPacking.Point(in point, 3).Extra);
        Assert.Equal(-1f, LightPacking.Point(in point, -1).Extra.Z);
    }

    [Theory]
    [InlineData(0, 1f, 0f, 0f)]
    [InlineData(1, -1f, 0f, 0f)]
    [InlineData(2, 0f, 1f, 0f)]
    [InlineData(3, 0f, -1f, 0f)]
    [InlineData(4, 0f, 0f, 1f)]
    [InlineData(5, 0f, 0f, -1f)]
    public void Cube_generation_looks_along_each_faces_axis_at_its_centre(int face, float x, float y, float z)
    {
        var axis = new Vector3(x, y, z);
        var cube = CubeTexture.Generate(4, d => Vector3.Dot(d, axis) > 0.7f ? Vector3.One : Vector3.Zero);
        Assert.True(cube.Face(face)[(2 * 4 + 2) * 4] > 200);
        Assert.Equal(0, cube.Face(face ^ 1)[(2 * 4 + 2) * 4]);
    }
}
