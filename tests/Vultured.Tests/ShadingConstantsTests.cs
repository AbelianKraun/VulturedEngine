using System.Numerics;

namespace Vultured.Tests;

public sealed class ShadingConstantsTests
{
    [Fact]
    public void ToonConstantsUseTheDesktopRampSelectorAndLimits()
    {
        var toon = new SurfaceSettings
        {
            ShadingModel = ShadingModel.Toon, ToonBands = 40, ToonShadowThreshold = 2, ToonSpecularStrength = -1, ToonRimStrength = 0.4f,
        };
        Assert.Equal(new Vector4(16, 1, 0, 0.4f), ShadingConstants.Toon(toon, hasRamp: false));
        Assert.Equal(0, ShadingConstants.Toon(toon, hasRamp: true).X);
        Assert.Equal(-1, ShadingConstants.Toon(new SurfaceSettings(), hasRamp: true).X);
    }

    [Fact]
    public void OnlyLitSurfacesWithALightingLayerTakeTheLayeredPath()
    {
        var layers = new MaterialLayers { ClearCoat = 2, ClearCoatRoughness = 0.1f, SheenColor = new(0.5f, 2, 0.25f), SheenRoughness = 0.3f };
        var lit = new SurfaceSettings { Layers = layers };
        var coat = ShadingConstants.Coat(lit);
        Assert.Equal((1f, 0.1f, 1f), (coat.X, coat.Y, coat.W));
        Assert.Equal(0.04f, coat.Z, 6);
        Assert.Equal(new Vector4(0.5f, 1, 0.25f, 0.3f), ShadingConstants.Sheen(lit));
        Assert.Equal(Vector4.Zero, ShadingConstants.Coat(lit with { ShadingModel = ShadingModel.Toon }));
        Assert.Equal(Vector4.Zero, ShadingConstants.Sheen(lit with { ShadingModel = ShadingModel.Toon }));
        Assert.Equal(Vector4.Zero, ShadingConstants.Coat(new SurfaceSettings { Layers = MaterialLayers.Default }));
        // An index of refraction alone is a lighting layer: water's 1.33 reflects 2 % at normal incidence.
        var water = ShadingConstants.Coat(new SurfaceSettings { Layers = new MaterialLayers { IndexOfRefraction = 1.33f } });
        Assert.Equal(1, water.W);
        Assert.Equal(MathF.Pow(0.33f / 2.33f, 2), water.Z, 6);
    }

    [Theory]
    [InlineData(DisplacementMode.Parallax, true, 1)]
    [InlineData(DisplacementMode.Tessellation, true, 1)]
    [InlineData(DisplacementMode.Parallax, false, 0)]
    [InlineData(DisplacementMode.None, true, 0)]
    public void ReliefFallsBackToParallaxWithoutTessellation(DisplacementMode mode, bool heightMap, float expected)
    {
        var relief = ShadingConstants.Relief(new SurfaceSettings { DisplacementMode = mode, HeightScale = 0.05f, HeightMidLevel = 2 }, heightMap);
        Assert.Equal(expected, relief.W);
        if (expected != 0) Assert.Equal(new Vector4(0.05f, 1, 0, 1), relief);
    }

    [Fact]
    public void ScriptTurnsASurfaceToonThenCoatsIt()
    {
        var scene = new Scene();
        var ball = new Node("Ball") { Components = new NodeComponents { Surface = new SurfaceSettings() } };
        scene.Root.Add(ball);
        var app = new AppServices(null!, scene, null!, () => null!, _ => null, _ => null, _ => null, _ => null, _ => null,
            _ => { }, key => key, null!, null!, _ => null);
        using var session = new ScriptSession(scene, null!, app, null);
        session.Add(scene.Root, new ShadingScript(script =>
        {
            var node = script.Scene.Root.Find("Ball")!;
            node.Components = node.Components! with
            {
                Surface = node.Components.Surface! with { ShadingModel = ShadingModel.Toon, ToonBands = 4, OutlineWidth = 3 },
            };
            script.Scene.Rendering.Outlines.InvertedHull = true;
        }));
        var surface = ball.Components!.Surface!;
        Assert.Equal(4, ShadingConstants.Toon(surface, hasRamp: false).X);
        Assert.True(scene.Rendering.Outlines.InvertedHull);
        Assert.Equal(0, ShadingConstants.Coat(surface with { Layers = new MaterialLayers { ClearCoat = 1 } }).W);

        ball.Components = ball.Components with { Surface = surface with { ShadingModel = ShadingModel.Lit, Layers = new MaterialLayers { ClearCoat = 1 } } };
        Assert.Equal(-1, ShadingConstants.Toon(ball.Components.Surface!, hasRamp: false).X);
        Assert.Equal(1, ShadingConstants.Coat(ball.Components.Surface!).X);
    }

    private sealed class ShadingScript(Action<Behaviour> start) : Behaviour
    {
        public override void Start() => start(this);
    }
}
