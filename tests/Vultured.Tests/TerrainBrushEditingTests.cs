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

    private static Scene Load(string json) => SceneSerializer.Load(json, _ => null, _ => null);

    [Fact]
    public void A_stroke_of_paint_is_one_step_whatever_its_touches()
    {
        var scene = Ground();
        var history = new EditHistory(scene);
        var before = SceneSerializer.Save(scene);
        var stroke = new BrushStroke(scene, "Paint terrain", settingsOnly: true);
        var shown = 0;
        for (var touch = 0; touch < 20; touch++)
            stroke.Apply(TerrainPathEditing.Painted(scene.Landscape!, null, new(1, new(touch, 0), 3, 0.5f, 0.5f)), () => shown++);
        Assert.Equal((20, 0), (shown, history.Position));
        Assert.True(stroke.Record(history));
        Assert.Equal((1, 1L), (history.Position, history.Edits));
        Assert.Equal(20, scene.Landscape!.Brushes!.Length);
        history.Jump(0, scene, json => scene = Load(json));
        Assert.Equal(before, SceneSerializer.Save(scene));
        history.Jump(1, scene, json => scene = Load(json));
        Assert.Equal(20, scene.Landscape!.Brushes!.Length);

        // The next stroke is a step of its own, and one that touched nothing is none.
        stroke = new(scene, "Paint terrain", settingsOnly: true);
        stroke.Apply(TerrainPathEditing.Painted(scene.Landscape, null, new(1, default, 3, 0.5f, 0.5f)), static () => { });
        Assert.True(stroke.Record(history));
        Assert.False(new BrushStroke(scene, "Paint terrain", settingsOnly: true).Record(history));
        Assert.Equal(2, history.Position);
    }

    [Fact]
    public void A_stroke_of_scatter_brings_back_what_it_added_and_removed()
    {
        var scene = Ground();
        var field = Heightfield.FromNormalized(HeightmapGenerator.Fbm(65, 7), 65, 64, 10, 0);
        var history = new EditHistory(scene);
        List<string> states = [SceneSerializer.Save(scene)];
        var paint = new BrushStroke(scene, "Paint scatter", settingsOnly: false);
        for (var touch = 0; touch < 4; touch++) scene.PaintScatter(field, new(touch * 5, 0), 8, "Bush", () => new Node("Bush"));
        Assert.True(paint.Record(history));
        states.Add(SceneSerializer.Save(scene));
        var erase = new BrushStroke(scene, "Erase scatter", settingsOnly: false);
        Assert.True(scene.EraseScatter(default, 6, "Bush") > 0);
        Assert.True(erase.Record(history));
        states.Add(SceneSerializer.Save(scene));
        Assert.Equal(2, history.Position);
        foreach (var position in new[] { 1, 0, 2, 0, 1 })
        {
            history.Jump(position, scene, json => scene = Load(json));
            Assert.Equal(states[position], SceneSerializer.Save(scene));
        }
    }

    [Fact]
    public void A_touch_that_cannot_be_shown_leaves_the_stroke_as_it_was()
    {
        var scene = Ground();
        var stroke = new BrushStroke(scene, "Paint terrain", settingsOnly: true);
        var landscape = scene.Landscape!;
        var shown = new List<LandscapeSettings?>();
        Assert.Throws<IOException>(() => stroke.Apply(landscape with { Seed = 9 }, () =>
        {
            shown.Add(scene.Landscape);
            if (shown.Count == 1) throw new IOException();
        }));
        Assert.Same(landscape, scene.Landscape);
        Assert.Same(landscape, shown[^1]);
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

    [Fact]
    public void Dragging_a_field_of_a_stamp_layer_reads_its_image_only_when_it_is_another()
    {
        var path = Directory.CreateTempSubdirectory("vultured-layers-").FullName;
        try
        {
            var editing = new LandscapeEditing(new ProjectAssets(path));
            var stamp = new TerrainEditLayer { Name = "Crater", Stamp = new("missing.png") };
            // Without the layer as it was, the missing file is found.
            Assert.ThrowsAny<Exception>(() => editing.ValidateEditLayer(stamp, 5));
            editing.ValidateEditLayer(stamp with { Opacity = 0.4f }, 5, stamp);
            Assert.ThrowsAny<Exception>(() => editing.ValidateEditLayer(stamp with { Stamp = new("other.png") }, 5, stamp));
            Assert.Throws<ArgumentException>(() => editing.ValidateEditLayer(stamp with { Opacity = 2 }, 5, stamp));
        }
        finally { Directory.Delete(path, recursive: true); }
    }
}
