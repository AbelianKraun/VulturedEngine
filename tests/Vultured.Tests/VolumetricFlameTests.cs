using System.Numerics;
using Vultured;

namespace Vultured.Tests;

public class VolumetricFlameTests
{
    [Fact]
    public void FlickerStaysInUnitRangeAndVaries()
    {
        float min = 1, max = 0;
        for (var i = 0; i < 2000; i++)
        {
            var f = VolumetricFlame.Flicker(i * 0.013f, seed: 2f);
            Assert.InRange(f, 0f, 1f);
            min = MathF.Min(min, f);
            max = MathF.Max(max, f);
        }
        Assert.True(max - min > 0.5f);
    }

    [Fact]
    public void FlickerIsDeterministicAndSeedDecorrelates()
    {
        Assert.Equal(VolumetricFlame.Flicker(1.7f, 1f), VolumetricFlame.Flicker(1.7f, 1f));
        Assert.NotEqual(VolumetricFlame.Flicker(1.7f, 1f), VolumetricFlame.Flicker(1.7f, 4f));
    }

    [Fact]
    public void BoundsStandOnThePositionAndRiseByHeight()
    {
        var flame = new VolumetricFlame { Position = new Vector3(1, 2, 3), Radius = 0.5f, Height = 2f };
        var (min, max) = flame.Bounds;
        var half = 0.5f * VolumetricFlame.BoundsScale;
        Assert.Equal(new Vector3(1 - half, 2, 3 - half), min);
        Assert.Equal(new Vector3(1 + half, 4, 3 + half), max);
    }

    [Fact]
    public void LightFollowsBrightnessRange()
    {
        var flame = new VolumetricFlame { Position = new Vector3(0, 1, 0), LightIntensity = 10f };
        var luminance = new List<float>();
        for (var i = 0; i < 500; i++)
        {
            flame.Update(i * 0.02f);
            var light = flame.CreateLight();
            Assert.InRange(flame.Brightness, VolumetricFlame.MinBrightness, VolumetricFlame.MaxBrightness);
            Assert.True(light.Position.Y > 1);
            luminance.Add(light.Color.X);
        }
        Assert.True(luminance.Max() > luminance.Min());
    }

    [Fact]
    public void WarmTemperaturesAreRedderThanCool()
    {
        var candle = VolumetricFlame.ColorFromKelvin(1900f);
        Assert.True(candle.X > candle.Y && candle.Y > candle.Z);
        var daylight = VolumetricFlame.ColorFromKelvin(6500f);
        Assert.True(daylight.Z / daylight.X > candle.Z / candle.X);
    }
}
