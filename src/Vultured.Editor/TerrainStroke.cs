using System.Numerics;

namespace Vultured.Editor;

/// <summary>
/// One stroke of a sculpting brush on a scene that is being edited. It moves the ground and what
/// <see cref="Scene.PaintScatter"/> placed on it touch by touch, and leaves one history step that holds only the tiles and
/// objects it moved.
/// </summary>
/// <param name="show">Makes the drawn terrain follow the scene. Null where nothing is drawn.</param>
internal sealed class TerrainStroke(Scene scene, Heightfield field, Action? show)
{
    // The scene may still hold the tiles of another resolution, which the field resampled for itself.
    private readonly TerrainSculpt? _start = scene.Landscape?.Sculpt is { } held && held.Samples != field.Samples ? held : field.Sculpt;
    private readonly SceneEditState _nodes = [];
    private readonly List<Node> _moved = [];

    public Scene Owner { get; } = scene;
    public Heightfield Field { get; } = field;

    public void Apply(TerrainBrush brush) => Apply(Field.Sculpted(brush));

    public void Apply(TerrainSculpt? next)
    {
        Field.HeightsChanged += Carry;
        try
        {
            Owner.Landscape = Owner.Landscape! with { Sculpt = next };
            if (show is null) Field.Sculpt = next;
            else show();
        }
        finally { Field.HeightsChanged -= Carry; }
    }

    private void Carry(HeightChange change)
    {
        foreach (var (node, rise) in SceneTerrain.Carried(Owner, Field, change))
        {
            var key = new SceneEditKey(SceneEditPart.Node, node.Id);
            if (!_nodes.ContainsKey(key))
            {
                _nodes.Add(key, SceneSerializer.SaveNodeFields(node));
                _moved.Add(node);
            }
            node.Transform.Position += Vector3.UnitY * rise;
        }
    }

    /// <summary>Adds the stroke to the history. False when it changed nothing.</summary>
    public bool Record(EditHistory history, string name)
    {
        var (before, after) = (_start, Field.Sculpt);
        // Another resolution numbers the tiles anew, so nothing is shared.
        var tiles = before is not null && after is not null && before.Samples == after.Samples
            ? before.Touched.Union(after.Touched).Where(tile => !TerrainSculpt.Same(before, after, tile)).ToArray() : null;
        var nodes = SceneEditState.Capture(_moved);
        _nodes.AddSculpt(before, tiles ?? before?.Touched ?? []);
        nodes.AddSculpt(after, tiles ?? after?.Touched ?? []);
        history.EndGesture();
        return history.Record(name, _nodes, nodes);
    }
}
