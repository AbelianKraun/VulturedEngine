using System.Numerics;

namespace Vultured.Tests;

public class SplatMapTests
{
    private static SplatMap Map() => new(64, new Vector2(-32), 64f); // One texel per metre.

    private static float[] First(LayerWeights weights) => [weights[0], weights[1], weights[2], weights[3]];

    private static void AssertNormalised(SplatMap map)
    {
        for (var y = 0; y < map.Resolution; y++)
        for (var x = 0; x < map.Resolution; x++)
        {
            var w = map.Weights(x, y);
            Assert.Equal(1f, w[0] + w[1] + w[2] + w[3], 1e-4f);
            Assert.True(w[0] >= 0 && w[1] >= 0 && w[2] >= 0 && w[3] >= 0);
            var i = (y * map.Resolution + x) * 4;
            Assert.Equal(255, map.Slice(0)[i] + map.Slice(0)[i + 1] + map.Slice(0)[i + 2] + map.Slice(0)[i + 3]);
        }
    }

    [Fact]
    public void New_map_is_all_layer_zero()
    {
        var map = Map();
        Assert.Equal([1, 0, 0, 0], First(map.Sample(3, 4)));
        AssertNormalised(map);
    }

    [Fact]
    public void Painting_moves_weight_to_the_layer_and_keeps_the_sum_at_one()
    {
        var map = Map();
        map.Paint(2, new Vector2(0, 0), radius: 10, strength: 0.37f, falloff: 0.5f);
        map.Paint(1, new Vector2(5, 3), radius: 8, strength: 0.61f, falloff: 1f);
        map.Paint(3, new Vector2(-4, 2), radius: 6, strength: 0.2f, falloff: 0f);
        map.Paint(0, new Vector2(2, 2), radius: 12, strength: 0.9f, falloff: 0.3f);
        AssertNormalised(map);
    }

    [Fact]
    public void Full_strength_at_the_centre_takes_the_texel_completely()
    {
        var map = Map();
        map.Paint(1, new Vector2(0.5f, 0.5f), radius: 4, strength: 1f, falloff: 0.5f);
        var w = map.Sample(0.5f, 0.5f);
        Assert.Equal(1f, w[1], 1e-4f);
        Assert.Equal(0f, w[0], 1e-4f);
    }

    [Fact]
    public void Falloff_makes_the_brush_weaker_towards_the_rim_and_hard_edge_does_not()
    {
        var soft = Map();
        soft.Paint(1, Vector2.Zero, radius: 10, strength: 1f, falloff: 1f);
        var hard = Map();
        hard.Paint(1, Vector2.Zero, radius: 10, strength: 1f, falloff: 0f);

        Assert.True(soft.Sample(8, 0)[1] < soft.Sample(1, 0)[1]);
        Assert.Equal(1f, hard.Sample(8, 0)[1], 1e-4f);
        Assert.Equal(0f, hard.Sample(11, 0)[1], 1e-4f); // Outside the radius nothing changes.
    }

    [Fact]
    public void Repeated_strokes_accumulate_without_overshooting()
    {
        var map = Map();
        var previous = 0f;
        for (var i = 0; i < 10; i++)
        {
            map.Paint(2, Vector2.Zero, 5, 0.3f, 0f);
            var weight = map.Sample(0.5f, 0.5f)[2];
            Assert.True(weight > previous && weight <= 1f);
            previous = weight;
        }
        AssertNormalised(map);
    }

    [Fact]
    public void Paint_reports_the_changed_rectangle_and_clips_at_the_border()
    {
        var map = Map();
        map.TakeDirty();
        var changed = map.Paint(1, new Vector2(-32, -32), radius: 5, strength: 1f, falloff: 0f);
        Assert.Equal(0, changed.X);
        Assert.Equal(0, changed.Y);
        Assert.InRange(changed.Width, 5, 7);

        var dirty = map.TakeDirty();
        Assert.Equal(changed, dirty);
        Assert.True(map.TakeDirty().IsEmpty);
        Assert.True(map.Paint(1, new Vector2(500, 500), 5, 1f, 0f).IsEmpty); // Entirely off the map.
    }

    [Fact]
    public void Clamped_rectangles_merge_without_expanding_past_the_texture()
    {
        var a = new TexelRect(-3, 5, 6, 8).Clamp(10, 10);
        var b = new TexelRect(8, -4, int.MaxValue, 7).Clamp(10, 10);
        Assert.Equal(new TexelRect(0, 5, 3, 5), a);
        Assert.Equal(new TexelRect(8, 0, 2, 3), b);
        Assert.Equal(new TexelRect(0, 0, 10, 10), a.Union(b));
        Assert.Equal(a, a.Union(new TexelRect(10, 0, 1, 1).Clamp(10, 10)));
    }

