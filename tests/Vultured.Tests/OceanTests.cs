using System.Numerics;

namespace Vultured.Tests;

public class OceanTests
{
    [Fact]
    public void Jonswap_prefers_the_wind_direction_and_the_fetch_peak_moves_with_wind_speed()
    {
        const float speed = 16;
        var peak = OceanSpectrum.PeakFrequency(speed);
        var peakK = peak * peak / 9.81f;
        var downwind = new Vector2(peakK, 0);
        var wind = OceanSpectrum.WindDirection(0);
        var energy = OceanSpectrum.Energy(downwind, wind, speed);
        Assert.True(float.IsFinite(energy) && energy > 0);
        Assert.True(energy > OceanSpectrum.Energy(-downwind, wind, speed) * 50);
        Assert.True(energy > OceanSpectrum.Energy(downwind / 4, wind, speed));
        Assert.True(energy > OceanSpectrum.Energy(downwind * 4, wind, speed));
        Assert.True(peak > OceanSpectrum.PeakFrequency(2 * speed));
        Assert.Equal(0, OceanSpectrum.Energy(downwind, wind, 0));
        Assert.Equal(0, OceanSpectrum.Energy(Vector2.Zero, wind, speed));
    }

    [Theory]
    [InlineData(0.05f)]
    [InlineData(1.3f)]
    [InlineData(3.0f)]
    [InlineData(7.5f)]
    [InlineData(10.0f)]
    public void Cascade_weights_partition_spectral_energy(float wavenumber)
    {
        var sum = 0f;
        for (var i = 0; i < OceanSpectrum.Cascades; i++)
        {
            var weight = OceanSpectrum.BandWeight(wavenumber, i);
            Assert.InRange(weight, 0, 1);
            sum += weight;
        }
        Assert.Equal(1, sum, 6);
    }

    [Fact]
    public void Coarse_buoyancy_modes_are_seeded_periodic_and_time_varying()
    {
        var modes = OceanSpectrum.BuoyancyModes(16, 44);
        Assert.Equal(96, modes.Length);
        Assert.Equal(modes, OceanSpectrum.BuoyancyModes(16, 44));
        Assert.NotEqual(modes[0], OceanSpectrum.BuoyancyModes(16, 144)[0]);
        Assert.Empty(OceanSpectrum.BuoyancyModes(float.Epsilon, 44));
        var point = new Vector2(1.3f, -14.5f);
        var height = OceanSpectrum.Height(modes, point, 0.7f);
        Assert.InRange(MathF.Abs(height - OceanSpectrum.Height(modes, point + new Vector2(250, -250), 0.7f)), 0, 1e-4f);
        Assert.True(MathF.Abs(height - OceanSpectrum.Height(modes, point, 1.7f)) > 1e-3f);
    }

    [Fact]
    public void Preset_changes_keep_the_ripple_contribution_and_wind_changes_refresh_buoyancy()
    {
        var node = new Node("Ocean") { Components = new() { Water = new() { Shape = WaterShape.Infinite, Waves = WaterWaves.Ocean, Size = new(64, 64) } } };
        node.Transform.Position = new(0, 3, 0);
        var ocean = node.Runtime.Water!;
        Assert.True(ocean.Refresh());
        ocean.AdvanceClock(0.55f);
        var p = new Vector2(1.4f, -2.6f);
        var impulse = new WaterImpulse(ocean.Ripples.ToGrid(p), 2, 0.08f);
        ocean.Ripples.Impulse(in impulse);
        ocean.Ripples.Step();
        var ripple = ocean.Ripples.Height(p);
        Assert.True(ripple > 0);

        ocean.Settings = ocean.Settings with { Preset = WaterPreset.Stylized };
        Assert.Equal(3 + ToonWaves.Height(p, (float)ocean.Seconds) + ripple, ocean.GetHeight(p.X, p.Y), 5);
        var toonHeight = ocean.GetHeight(p.X, p.Y);
        ocean.Settings = ocean.Settings with { Preset = WaterPreset.Realistic };
        Assert.NotEqual(toonHeight, ocean.GetHeight(p.X, p.Y));
        ocean.Settings = ocean.Settings with { WindSpeed = 0 };
        Assert.Equal(3 + ripple, ocean.GetHeight(p.X, p.Y), 5);
        ocean.Settings = ocean.Settings with { WindSpeed = 16, WindDirectionDegrees = -30 };
        Assert.Equal(new Vector2(16, 330), ocean.OceanWind);
        Assert.NotEqual(3 + ripple, ocean.GetHeight(p.X, p.Y));
        ocean.Settings = ocean.Settings with { Preset = WaterPreset.Gerstner };
        Assert.Equal(3 + OceanWaves.Height(WaterBody.GerstnerWaves, p, (float)ocean.Seconds) + ripple, ocean.GetHeight(p.X, p.Y), 5);
        Assert.Throws<ArgumentException>(() => ocean.Settings = ocean.Settings with { WindSpeed = 40 });
    }

    [Fact]
    public void An_ocean_is_a_water_node_that_round_trips_with_the_scene()
    {
        var settings = new WaterSettings
        {
            Shape = WaterShape.Infinite, Waves = WaterWaves.Ocean, Preset = WaterPreset.Realistic, WindSpeed = 19, WindDirectionDegrees = 126,
        };
        var source = new Scene();
        source.Root.Add(new Node("Ocean") { Components = new() { Water = settings } }).Transform.Position = new(0, 2, 0);
        var text = SceneSerializer.Save(source);
        Assert.Contains("\"version\": 4", text);
        Assert.DoesNotContain("\"ocean\"", text);
        var ocean = SceneSerializer.Load(text, _ => null, _ => null).Root.Find("Ocean")!;
        Assert.Equal(settings, ocean.Components!.Water);
        Assert.Equal(2, ocean.Runtime.Water!.Level);
    }
}
