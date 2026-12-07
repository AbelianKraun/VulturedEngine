using System.Numerics;

namespace Vultured.Tests;

public class VolumetricFogTests
{
    [Theory]
    [InlineData(0.1f, 100f)]
    [InlineData(0.5f, 1200f)]
    public void ExponentialSlicesMatchClusterBoundariesAndInvert(float near, float far)
    {
        var logRange = FogMath.LogDepthRange(near, far);
        var ratio = MathF.Exp(logRange / FogMath.Slices);
        var previous = near;
        for (var slice = 0; slice <= FogMath.Slices; ++slice)
        {
            var depth = FogMath.SliceDepth(slice, near, logRange);
            Assert.InRange(MathF.Abs(FogMath.SliceCoordinate(depth, near, logRange) - slice), 0, 1e-5f);
            if (slice > 0) Assert.InRange(MathF.Abs(depth / previous - ratio), 0, 2e-6f);
            if (slice % 2 == 0)
                Assert.InRange(depth / LightClusters.SliceStart(slice / 2, near, far), 0.999999f, 1.000001f);
            previous = depth;
        }
        Assert.Equal(0, FogMath.SliceCoordinate(near / 2, near, logRange));
        Assert.Equal(FogMath.Slices, FogMath.SliceCoordinate(far * 2, near, logRange));
    }

    [Fact]
    public void WeatherThickensTheSceneFogButNeverThinsIt()
    {
        var rain = WeatherState.For(WeatherPreset.Rain);
        var clear = WeatherState.For(WeatherPreset.Clear);
        var dense = new VolumetricFogSettings { Enabled = true, Density = 0.15f };
        var thin = new VolumetricFogSettings { Enabled = true, Density = 0.002f };
        var off = new VolumetricFogSettings { Enabled = false, Density = 0.15f };

        Assert.Equal(0.15f, FogMath.Density(dense, rain));
        Assert.Equal(0.15f, FogMath.Density(dense, clear));
        Assert.Equal(rain.FogDensity, FogMath.Density(thin, rain));
        Assert.Equal(rain.FogDensity, FogMath.Density(off, rain));
        Assert.Equal(0, FogMath.Density(off, clear));
        Assert.Equal(0.15f, FogMath.Density(dense, null));
    }

    [Theory]
    [InlineData(-0.95f)]
    [InlineData(-0.4f)]
    [InlineData(0f)]
    [InlineData(0.4f)]
    [InlineData(0.95f)]
    public void HenyeyGreensteinIntegratesToOneOverTheSphere(float anisotropy)
    {
        const int steps = 32768;
        double sum = 0;
        for (var i = 0; i < steps; i++)
        {
            var cosine = -1 + (i + 0.5f) * (2f / steps);
            sum += FogMath.Phase(cosine, anisotropy);
        }
        Assert.InRange(sum * (4 * Math.PI / steps), 0.999, 1.001);
        Assert.Equal(FogMath.Phase(-0.8f, -anisotropy), FogMath.Phase(0.8f, anisotropy));
    }

    [Fact]
    public void IntegratingHomogeneousFogMatchesBeerLambert()
    {
        const float extinction = 0.3f;
        var inScattering = new Vector3(0.2f, 0.4f, 0.9f);
        var accumulated = new Vector4(0, 0, 0, 1);
        for (var i = 0; i < 80; i++)
            accumulated = FogMath.Integrate(accumulated, extinction * inScattering, extinction, 0.1f);

        var transmission = MathF.Exp(-extinction * 8);
        var expected = new Vector4(inScattering * (1 - transmission), transmission);
        Assert.InRange(Vector4.Distance(expected, accumulated), 0, 2e-6f);
    }

    [Fact]
    public void FrontMediumAttenuatesScatteringBehindIt()
    {
        var empty = new Vector4(0, 0, 0, 1);
        Assert.Equal(empty, FogMath.Integrate(empty, Vector3.Zero, 0, 20));
        Assert.Equal(new Vector4(0, 2, 0, 1), FogMath.Integrate(empty, Vector3.UnitY, 0, 2));
        var front = FogMath.Integrate(empty, Vector3.UnitX, 1, 1);
        var both = FogMath.Integrate(front, Vector3.UnitZ, 1, 1);
        var transmission = MathF.Exp(-1);
        Assert.Equal(new Vector4(1 - transmission, 0, transmission * (1 - transmission), transmission * transmission), both);
    }

