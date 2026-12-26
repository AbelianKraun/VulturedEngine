using System.Numerics;

namespace Vultured;

public sealed partial class SceneTerrain
{
    /// <summary>The edit layers of a terrain that the host draws itself, which has no <see cref="Scene.Landscape"/> to keep them.</summary>
    private TerrainEditLayer[]? _ownLayers;
    private Guid? _active;
    private readonly HashSet<Node> _cleared = [];
    /// <summary>The state of the cleared ground that <see cref="_cleared"/> follows, or null for one of another terrain.</summary>
    private int? _clearedFor;
    private long _clearedAt = -1;

    /// <summary>Told of each placed object that an edit layer cleared away, or gave back.</summary>
    internal Action<Node, bool>? NodeCleared { get; init; }

    /// <summary>Makes the material of a road without one, where a Surface component does not draw by itself.</summary>
    internal Func<SurfaceSettings, Material?>? RoadMaterial { get; init; }

    private LandscapeSettings? Settings => _apply is null ? null : _scene.Landscape;

    /// <summary>
    /// The edits over the base of the terrain, from the first to the last: sculpted layers, noise, stamps, roads and rivers. The
    /// methods here change the list, and the ground, its paint, collision, navigation and plants follow at once where it differs.
    /// </summary>
    public IReadOnlyList<TerrainEditLayer> EditLayers => (Settings is { } settings ? settings.EditLayers : _ownLayers) ?? [];

