using System.Numerics;
using Vultured.Player;

namespace Vultured.Tests;

public sealed class AlpineMaterialsTests
{
    private sealed class AlpineWeathering : Behaviour
    {
        public override void Start()
        {
            var landscape = Scene.Landscape!;
            Scene.Landscape = landscape with { Options = landscape.Options with { AlpineMaterials = true } };
        }
    }

    [Fact]
    public void Script_can_accumulate_snow_in_hollows_and_expose_crests_without_changing_heights()
    {
        var scene = new Scene { Landscape = new() { Height = 50, SnowLine = 45, SnowMaxSlopeDegrees = 40 } };
        var baseline = scene.Landscape;
        var hollow = Shape(1);
        var crest = Shape(-1);
        using var scripts = new ScriptSession(scene, null!, null!, null);
        scripts.Add(scene.Root, new AlpineWeathering());

        var saved = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null).Landscape!;
        Assert.True(saved.Options.AlpineMaterials);
        Assert.True(Snow(hollow, saved) > Snow(crest, saved) + 0.1f);
        Assert.Equal(Snow(hollow, baseline), Snow(crest, baseline), 4);
        Assert.Equal(hollow[4, 4], crest[4, 4]);
    }

    private static Heightfield Shape(int sign) => new(Enumerable.Range(0, 81).Select(i =>
    {
        var (x, z) = (i % 9 - 4, i / 9 - 4);
        return 44 + sign * (x * x + z * z) * 0.2f;
    }).ToArray(), 9, 1, new Vector2(-4));

    private static float Snow(Heightfield field, LandscapeSettings settings)
    {
        var map = new SplatMap(9, field.Origin, field.WorldSize);
        map.AutoPaint(field, LandscapeEditing.LayerRules(settings));
        return map.Weights(4, 4).W;
    }
}
