using System.Numerics;
using Vultured.Player;

namespace Vultured.Tests;

public sealed class TerrainErosionTests
{
    [Fact]
    public void Runoff_cuts_more_deeply_downstream_and_deposits_sediment_on_the_flat()
    {
        const int side = 17;
        var heights = Enumerable.Range(0, side * side).Select(i => (float)Math.Max(0, 14 - i % side)).ToArray();
        var source = new Heightfield(heights, side, 2, new(-16));
        var settings = new ErosionSettings(Iterations: 1, Incision: 1, Deposition: 0, ThermalRate: 0);
        var cut = TerrainErosion.Apply(source, settings);
        var settled = TerrainErosion.Apply(source, settings with { Deposition = 1 });
        Assert.True(source[12, 8] - cut[12, 8] > source[1, 8] - cut[1, 8]);
        Assert.True(settled[14, 8] > cut[14, 8]);
        Assert.Equal(heights, source.Heights.ToArray());
        Assert.Equal(source.Origin, cut.Origin);
        Assert.Equal(source.CellSize, cut.CellSize);
        Assert.Equal(cut.Heights.ToArray(), TerrainErosion.Apply(source, settings).Heights.ToArray());
    }

    [Fact]
    public void Thermal_relaxation_conserves_mass_and_respects_the_angle_of_repose()
    {
        var heights = new float[81];
        heights[40] = 12;
        var peak = new Heightfield(heights, 9, 1, Vector2.Zero);
        var settings = new ErosionSettings(Incision: 0, TalusDegrees: 35);
        var result = TerrainErosion.Apply(peak, settings);
        Assert.InRange(result.MaxHeight, 0.01f, 11.99f);
        Assert.InRange(result.Heights.ToArray().Sum(), 11.999f, 12.001f);
        Assert.Equal(heights, TerrainErosion.Apply(peak, settings with { TalusDegrees = 90 }).Heights.ToArray());
        var flat = new Heightfield(new float[81], 9, 1, Vector2.Zero);
        Assert.Same(flat, TerrainErosion.Apply(flat, new()));
    }

    [Fact]
    public void Behaviour_changes_and_removes_erosion_and_restricts_snow_to_gentle_slopes()
    {
        var scene = new Scene { Landscape = new LandscapeSettings { Samples = 33, Height = 32 } };
        var editing = new LandscapeEditing(new ProjectAssets("."));
        var baseline = editing.Field(scene.Landscape);
        var script = new ErodeHills { Scene = scene, Node = scene.Root };
        script.Start();
        var first = editing.Field(scene.Landscape);
        Assert.NotEqual(baseline.Heights.ToArray(), first.Heights.ToArray());
        script.Update(new Time());
        var saved = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null).Landscape!;
        Assert.Equal(5, saved.Erosion!.Iterations);
        Assert.NotEqual(first.Heights.ToArray(), editing.Field(saved).Heights.ToArray());
        var ridge = new Heightfield(Enumerable.Range(0, 81).Select(i => 50f + Math.Max(0, i % 9 - 4) * 2).ToArray(),
            9, 1, Vector2.Zero);
        var map = new SplatMap(8, ridge.Origin, ridge.WorldSize);
        map.AutoPaint(ridge, LandscapeEditing.LayerRules(saved));
        Assert.True(map.Weights(1, 4).W > 0.5f);
        Assert.Equal(0, map.Weights(6, 4).W);
        script.Stop();
        Assert.Equal(baseline.Heights.ToArray(), editing.Field(scene.Landscape).Heights.ToArray());
    }

    [Fact]
    public void Validation_accepts_two_metre_samples_across_four_kilometres_and_rejects_invalid_controls()
    {
        var editing = new LandscapeEditing(new ProjectAssets("."));
        var settings = new LandscapeSettings { Size = 4096, Samples = 2049 };
        editing.Validate(settings);
        Assert.Throws<ArgumentException>(() => editing.Validate(settings with { Samples = 2081 }));
        Assert.Throws<ArgumentException>(() => editing.Validate(settings with { SnowMaxSlopeDegrees = 91 }));
        Assert.Throws<ArgumentException>(() => editing.Validate(settings with { SnowLine = float.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => editing.Validate(settings with { Erosion = new(Iterations: 0) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ErosionSettings(Incision: float.NaN).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ErosionSettings(ThermalRate: 1.1f).Validate());
    }

    private sealed class ErodeHills : Behaviour
    {
        public override void Start() => Scene.Landscape = Scene.Landscape! with
        {
            Erosion = new(Iterations: 1), SnowLine = 45, SnowMaxSlopeDegrees = 34,
        };

        public override void Update(Time time) => Scene.Landscape = Scene.Landscape! with
        {
            Erosion = Scene.Landscape.Erosion! with { Iterations = 5 },
        };

        public override void Stop() => Scene.Landscape = Scene.Landscape! with { Erosion = null };
    }
}