    /// <summary>The first edit layer with a name, ignoring case, or null.</summary>
    public TerrainEditLayer? FindEditLayer(string name) => EditLayers.FirstOrDefault(layer => string.Equals(layer.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The edit layer that <see cref="Sculpt"/>, <see cref="WriteHeights"/>, <see cref="ResetHeights"/> and <see cref="Paint"/>
    /// work on, or null for the base. A brush sees the ground up to this layer, and what lies above goes over its result.
    /// </summary>
    /// <exception cref="ArgumentException">The terrain has no such edit layer.</exception>
    public Guid? ActiveEditLayer
    {
        get => _active is { } id && TerrainEditLayers.IndexOf(EditLayers, id) >= 0 ? id : null;
        set
        {
            if (value is { } id) TerrainEditLayers.Find(EditLayers, id);
            _active = value;
        }
    }

    /// <summary>Adds an edit layer.</summary>
    /// <param name="index">Its place in <see cref="EditLayers"/>. Null puts it over the others.</param>
    /// <returns>Its <see cref="TerrainEditLayer.Id"/>.</returns>
    /// <exception cref="ArgumentException">A value of the layer is out of range.</exception>
    public Guid AddEditLayer(TerrainEditLayer layer, int? index = null)
    {
        ArgumentNullException.ThrowIfNull(layer);
        layer.Validate(Ground.Splat.LayerCount);
        SetEditLayers(TerrainEditLayers.Add(EditLayers, layer, index));
        return layer.Id;
    }

    /// <summary>Puts a changed copy in the place of the edit layer with the same <see cref="TerrainEditLayer.Id"/>: <c>SetEditLayer(layer with { Opacity = 0.5f })</c>.</summary>
    /// <exception cref="ArgumentException">A value of the layer is out of range, or the terrain has no such layer.</exception>
    public void SetEditLayer(TerrainEditLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        layer.Validate(Ground.Splat.LayerCount);
        SetEditLayers(TerrainEditLayers.Set(EditLayers, layer));
    }

    /// <summary>Moves an edit layer to another place in <see cref="EditLayers"/>.</summary>
    public void MoveEditLayer(Guid id, int index) => SetEditLayers(TerrainEditLayers.Move(EditLayers, id, index));

    /// <summary>Removes an edit layer. The ground is what it would be had the layer never been there.</summary>
    public void RemoveEditLayer(Guid id) => SetEditLayers(TerrainEditLayers.Remove(EditLayers, id));

    /// <summary>
    /// Adds a road: a node with a spline and its mesh, and the edit layer that levels the ground under it, paints it and clears
    /// what grows there. Its points move with <c>App.GetSpline(node)</c>; to remove it remove the node, and the layer.
    /// </summary>
    /// <param name="points">Two or more places in the world on the surface of the road. Between their heights it ramps.</param>
    /// <param name="layer">The material painted under it, by its place in <see cref="Layers"/>, or null.</param>
    /// <param name="material">What the road is drawn with. Its V runs along the road and grows by one for each width. Null is plain asphalt.</param>
    public Node CreateRoad(string name, IReadOnlyList<Vector3> points, float width = 6, int? layer = null, Material? material = null)
    {
        _ = Ground;
        var node = TerrainPaths.Create(_scene, name, points, width, TerrainSplineKind.Road, material);
        if (node.Components!.Surface is { } asphalt) node.MeshRenderer!.Material ??= RoadMaterial?.Invoke(asphalt);
        return AddPath(node, TerrainEditLayer.Road(node, layer));
    }

    /// <summary>
    /// Adds a river: a node with a spline and the water that flows down it, and the edit layer that carves its bed, paints the
    /// banks and clears what grows there.
    /// </summary>
    /// <param name="points">Two or more places in the world on the water, in the direction it flows.</param>
    /// <param name="depth">Metres of water in the middle.</param>
    public Node CreateRiver(string name, IReadOnlyList<Vector3> points, float width = 8, float depth = 1.5f, int? layer = null)
    {
        _ = Ground;
        var node = TerrainPaths.Create(_scene, name, points, width, TerrainSplineKind.River);
        return AddPath(node, TerrainEditLayer.River(node, depth, layer));
    }

    private Node AddPath(Node node, TerrainEditLayer layer)
    {
        try { AddEditLayer(layer); }
        catch
        {
            node.Parent?.Remove(node);
            throw;
        }
        return node;
    }

    /// <summary>What the last change of the ground composed again and how long that took; zero before the first.</summary>
    public TerrainComposition LastComposition => _ground()?.Heightfield.LastComposition ?? default;

    private void SetEditLayers(TerrainEditLayer[]? layers) => SetGround(Ground.Heightfield, _apply is null ? Ground.Heightfield.Sculpt : Settings?.Sculpt, layers);

    private void SetGround(Heightfield field, TerrainSculpt? sculpt, TerrainEditLayer[]? layers)
    {
        Watch();
        if (Settings is { } settings)
        {
            _scene.Landscape = settings with { Sculpt = sculpt, EditLayers = layers };
            _apply!();
        }
        else
        {
            _ownLayers = layers;
            field.Compose(sculpt, layers, _scene, StampReader);
        }
    }

    /// <summary>Follows splines that moved. Costs a comparison for each road and river while none did.</summary>
    private void FollowSplines(Heightfield field)
    {
        var layers = Settings is { } settings ? settings.EditLayers : _ownLayers;
        foreach (var layer in layers ?? [])
        {
            if (layer.Spline is null) continue;
            field.Compose(field.Sculpt, layers, _scene, StampReader);
            return;
        }
    }

    /// <summary>Hides what <see cref="Scene.PaintScatter"/> placed where an edit layer clears the ground, and shows the rest.</summary>
    private void ClearPlaced(Heightfield field)
    {
        if (_clearedFor == field.BareVersion && (!field.HasBare || _clearedAt == Node.Edits)) return;
        ClearPlaced(_scene, field, _cleared, NodeCleared);
        (_clearedFor, _clearedAt) = (field.BareVersion, Node.Edits);
    }

    /// <summary>Gives back what a terrain that is gone had cleared.</summary>
    private void ShowPlaced()
    {
        foreach (var node in _cleared)
        {
            node.Cleared = false;
            NodeCleared?.Invoke(node, false);
        }
        _cleared.Clear();
    }

    /// <param name="cleared">The objects that are hidden now, brought up to date.</param>
    internal static void ClearPlaced(Scene scene, Heightfield? field, HashSet<Node> cleared, Action<Node, bool>? changed = null)
    {
        // By index: an enumerator of the interface is garbage, and a node that changed anywhere asks for this.
        var children = scene.Root.Children;
        for (var i = 0; i < children.Count; i++)
        {
            var node = children[i];
            if (node.ScatterGroup is null) continue;
            var (x, z) = (node.Transform.Position.X, node.Transform.Position.Z);
            var bare = field is { HasBare: true } && field.IsBare(x, z) && !field.Holes.Contains(x, z);
            if (node.Cleared == bare) continue;
            node.Cleared = bare;
            if (bare) cleared.Add(node);
            else cleared.Remove(node);
            changed?.Invoke(node, bare);
        }
    }
}
