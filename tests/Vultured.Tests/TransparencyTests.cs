using System.Numerics;

namespace Vultured.Tests;

/// <summary>The transparency mode a behaviour sets on its scene, and how each view then splits its transparent meshes.</summary>
public sealed class TransparencyTests
{
    private sealed class Script(Action<Scene, int> update) : Behaviour
    {
        private int _frame;
        public override void Update(Time time) => update(Scene, _frame++);
    }

    /// <summary>A view of a pane at each distance, given nearest first, and a refracting ball in the middle.</summary>
    private static TransparentDraws Draw(Scene scene, DebugView view)
    {
        var draws = new TransparentDraws();
        var weighted = WeightedTransparency.Applies(scene.Rendering.Transparency, view);
        foreach (var distance in new[] { 1f, 2, 3 })
            draws.Add(new RenderItem(null!, null!, Matrix4x4.CreateTranslation(0, 0, distance)), distance * distance, weighted, refracts: distance == 2);
        draws.Sort();
        return draws;
    }

    private static float[] Distances(List<RenderItem> items) => [.. items.Select(item => item.Transform.M43)];

    [Fact]
    public void A_script_switches_a_scene_between_sorted_and_averaged_transparency()
    {
        var scene = new Scene();
        using var session = new ScriptSession(scene, null!, null!, null);
        session.Add(scene.Root, new Script((world, frame) =>
            world.Rendering.Transparency = frame == 0 ? TransparencyMode.WeightedBlended : TransparencyMode.Sorted));

        var draws = Draw(scene, DebugView.Lit);
        Assert.Equal([3f, 2, 1], Distances(draws.Sorted));
        Assert.Empty(draws.Weighted);

        session.Update(new Time());
        draws = Draw(scene, DebugView.Lit);
        // The refracting ball hides what is behind it, so it stays out of the average.
        Assert.Equal([2f], Distances(draws.Sorted));
        Assert.Equal([1f, 3], Distances(draws.Weighted));
        Assert.Equal(3, draws.Count);

        session.Update(new Time());
        Assert.Equal([3f, 2, 1], Distances(Draw(scene, DebugView.Lit).Sorted));
    }

    [Theory]
    [InlineData(DebugView.Lit, true)]
    [InlineData(DebugView.LitWireframe, true)]
    [InlineData(DebugView.LightingOnly, false)]
    [InlineData(DebugView.Unlit, false)]
    [InlineData(DebugView.Overdraw, false)]
    public void Only_the_views_of_the_lit_scene_average_its_layers(DebugView view, bool averaged)
    {
        var scene = new Scene();
        scene.Rendering.Transparency = TransparencyMode.WeightedBlended;
        Assert.Equal(averaged ? 2 : 0, Draw(scene, view).Weighted.Count);
    }

    [Fact]
    public void The_mode_is_saved_with_the_scene_only_when_it_is_not_the_default()
    {
        var scene = new Scene();
        Assert.DoesNotContain("transparency", SceneSerializer.Save(scene), StringComparison.OrdinalIgnoreCase);
        scene.Rendering.Transparency = TransparencyMode.WeightedBlended;
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(TransparencyMode.WeightedBlended, loaded.Rendering.Transparency);
    }
}
