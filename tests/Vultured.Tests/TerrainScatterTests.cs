using System.Numerics;

namespace Vultured.Tests;

public sealed class TerrainScatterTests
{
    private sealed class ScatterScript(Heightfield field) : Behaviour
    {
        public Node[] Paint() => Scene.PaintScatter(field, Vector2.Zero, 6, "Fern", () => new("Fern"),
            new(Density: 1, Spacing: 2, AlignToNormal: true));
        public int Erase() => Scene.EraseScatter(Vector2.Zero, 6, "Fern");
    }

    [Fact]
    public void Behaviour_places_grounded_nodes_and_erases_only_its_group()
    {
        var scene = new Scene();
        var field = new Heightfield(Enumerable.Repeat(2f, 81).ToArray(), 9, 2, new(-8));
        using var scripts = new ScriptSession(scene, null!, null!, null);
        var anchor = scene.Root.Add(new Node("Hand placed"));
        var script = scripts.Add(anchor, new ScatterScript(field));
        var planted = script.Paint();
        Assert.NotEmpty(planted);
        Assert.All(planted, node => Assert.Equal(2, node.Transform.Position.Y));
        Assert.Empty(script.Paint());
        Assert.Equal(planted.Length, script.Erase());
        Assert.Same(anchor, Assert.Single(scene.Root.Children));
    }
}
