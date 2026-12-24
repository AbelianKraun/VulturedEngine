using System.Numerics;

namespace Vultured.Tests;

public class VegetationTests
{
    private static Heightfield Flat() => new(new float[65 * 65], 65, 2f, new Vector2(-64));

    private static SplatMap Splat(Heightfield field) => new(128, field.Origin, field.WorldSize);

    [Fact]
    public void Poisson_points_keep_their_minimum_distance_and_stay_inside()
    {
        var points = PoissonDisk.Sample(new Vector2(-50), 100f, 5f, new Random(1), _ => true);
        Assert.True(points.Count > 150, "a 100 m square with 5 m spacing should hold hundreds of points");
        for (var i = 0; i < points.Count; i++)
        {
            Assert.InRange(points[i].X, -50f, 50f);
            Assert.InRange(points[i].Y, -50f, 50f);
            for (var j = i + 1; j < points.Count; j++)
                Assert.True(Vector2.Distance(points[i], points[j]) >= 5f - 1e-4f);
        }
    }

    [Fact]
    public void Poisson_points_are_deterministic_for_a_seed()
    {
        var a = PoissonDisk.Sample(Vector2.Zero, 40f, 4f, new Random(9), _ => true);
        var b = PoissonDisk.Sample(Vector2.Zero, 40f, 4f, new Random(9), _ => true);
        Assert.Equal(a, b);
    }

    [Fact]
    public void Poisson_fills_every_island_the_rules_leave()
    {
        // Two disjoint regions: a single fill from one seed would reach only one of them.
        var points = PoissonDisk.Sample(Vector2.Zero, 100f, 4f, new Random(2), p => p.X < 20 || p.X > 80);
        Assert.Contains(points, p => p.X < 20);
        Assert.Contains(points, p => p.X > 80);
        Assert.DoesNotContain(points, p => p.X is >= 20 and <= 80);
    }

    [Fact]
    public void Poisson_keeps_clear_of_points_to_avoid()
    {
        var avoid = new PointGrid(Vector2.Zero, 100f, 4f);
        var existing = PoissonDisk.Sample(Vector2.Zero, 100f, 10f, new Random(3), _ => true);
        foreach (var p in existing) avoid.Add(p);
        var points = PoissonDisk.Sample(Vector2.Zero, 100f, 3f, new Random(4), _ => true, avoid, avoidRadius: 4f);
        foreach (var p in points)
            foreach (var q in existing)
                Assert.True(Vector2.Distance(p, q) >= 4f - 1e-4f);
    }

    [Fact]
    public void Rules_confine_plants_to_their_layer_height_and_slope()
    {
        var field = Flat();
        var splat = Splat(field);
        splat.Paint(2, new Vector2(-40, 0), 30f, 1f, 0f); // Rock on the left: grass layer 0 elsewhere.
        var kind = VegetationMeshes.ConiferKind() with { MinSpacing = 5f, MinLayerWeight = 0.9f };

        var plants = VegetationScatter.Scatter(field, splat, [kind], seed: 1)[0];
        Assert.NotEmpty(plants);
        Assert.All(plants, p => Assert.True(splat.Sample(p.PositionYaw.X, p.PositionYaw.Z)[0] >= 0.9f));

        var tooHigh = kind with { MaxHeight = -10f };
        Assert.Empty(VegetationScatter.Scatter(field, splat, [tooHigh], 1)[0]);
    }

    [Fact]
    public void Plants_stand_on_the_ground_with_valid_variation()
    {
        var heights = new float[65 * 65];
        for (var z = 0; z < 65; z++)
        for (var x = 0; x < 65; x++) heights[z * 65 + x] = x * 0.2f; // Gentle slope.
        var field = new Heightfield(heights, 65, 2f, new Vector2(-64));
        var kind = VegetationMeshes.BushKind() with { MinScale = 0.5f, MaxScale = 2f, Density = 1f };
        foreach (var p in VegetationScatter.Scatter(field, Splat(field), [kind], 1)[0])
        {
            Assert.Equal(field.GetHeight(p.PositionYaw.X, p.PositionYaw.Z) - 0.05f, p.PositionYaw.Y, 1e-3f);
            Assert.InRange(p.ScaleTint.X, 0.5f, 2f);
            Assert.InRange(p.ScaleTint.Y, 0f, 1f);
        }
    }

    [Fact]
    public void Later_kinds_keep_clear_of_earlier_ones()
    {
        var field = Flat();
        var trees = VegetationMeshes.ConiferKind() with { MinSpacing = 8f };
        var bushes = VegetationMeshes.BushKind() with { Density = 1f, ClearanceFromEarlierKinds = 3f };
        var result = VegetationScatter.Scatter(field, Splat(field), [trees, bushes], 5);
        foreach (var bush in result[1])
            foreach (var tree in result[0])
            {
                var d = Vector2.Distance(new Vector2(bush.PositionYaw.X, bush.PositionYaw.Z), new Vector2(tree.PositionYaw.X, tree.PositionYaw.Z));
                Assert.True(d >= 3f - 1e-3f);
            }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Tree_meshes_are_valid_and_the_far_version_is_cheaper(int which)
    {
        Func<bool, MeshData> build = which switch { 0 => VegetationMeshes.Conifer, 1 => VegetationMeshes.Broadleaf, _ => VegetationMeshes.Bush };
        var near = build(true);
        var far = build(false);
        Assert.Equal(0, near.Indices.Count % 3);
        Assert.All(near.Indices, i => Assert.True(i < near.Vertices.Count));
        Assert.True(far.Indices.Count < near.Indices.Count);
        Assert.All(near.Vertices, v => Assert.InRange(v.TexCoord.X, 0f, 1f));
        Assert.Contains(near.Vertices, v => v.TexCoord.X == 1f); // Has foliage.
        Assert.True(near.Vertices.Max(v => v.Position.Y) > 1f);
        Assert.True(near.Vertices.Min(v => v.Position.Y) >= -0.15f); // Stands on the ground, bushes sink a little.
    }
}
