using System.Diagnostics;
using System.Numerics;
using Vultured.Editor;
using Xunit.Abstractions;

namespace Vultured.Tests;

public sealed class TerrainStrokeTests(ITestOutputHelper output)
{
    private static (Scene Scene, Heightfield Field) Ground(int samples)
    {
        var scene = SceneEditing.NewScene(demo: true);
        scene.Landscape = new() { Samples = samples, Size = samples - 1, Height = 40, Scatter = new(1, 4, 1, 90) };
        return (scene, Field(scene));
    }

    private static Heightfield Field(Scene scene)
    {
        var settings = scene.Landscape!;
        return Heightfield.FromNormalized(HeightmapGenerator.Fbm(settings.Samples, settings.Seed), settings.Samples, settings.Size, settings.Height, settings.BaseHeight);
    }

    private static Scene Load(string json) => SceneSerializer.Load(json, _ => null, _ => null);

    [Fact]
    public void A_stroke_is_one_step_that_holds_what_it_moved_and_undo_and_redo_bring_the_same_scene_back()
    {
        var (scene, field) = Ground(129);
        scene.PaintScatter(field, Vector2.Zero, 60, "Bush", () => new Node("Bush"));
        var history = new EditHistory(scene);
        List<string> states = [SceneSerializer.Save(scene)];
        var random = new Random(4);
        for (var step = 0; step < 12; step++)
        {
            var stroke = new TerrainStroke(scene, field, null);
            var at = new Vector2(random.Next(-50, 50), random.Next(-50, 50));
            for (var touch = 0; touch < 10; touch++) stroke.Apply(new TerrainBrush((TerrainBrushMode)(step % 3), at + new Vector2(touch), 6) { Amount = 0.3f });
            if (step == 7) stroke.Apply((TerrainSculpt?)null);
            Assert.True(stroke.Record(history, "Sculpt"));
            states.Add(SceneSerializer.Save(scene));
        }
        Assert.Equal(12, history.Position);
        Assert.True(history.IsDirty);
        // At most four tiles of 32 x 32 samples and the bushes on them.
        Assert.All(history.Steps.Where((_, step) => step != 7), step => Assert.InRange(step.Changes.Keys.Count(key => key.Tile is not null), 1, 4));

        foreach (var position in new[] { 11, 6, 7, 8, 0, 12, 3, 4, 12, 0, 1 })
        {
            // Through the ground alone where no bush moved.
            history.Jump(position, scene, json => scene = Load(json), (layer, sculpt) => scene.Landscape = scene.Landscape!.WithSculpt(layer, sculpt));
            Assert.Equal(states[position], SceneSerializer.Save(scene));
            field.Sculpt = scene.Landscape!.Sculpt;
            var fresh = Field(scene);
            fresh.Sculpt = scene.Landscape.Sculpt;
            Assert.Equal(fresh.Heights.ToArray(), field.Heights.ToArray());
        }
        history.Jump(0, scene, json => scene = Load(json));
        Assert.False(history.IsDirty);

        // Nothing moved: nothing to undo.
        Assert.False(new TerrainStroke(scene, Field(scene), null).Record(history, "Sculpt"));
    }

    [Fact]
    public void An_edit_of_another_setting_leaves_the_sculpted_tiles_out_of_its_step()
    {
        var (scene, field) = Ground(129);
        new TerrainStroke(scene, field, null).Apply(new TerrainBrush(TerrainBrushMode.Noise, default, 60) { Amount = 5 });
        var history = new EditHistory(scene);
        var before = SceneEditState.Capture(scene, settingsOnly: true);
        scene.Landscape = scene.Landscape! with { Collision = true };
        Assert.True(history.Record("Collision", before, SceneEditState.Capture(scene, settingsOnly: true)));
        Assert.InRange(history.Bytes, 1, 1000);
        history.Jump(0, scene, json => scene = Load(json));
        Assert.Equal(16, scene.Landscape!.Sculpt!.TileCount);
    }

    [Fact]
    public void Undoing_a_stroke_on_the_largest_terrain_moves_only_its_tiles()
    {
        var (scene, field) = Ground(2049);
        // Every tile sculpted once.
        field.Sculpt = TerrainSculpt.FromOffsets([.. Enumerable.Range(0, 2049 * 2049).Select(i => MathF.Sin(i * 0.01f))], 2049);
        scene.Landscape = scene.Landscape! with { Sculpt = field.Sculpt };
        var history = new EditHistory(scene);
        var stroke = new TerrainStroke(scene, field, null);
        for (var touch = 0; touch < 30; touch++) stroke.Apply(new TerrainBrush(TerrainBrushMode.Raise, new(touch * 3, 0), 20) { Amount = 0.1f });
        var clock = Stopwatch.StartNew();
        stroke.Record(history, "Sculpt");
        output.WriteLine($"Record {clock.Elapsed.TotalMilliseconds:0.0} ms, {history.Bytes / 1024} KB");
        Assert.InRange(history.Bytes, 1, 200 * 1024);
        List<TexelRect> moved = [];
        field.HeightsChanged += change => moved.Add(change.Rect);
        clock.Restart();
        history.Jump(0, scene, _ => Assert.Fail("Undo went through the whole scene."), (_, sculpt) => field.Sculpt = sculpt);
        output.WriteLine($"Undo {clock.Elapsed.TotalMilliseconds:0.0} ms");
        Assert.False(history.IsDirty);
        Assert.Equal(scene.Landscape!.Sculpt!.Json(2100), field.Sculpt!.Json(2100));
        Assert.InRange(Assert.Single(moved).Width, 120, 130);
    }

    [Theory, InlineData(129, 257, true), InlineData(257, 129, true), InlineData(129, 257, false), InlineData(257, 129, false)]
    public void Strokes_before_and_after_another_resolution_undo_and_redo(int samples, int changed, bool fitted)
    {
        var (scene, field) = Ground(samples);
        var history = new EditHistory(scene);
        List<string> states = [SceneSerializer.Save(scene)];
        Stroke(new(-40, -40));
        Stroke(new(30, 30));

        var before = SceneEditState.Capture(scene, settingsOnly: true);
        var settings = scene.Landscape! with { Samples = changed };
        // Without it the scene keeps the tiles of the old resolution, as when another image takes the place of the heightmap.
        scene.Landscape = fitted ? new Player.LandscapeEditing(null!).Fit(settings) : settings;
        Assert.True(history.Record("Samples", before, SceneEditState.Capture(scene, settingsOnly: true)));
        states.Add(SceneSerializer.Save(scene));
        field = Field(scene);
        field.Sculpt = scene.Landscape!.Sculpt;
        Stroke(new(50, 50));

        foreach (var position in new[] { 3, 2, 1, 0, 1, 2, 3, 4, 0, 4 })
        {
            history.Jump(position, scene, json => scene = Load(json), (layer, sculpt) => scene.Landscape = scene.Landscape!.WithSculpt(layer, sculpt));
            Assert.Equal(states[position], SceneSerializer.Save(scene));
        }

        void Stroke(Vector2 at)
        {
            var stroke = new TerrainStroke(scene, field, null);
            stroke.Apply(new TerrainBrush(TerrainBrushMode.Raise, at, 6));
            Assert.True(stroke.Record(history, "Sculpt"));
            states.Add(SceneSerializer.Save(scene));
        }
    }
}
