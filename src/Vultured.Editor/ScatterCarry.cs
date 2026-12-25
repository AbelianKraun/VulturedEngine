using System.Numerics;

namespace Vultured.Editor;

/// <summary>
/// Moves what <see cref="Scene.PaintScatter"/> placed along with the ground while an edit changes the edit layers of the terrain or
/// the splines under them. A running scene does it by itself, and so does a <see cref="TerrainStroke"/>.
/// </summary>
internal sealed class ScatterCarry : IDisposable
{
    private readonly Scene _scene;
    private readonly Heightfield? _field;
    private readonly List<Node> _moved = [];

    public ScatterCarry(Scene scene, Heightfield? field)
    {
        (_scene, _field) = (scene, field);
        if (field is not null) field.HeightsChanged += Carry;
    }

    /// <summary>The objects that moved, as they were.</summary>
    public SceneEditState Before { get; } = [];
    public SceneEditState After => SceneEditState.Capture(_moved);

    public static bool Has(Scene scene) => scene.Landscape is not null && scene.Root.Children.Any(static node => node.ScatterGroup is not null);

    /// <summary>Runs an edit of a scene that nothing draws.</summary>
    public static T Around<T>(Scene scene, ProjectAssets assets, Func<T> edit)
    {
        if (!Has(scene)) return edit();
        var field = new LandscapeEditing(assets).Field(scene.Landscape!, scene);
        var result = edit();
        using var carry = new ScatterCarry(scene, field);
        if (scene.Landscape is { } next) field.Compose(next.Sculpt, next.EditLayers, scene, assets.ReadStamp);
        return result;
    }

    private void Carry(HeightChange change)
    {
        foreach (var (node, rise) in SceneTerrain.Carried(_scene, _field!, change))
        {
            var key = new SceneEditKey(SceneEditPart.Node, node.Id);
            if (!Before.ContainsKey(key))
            {
                Before.Add(key, SceneSerializer.SaveNodeFields(node));
                _moved.Add(node);
            }
            node.Transform.Position += Vector3.UnitY * rise;
        }
    }

    public void Dispose()
    {
        if (_field is not null) _field.HeightsChanged -= Carry;
    }
}
