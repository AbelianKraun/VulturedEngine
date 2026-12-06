using System.Numerics;

namespace Vultured.Tests;

public class GrassScatterTests
{
    private static Heightfield Flat() => new(new float[33 * 33], 33, 2f, new Vector2(-32));

    private static SplatMap Splat(Heightfield field) => new(64, field.Origin, field.WorldSize);

    [Fact]
    public void Count_follows_density_where_the_grass_layer_is_full()
    {
        var field = Flat();
        var blades = GrassScatter.Generate(field, Splat(field), new GrassSettings { Density = 4f }, new Vector2(-8), 16f, 0);
        // 16 x 16 m at 4 per m2 is 1024 candidates; all land on grass.
        Assert.InRange(blades.Count, 900, 1024);
    }

    [Fact]
    public void Density_scales_with_the_layer_weight()
    {
        var field = Flat();
        var half = Splat(field);
        half.Paint(1, Vector2.Zero, 100f, 0.5f, 0f); // Layer 0 weight 0.5 everywhere.
        var settings = new GrassSettings { Density = 8f, MinWeight = 0.1f };
        var full = GrassScatter.Generate(field, Splat(field), settings, new Vector2(-8), 16f, 0).Count;
        var partial = GrassScatter.Generate(field, half, settings, new Vector2(-8), 16f, 0).Count;
        Assert.InRange(partial / (float)full, 0.4f, 0.6f);
    }

    [Fact]
    public void Nothing_grows_where_another_layer_covers_the_ground()
    {
        var field = Flat();
        var splat = Splat(field);
        splat.Fill(2);
        Assert.Empty(GrassScatter.Generate(field, splat, new GrassSettings(), new Vector2(-8), 16f, 0));
    }

    [Fact]
    public void Nothing_grows_on_slopes_steeper_than_the_limit()
    {
        var heights = new float[33 * 33];
        for (var z = 0; z < 33; z++)
        for (var x = 0; x < 33; x++) heights[z * 33 + x] = x * 2f; // 45 degrees.
        var field = new Heightfield(heights, 33, 2f, new Vector2(-32));
        Assert.Empty(GrassScatter.Generate(field, Splat(field), new GrassSettings { MaxSlopeDegrees = 30f }, new Vector2(-8), 16f, 0));
        Assert.NotEmpty(GrassScatter.Generate(field, Splat(field), new GrassSettings { MaxSlopeDegrees = 50f }, new Vector2(-8), 16f, 0));
    }

    [Fact]
    public void Blades_stay_inside_the_patch_on_the_ground_and_are_deterministic()
    {
        var field = Flat();
        var splat = Splat(field);
        var min = new Vector2(0, -16);
        var a = GrassScatter.Generate(field, splat, new GrassSettings(), min, 16f, 3);
        var b = GrassScatter.Generate(field, splat, new GrassSettings(), min, 16f, 3);
        Assert.Equal(a, b);
        foreach (var blade in a)
        {
            Assert.InRange(blade.Position.X, min.X, min.X + 16f);
            Assert.InRange(blade.Position.Z, min.Y, min.Y + 16f);
            Assert.Equal(0f, blade.Position.Y, 1e-4f);
        }
    }

    [Fact]
    public void A_prefix_of_the_blades_is_spread_over_the_whole_patch()
    {
        var field = Flat();
        var blades = GrassScatter.Generate(field, Splat(field), new GrassSettings { Density = 8f }, new Vector2(-8), 16f, 0);
        var firstQuarter = blades.Take(blades.Count / 4).ToList();
        // Thinned by distance means any prefix must still cover every part of the patch.
        foreach (var (xHalf, zHalf) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            var inQuadrant = firstQuarter.Count(b => (b.Position.X > 0) == xHalf && (b.Position.Z > 0) == zHalf);
            Assert.InRange(inQuadrant, firstQuarter.Count / 8, firstQuarter.Count / 2);
        }
    }
}
