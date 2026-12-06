using System.Numerics;

namespace Vultured.Tests;

public class AtmosphereTests
{
    [Theory]
    [InlineData(0, 0, -1, 0)]
    [InlineData(6, 1, 0, 0)]
    [InlineData(12, 0, 1, 0)]
    [InlineData(18, -1, 0, 0)]
    public void Equatorial_sun_on_the_equinox(double hour, float x, float y, float z)
    {
        var clock = new TimeOfDay { Hour = hour };
        Assert.InRange(Vector3.Distance(clock.SunDirection, new Vector3(x, y, z)), 0f, 0.005f);
    }

    [Fact]
    public void Noon_at_northern_latitude_faces_south()
    {
        var clock = new TimeOfDay { Hour = 12, Latitude = 45 };
        Assert.Equal(new Vector3(0, MathF.Sqrt(0.5f), MathF.Sqrt(0.5f)), clock.SunDirection, VectorComparer.Instance);
        clock.Date = new DateOnly(2026, 6, 21);
        Assert.InRange(clock.SunDirection.Y, 0.92f, 0.94f);
    }

    [Fact]
    public void Moon_phase_and_direction_track_the_same_orbit()
    {
        var clock = new TimeOfDay { Date = new DateOnly(2000, 1, 6), Hour = 18.23 };
        Assert.InRange(clock.MoonPhase, 0, 0.001f);
        Assert.Equal(clock.SunDirection, clock.MoonDirection, VectorComparer.Instance);
        clock.Date = clock.Date.AddDays(15);
        Assert.InRange(clock.MoonPhase, 0.99f, 1);
        Assert.InRange(Vector3.Dot(clock.SunDirection, clock.MoonDirection), -1, -0.99f);
    }

    [Fact]
    public void Simulated_steps_wrap_the_date_forward_and_backward()
    {
        var clock = new TimeOfDay { Hour = 23.75, Speed = 1 };
        var initialDate = clock.Date;
        for (var i = 0; i < 60; i++) clock.Advance(1d / 60);
        Assert.Equal(initialDate.AddDays(1), clock.Date);
        Assert.Equal(0.75, clock.Hour, 10);
        clock.Speed = -1;
        clock.Advance(1);
        Assert.Equal(initialDate, clock.Date);
        Assert.Equal(23.75, clock.Hour, 10);
        clock.Speed = 0;
        clock.Advance(50);
        Assert.Equal(23.75, clock.Hour, 10);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(0.12, 0.08)]
    [InlineData(0.45, 0.5)]
    [InlineData(0.98, 0.95)]
    [InlineData(1, 1)]
    public void Transmittance_lut_coordinates_round_trip(double u, double v)
    {
        var (radius, mu) = AtmosphereModel.TransmittanceRay(u, v);
        var uv = AtmosphereModel.TransmittanceUv(radius, mu);
        Assert.Equal(u, uv.U, 9);
        Assert.Equal(v, uv.V, 9);
    }

    [Theory]
    [InlineData(6360.002, 0)]
    [InlineData(6360.002, 0.49)]
    [InlineData(6360.002, 0.5)]
    [InlineData(6360.002, 0.51)]
    [InlineData(6370, 0.9)]
    [InlineData(6459, 1)]
    public void Sky_view_lut_round_trips_above_and_below_the_horizon(double radius, double v)
    {
        var mu = AtmosphereModel.SkyViewCosine(radius, v);
        Assert.Equal(v, AtmosphereModel.SkyViewV(radius, mu), 7);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.02f)]
    [InlineData(0.5f)]
    [InlineData(1f)]
    public void Froxel_depth_round_trips(float slice)
    {
        const float far = 20;
        Assert.Equal(slice, AtmosphereModel.FroxelSlice(AtmosphereModel.FroxelDistance(slice, far), far), 6);
    }

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(0.003f, 1f)]
    [InlineData(0.0165f, 0.5f)]
    [InlineData(0.03f, 0f)]
    [InlineData(10f, 0f)]
    public void Stars_fade_with_linear_sky_luminance(float luminance, float expected) =>
        Assert.Equal(expected, AtmosphereModel.StarFade(luminance), 6);

    [Fact]
    public void Atmospheric_transmittance_dims_and_reddens_the_sun_as_it_sets()
    {
        const float altitude = 0.01f;
        var noon = AtmosphereModel.DirectTransmittance(altitude, 1, AtmosphereModel.SunRadius);
        var sunset = AtmosphereModel.DirectTransmittance(altitude, 0, AtmosphereModel.SunRadius);
        Assert.True(noon.X > sunset.X && sunset.X > sunset.Y && sunset.Y > sunset.Z && sunset.Z > 0);
        Assert.Equal(Vector3.Zero, AtmosphereModel.DirectTransmittance(altitude, -0.1f, AtmosphereModel.SunRadius));
        Assert.True(AtmosphereModel.Exposure(-0.2f) > AtmosphereModel.Exposure(0.12f));
    }

    [Theory]
    [InlineData(0.5f, false)]
    [InlineData(1.5f, true)]
    public void Ibl_refresh_checks_the_angle_since_the_previous_bake(float degrees, bool expected)
    {
        var angle = degrees * MathF.PI / 180;
        var previous = new IblMaps.AtmosphereSample(Vector3.UnitY, Vector4.Zero, 0);
        var current = previous with { Sun = new Vector3(MathF.Sin(angle), MathF.Cos(angle), 0) };
        Assert.Equal(expected, current.Changed(in previous));
    }
}
