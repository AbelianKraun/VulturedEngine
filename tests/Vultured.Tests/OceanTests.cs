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
        var ocean = WaterBody.Ocean(elevation: 3);
        ocean.AdvanceClock(0.55f);
        var p = new Vector2(1.4f, -2.6f);
        var impulse = new WaterImpulse(ocean.Ripples.ToGrid(p), 2, 0.08f);
        ocean.Ripples.Impulse(in impulse);
        ocean.Ripples.Step();
        var ripple = ocean.Ripples.Height(p);
        Assert.True(ripple > 0);

        ocean.Preset = WaterPreset.Stylized;
        Assert.Equal(3 + ToonWaves.Height(p, (float)ocean.Seconds) + ripple, ocean.GetHeight(p.X, p.Y), 5);
        var toonHeight = ocean.GetHeight(p.X, p.Y);
        ocean.Preset = WaterPreset.Realistic;
        Assert.NotEqual(toonHeight, ocean.GetHeight(p.X, p.Y));
        ocean.WindSpeed = 0;
        Assert.Equal(3 + ripple, ocean.GetHeight(p.X, p.Y), 5);
        ocean.WindSpeed = 16;
        ocean.WindDirectionDegrees = -30;
        Assert.Equal(330, ocean.WindDirectionDegrees);
        Assert.NotEqual(3 + ripple, ocean.GetHeight(p.X, p.Y));
        ocean.Preset = WaterPreset.Gerstner;
        Assert.Equal(3 + OceanWaves.Height(ocean.Waves, p, (float)ocean.Seconds) + ripple, ocean.GetHeight(p.X, p.Y), 5);
    }

    [Fact]
    public void Optional_scene_ocean_round_trips_and_is_cleared_with_the_scene()
    {
        var settings = new OceanSettings { Preset = WaterPreset.Realistic, Elevation = 2, WindSpeed = 19, WindDirectionDegrees = 126 };
        var scene = SceneSerializer.Load(SceneSerializer.Save(new Scene { Ocean = settings }), _ => null, _ => null);
        Assert.Equal(settings, scene.Ocean);
        scene.Clear();
        Assert.Null(scene.Ocean);
        Assert.Null(SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null).Ocean);
    }
}
