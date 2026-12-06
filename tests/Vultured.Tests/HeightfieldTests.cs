using System.Numerics;

namespace Vultured.Tests;

public class HeightfieldTests
{
    /// <summary>Plane rising 0.5 per metre along X, on a 17-sample grid of 16 m centred on the origin.</summary>
    private static Heightfield Ramp()
    {
        const int samples = 17;
        var heights = new float[samples * samples];
        for (var z = 0; z < samples; z++)
        for (var x = 0; x < samples; x++) heights[z * samples + x] = 0.5f * (x - 8);
        return new Heightfield(heights, samples, cellSize: 1f, origin: new Vector2(-8, -8));
    }

    private static Heightfield Flat(float height)
    {
        var heights = new float[9 * 9];
        Array.Fill(heights, height);
        return new Heightfield(heights, 9, 2f, new Vector2(-8, -8));
    }

    [Fact]
    public void Height_at_a_sample_is_the_sample()
    {
        var field = Ramp();
        Assert.Equal(2f, field.GetHeight(4, 3), 1e-5f);
        Assert.Equal(-4f, field.GetHeight(-8, -8), 1e-5f);
    }

    [Fact]
    public void Height_between_samples_is_bilinear()
    {
        var heights = new float[] { 0, 4, 8, 12 }; // 2x2: (0,0)=0 (1,0)=4 (0,1)=8 (1,1)=12
        var field = new Heightfield(heights, 2, 10f, Vector2.Zero);
        Assert.Equal(6f, field.GetHeight(5, 5), 1e-5f);
        Assert.Equal(2f, field.GetHeight(5, 0), 1e-5f);
        Assert.Equal(4f, field.GetHeight(0, 5), 1e-5f);
        Assert.Equal(3f, field.GetHeight(2.5f, 2.5f), 1e-5f);
    }

    [Fact]
    public void Height_outside_clamps_to_the_edge()
    {
        var field = Ramp();
        Assert.Equal(field.GetHeight(8, 0), field.GetHeight(100, 0), 1e-5f);
        Assert.Equal(field.GetHeight(-8, 0), field.GetHeight(-100, 0), 1e-5f);
    }

    [Fact]
    public void Normal_of_flat_ground_points_up()
    {
        var normal = Flat(3f).GetNormal(1.3f, -2.1f);
        Assert.Equal(0f, normal.X, 1e-5f);
        Assert.Equal(1f, normal.Y, 1e-5f);
        Assert.Equal(0f, normal.Z, 1e-5f);
    }

    [Fact]
    public void Normal_of_a_ramp_tilts_against_the_slope()
    {
        var normal = Ramp().GetNormal(0.3f, 0.7f);
        var expected = Vector3.Normalize(new Vector3(-0.5f, 1, 0));
        Assert.Equal(expected.X, normal.X, 1e-4f);
        Assert.Equal(expected.Y, normal.Y, 1e-4f);
        Assert.Equal(0f, normal.Z, 1e-4f);
    }

    [Fact]
    public void Ray_straight_down_hits_flat_ground_at_its_height()
    {
        Assert.True(Flat(10f).Raycast(new Vector3(1, 50, 1), -Vector3.UnitY, 1000f, out var distance));
        Assert.Equal(40f, distance, 1e-3f);
    }

    [Fact]
    public void Ray_meets_a_ramp_where_the_algebra_says()
    {
        // Ray from (-6, 10, 0) heading (1, -1, 0) meets y = 0.5x where 10 - t = 0.5 (-6 + t), t = 13 / 1.5.
        var direction = new Vector3(1, -1, 0);
        Assert.True(Ramp().Raycast(new Vector3(-6, 10, 0), direction, 1000f, out var distance));
        var hit = new Vector3(-6, 10, 0) + Vector3.Normalize(direction) * distance;
        var along = 13f / 1.5f;
        Assert.Equal(-6 + along, hit.X, 1e-3f);
        Assert.Equal(0.5f * hit.X, hit.Y, 1e-3f);
    }

    [Fact]
    public void Ray_pointing_away_or_too_short_misses()
    {
        var field = Flat(0f);
        Assert.False(field.Raycast(new Vector3(0, 10, 0), Vector3.UnitY, 1000f, out _));
        Assert.False(field.Raycast(new Vector3(0, 10, 0), -Vector3.UnitY, 5f, out _));
        Assert.False(field.Raycast(new Vector3(100, 10, 0), -Vector3.UnitY, 1000f, out _)); // Beside the terrain.
    }

    [Fact]
    public void Ray_starting_below_the_surface_hits_immediately()
    {
        Assert.True(Flat(10f).Raycast(new Vector3(0, 2, 0), Vector3.UnitX, 100f, out var distance));
        Assert.Equal(0f, distance, 1e-4f);
    }

    [Fact]
    public void Raycast_agrees_with_height_on_rough_terrain()
    {
        var field = Heightfield.FromNormalized(HeightmapGenerator.Fbm(65, 3), 65, 128f, 30f);
        var origin = new Vector3(-50, 80, -40);
        for (var i = 0; i < 20; i++)
        {
            var direction = Vector3.Normalize(new Vector3(0.5f + i * 0.05f, -0.4f, 0.3f - i * 0.02f));
            if (!field.Raycast(origin, direction, 1000f, out var distance)) continue;
            var hit = origin + direction * distance;
            Assert.Equal(field.GetHeight(hit.X, hit.Z), hit.Y, 1e-2f);
        }
    }

    [Fact]
    public void Generated_heightmap_is_deterministic_and_normalised()
    {
        var a = HeightmapGenerator.Fbm(33, seed: 5);
        var b = HeightmapGenerator.Fbm(33, seed: 5);
        var c = HeightmapGenerator.Fbm(33, seed: 6);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.Equal(0f, a.Min(), 1e-6f);
        Assert.Equal(1f, a.Max(), 1e-6f);
    }

    [Fact]
    public void Raw16_loads_little_endian_samples()
    {
        var bytes = new byte[] { 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0 };
        var heights = HeightmapLoader.DecodeRaw16(bytes, out var samples);
        Assert.Equal(2, samples);
        Assert.Equal(new[] { 0f, 1f, 1f, 0f }, heights);
        Assert.Throws<InvalidDataException>(() => HeightmapLoader.DecodeRaw16(new byte[6], out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Png16_decodes_every_filter(int filter)
    {
        const int size = 4;
        var expected = new ushort[size * size];
        for (var i = 0; i < expected.Length; i++) expected[i] = (ushort)(i * 4000 + (i % 3) * 77);
        var png = PngWriter.Grayscale16(expected, size, filter);

        var heights = HeightmapLoader.DecodePng(png, out var samples);
        Assert.Equal(size, samples);
        for (var i = 0; i < expected.Length; i++) Assert.Equal(expected[i] / 65535f, heights[i], 1e-6f);
    }
}