    [Fact]
    public void Paint_updates_cpu_bytes_immediately_and_merges_strokes_until_taken()
    {
        var map = new SplatMap(8, Vector2.Zero, 8f);
        map.TakeDirty();
        Assert.Equal(new TexelRect(1, 2, 1, 1), map.Paint(2, new Vector2(1.5f, 2.5f), 0.4f, 0.5f, 0f));
        Assert.Equal([0.5f, 0f, 0.5f, 0f], First(map.Weights(1, 2)));
        Assert.Equal(new byte[] { 128, 0, 127, 0 }, map.Slice(0).Slice((2 * 8 + 1) * 4, 4).ToArray());
        Assert.Equal(new byte[] { 255, 0, 0, 0 }, map.Slice(0).Slice((2 * 8 + 2) * 4, 4).ToArray());
        Assert.Equal(new TexelRect(7, 0, 1, 1), map.Paint(3, new Vector2(7.5f, 0.5f), 0.4f, 1f, 0f));
        Assert.Equal(new TexelRect(1, 0, 7, 3), map.TakeDirty());
        Assert.True(map.TakeDirty().IsEmpty);
        Assert.True(map.Paint(3, new Vector2(7.5f, 0.5f), 0.4f, 1f, 0f).IsEmpty);
    }

    [Fact]
    public void Quantize_always_sums_to_255()
    {
        var random = new Random(4);
        Span<byte> bytes = stackalloc byte[4];
        for (var i = 0; i < 1000; i++)
        {
            var raw = new[] { (float)random.NextDouble(), (float)random.NextDouble(), (float)random.NextDouble(), (float)random.NextDouble() };
            var sum = raw.Sum();
            for (var l = 0; l < 4; l++) raw[l] /= sum;
            SplatMap.Quantize(raw, bytes);
            Assert.Equal(255, bytes[0] + bytes[1] + bytes[2] + bytes[3]);
        }
    }

    [Fact]
    public void Auto_paint_puts_steep_ground_on_rock_and_flat_low_ground_on_grass()
    {
        // 33 samples of 2 m: flat on the left half, a 45 degree ramp on the right half.
        const int samples = 33;
        var heights = new float[samples * samples];
        for (var z = 0; z < samples; z++)
        for (var x = 0; x < samples; x++) heights[z * samples + x] = x > 16 ? (x - 16) * 2f : 0f;
        var field = new Heightfield(heights, samples, 2f, new Vector2(-32));
        var map = new SplatMap(64, field.Origin, field.WorldSize);

        map.AutoPaint(field, [
            new SplatRule(0, MaxSlopeDegrees: 20f),
            new SplatRule(2, MinSlopeDegrees: 35f, Weight: 2f),
        ]);

        Assert.True(map.Sample(-20, 0)[0] > 0.99f, "flat ground is grass");
        Assert.True(map.Sample(20, 0)[2] > 0.99f, "the 45 degree ramp is rock");
        AssertNormalised(map);
    }

    [Fact]
    public void Auto_paint_height_rule_blends_over_its_fade_distance()
    {
        const int samples = 17;
        var heights = new float[samples * samples];
        for (var z = 0; z < samples; z++)
        for (var x = 0; x < samples; x++) heights[z * samples + x] = x * 1f; // Gentle ramp from 0 to 16 m.
        var field = new Heightfield(heights, samples, 4f, new Vector2(-32));
        var map = new SplatMap(64, field.Origin, field.WorldSize);

        map.AutoPaint(field, [new SplatRule(0, MaxHeight: 6f, HeightBlend: 4f), new SplatRule(3, MinHeight: 6f, HeightBlend: 4f)]);

        Assert.True(map.Sample(-30, 0)[0] > 0.95f); // Low end: grass.
        Assert.True(map.Sample(30, 0)[3] > 0.95f); // High end: snow.
        var middle = map.Sample(map.Origin.X + 6f * 4f, 0); // Height 6: both rules claim.
        Assert.InRange(middle[0], 0.2f, 0.8f);
        AssertNormalised(map);
    }

    [Fact]
    public void Default_textures_are_deterministic_tile_and_vary()
    {
        var a = TerrainTextures.Rock(64, 1);
        Assert.Equal(a, TerrainTextures.Rock(64, 1));
        Assert.NotEqual(a, TerrainTextures.Rock(64, 2));
        foreach (var texture in new[] { TerrainTextures.Grass(64, 1), TerrainTextures.Dirt(64, 1), a, TerrainTextures.Snow(64, 1) })
        {
            Assert.Equal(64 * 64 * 4, texture.Length);
            Assert.True(texture.Where((_, i) => i % 4 == 0).Distinct().Count() > 20, "texture is not flat");
            // Tiling: the seam between the last and first column is no rougher than inside the image.
            double seam = 0, inside = 0;
            for (var y = 0; y < 64; y++)
            {
                seam += Math.Abs(texture[(y * 64 + 63) * 4 + 1] - texture[(y * 64) * 4 + 1]);
                inside += Math.Abs(texture[(y * 64 + 31) * 4 + 1] - texture[(y * 64 + 32) * 4 + 1]);
            }
            Assert.True(seam <= inside * 2 + 64, "seam should be no worse than interior steps");
        }
    }
}