    [Fact]
    public void JitterIsDeterministicAndInsideTheCell()
    {
        for (uint frame = 0; frame < 1024; frame++)
        {
            var jitter = FogMath.Jitter(frame);
            Assert.Equal(jitter, FogMath.Jitter(frame + 1024));
            Assert.NotEqual(jitter, FogMath.Jitter(frame + 1));
            Assert.True(jitter.X is > 0 and < 1 && jitter.Y is > 0 and < 1 && jitter.Z is > 0 and < 1);
        }
    }

    [Fact]
    public void ClearVolumesThinAllFogInsideAndFadeAtTheirEdge()
    {
        var settings = new VolumetricFogSettings { Enabled = true, Density = 0.1f, HeightFalloff = 0 };
        var room = new Vector3(0, 1.5f, 0);
        settings.SetVolumes(
        [
            FogVolume.ClearBox(room, new Vector3(2, 1.5f, 2), 0.9f),
            FogVolume.Box(room, new Vector3(4), 0.2f),
        ]);

        // Inside, the clear volume keeps a tenth of the height fog and the added volume together, in any order.
        Assert.Equal(0.03f, FogMath.LocalDensity(settings, 0.1f, room), 5);
        // Over the soft outer quarter of the box the clearing fades: halfway through it, half of it applies.
        Assert.Equal(0.3f * (1 - 0.9f * 0.5f), FogMath.LocalDensity(settings, 0.1f, room + new Vector3(1.75f, 0, 0)), 5);
        // Past the box only the added volume remains.
        Assert.Equal(0.3f, FogMath.LocalDensity(settings, 0.1f, room + new Vector3(2.5f, 0, 0)), 5);

        // Overlapping clear volumes multiply what they leave.
        settings.SetVolumes([FogVolume.ClearSphere(room, 3, 0.5f), FogVolume.ClearSphere(room, 3, 0.5f)]);
        Assert.Equal(0.025f, FogMath.LocalDensity(settings, 0.1f, room), 5);

        var clear = FogVolume.ClearBox(room, Vector3.One, 0.4f);
        Assert.Equal((FogVolumeBlend.Clear, false, 0.4f), (clear.Blend, clear.IsSphere, clear.Amount));
        Assert.Equal(FogVolume.Box(room, Vector3.One, 0.4f), clear.With(FogVolumeBlend.Add));
        Assert.Equal(1, FogVolume.Box(room, Vector3.One, 3).With(FogVolumeBlend.Clear).Amount);
        Assert.Throws<ArgumentOutOfRangeException>(() => FogVolume.ClearBox(room, Vector3.One, 1.2f));
        Assert.Throws<ArgumentOutOfRangeException>(() => FogVolume.ClearSphere(room, 1, -0.1f));
    }

    [Fact]
    public void ReplacingVolumesCopiesInputAndResetsHistoryOnlyForChanges()
    {
        var settings = new VolumetricFogSettings();
        var sphere = FogVolume.Sphere(Vector3.Zero, 2, 0.1f);
        var volumes = new[] { sphere };
        settings.SetVolumes(volumes);
        volumes[0] = FogVolume.Box(Vector3.One, Vector3.One, 0.2f);
        Assert.Equal(sphere, settings.Volumes[0]);
        var version = settings.HistoryVersion;
        settings.SetVolumes([sphere]);
        Assert.Equal(version, settings.HistoryVersion);
        settings.SetVolumes(volumes);
        Assert.Equal(version + 1, settings.HistoryVersion);
        Assert.Throws<ArgumentOutOfRangeException>(() => FogVolume.Sphere(Vector3.Zero, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.SetVolumes(new FogVolume[VolumetricFogSettings.MaxVolumes + 1]));
    }
}
