using System.Numerics;

namespace Vultured.Editor;

/// <summary>
/// One stroke of a sculpting brush on a scene that is being edited. It moves the ground and what
/// <see cref="Scene.PaintScatter"/> placed on it touch by touch, and leaves one history step that holds only the tiles and
/// objects it moved.
/// </summary>
/// <param name="show">Makes the drawn terrain follow the scene. Null where nothing is drawn.</param>
/// <param name="layer">The edit layer that is sculpted, or null for the base.</param>
internal sealed class TerrainStroke(Scene scene, Heightfield field, Action? show, Guid? layer = null)
{
    private readonly TerrainSculpt? _start = scene.Landscape?.SculptOf(layer ?? Guid.Empty);
    private readonly SceneEditState _nodes = [];
    private readonly List<Node> _moved = [];

    public Scene Owner { get; } = scene;
    public Heightfield Field { get; } = field;
    public Guid? Layer { get; } = layer;

    public void Apply(TerrainBrush brush) => Apply(Field.Sculpted(brush, Layer));

    public void Apply(TerrainSculpt? next)
    {
        Field.HeightsChanged += Carry;
        try
        {
            Owner.Landscape = Owner.Landscape!.WithSculpt(Layer ?? Guid.Empty, next);
            if (show is null) Field.Compose(Owner.Landscape.Sculpt, Owner.Landscape.EditLayers, Owner, readStamp: null);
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
        var (before, after) = (_start, Owner.Landscape?.SculptOf(Layer ?? Guid.Empty));
        // Another resolution numbers the tiles anew, so nothing is shared.
        var tiles = before is not null && after is not null && before.Samples == after.Samples
            ? before.Touched.Union(after.Touched).Where(tile => !TerrainSculpt.Same(before, after, tile)).ToArray() : null;
        var nodes = SceneEditState.Capture(_moved);
        _nodes.AddSculpt(before, tiles ?? before?.Touched ?? [], Layer ?? Guid.Empty);
        nodes.AddSculpt(after, tiles ?? after?.Touched ?? [], Layer ?? Guid.Empty);
        history.EndGesture();
        return history.Record(name, _nodes, nodes);
    }
}
