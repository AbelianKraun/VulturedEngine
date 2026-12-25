using System.Numerics;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>What the brushes of the editor do to a scene, its history and its edit layers.</summary>
public sealed class TerrainBrushEditingTests
{
    private static Scene Ground(params TerrainEditLayer[] layers)
    {
        var scene = SceneEditing.NewScene(demo: true);
        scene.Landscape = new() { Samples = 65, Size = 64, Height = 10, Scatter = new(1, 4, 1, 90), EditLayers = layers.Length == 0 ? null : layers };
        return scene;
    }

    [Fact]
    public void The_editor_says_why_an_edit_layer_takes_no_strokes()
    {
        var sculpt = new TerrainEditLayer { Name = "Hills" };
        var noise = new TerrainEditLayer { Name = "Bumps", Noise = new() };
        var off = new TerrainEditLayer { Name = "Hidden", Enabled = false };
        var clear = new TerrainEditLayer { Name = "Clear", Opacity = 0 };
        var settings = Ground(sculpt, noise, off, clear).Landscape!;
        Assert.Null(TerrainPathEditing.BrushProblem(settings, null));
        Assert.Null(TerrainPathEditing.BrushProblem(settings, sculpt.Id));
        Assert.Contains("'Bumps' makes its own ground", TerrainPathEditing.BrushProblem(settings, noise.Id));
        Assert.Contains("'Hidden' is turned off", TerrainPathEditing.BrushProblem(settings, off.Id));
        Assert.Contains("'Clear' has no opacity", TerrainPathEditing.BrushProblem(settings, clear.Id));
    }
}
