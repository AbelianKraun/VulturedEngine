using System.Numerics;

namespace Vultured;

/// <summary>What <see cref="SceneTerrain"/> needs of the terrain a host draws.</summary>
internal interface ITerrainGround
{
    Heightfield Heightfield { get; }
    SplatMap Splat { get; }
    IReadOnlyList<string> LayerNames { get; }
    void Paint(int layer, Vector2 center, float radius, float strength, float falloff);
}

/// <summary>
/// The terrain of the running scene: its heights and the layers that cover it, with tools to sculpt and paint it and to cut
/// and fill holes while the game runs. Changes take effect at once in the picture, the shadows, the physics, the grass and
/// the plants. They go into <see cref="Scene.Landscape"/>, which creates and removes the terrain itself.
/// </summary>
public sealed partial class SceneTerrain
{
    private readonly Scene _scene;
    private readonly Func<ITerrainGround?> _ground;
    private readonly Action? _apply;
    private Heightfield? _watched;
    private readonly TexelRegions _moved = new();
    /// <summary>The side of the ground that another terrain replaced, in world X and Z.</summary>
    private (Vector2 Min, Vector2 Max)? _replaced;
    private bool _warnedNavigation;

    /// <param name="apply">Makes the host follow the scene's landscape. Null for a host that draws a terrain of its own.</param>
    internal SceneTerrain(Scene scene, Func<ITerrainGround?> ground, Action? apply) => (_scene, _ground, _apply) = (scene, ground, apply);

    /// <summary>Told of each placed object that the ground moved, and how far up.</summary>
    internal Action<Node, float>? NodeMoved { get; init; }

    internal Func<string, TerrainStamp>? StampReader { get; init; }

    private ITerrainGround Ground => _ground() ?? throw new InvalidOperationException("The scene has no terrain. Set Scene.Landscape first.");

    public bool Exists => _ground() is not null;

    /// <summary>The heights and holes, or null without a terrain.</summary>
    public Heightfield? Heightfield => _ground()?.Heightfield;

    /// <summary>The names of the layers, in order; empty without a terrain.</summary>
    public IReadOnlyList<string> Layers => _ground()?.LayerNames ?? [];

    /// <summary>The position of the layer with a name, ignoring case, or -1.</summary>
    public int FindLayer(string name)
    {
        var layers = Layers;
        for (var i = 0; i < layers.Count; i++)
            if (string.Equals(layers[i], name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>How much of the ground at a world position belongs to a layer, from 0 to 1.</summary>
    public float GetWeight(int layer, float x, float z) => Ground.Splat.Sample(layer, x, z);

    /// <summary>The weights of all layers at a world position.</summary>
    public LayerWeights GetWeights(float x, float z) => Ground.Splat.Sample(x, z);

    /// <summary>Share of the terrain a layer covers, from 0 to 1.</summary>
    public float GetCoverage(int layer) => Ground.Splat.Coverage(layer);

    /// <summary>Whether there is ground at a world position: on the terrain and not in a hole.</summary>
    public bool HasGround(float x, float z) => _ground()?.Heightfield.HasGround(x, z) == true;

    /// <summary>Paints a layer in a circle around a world position, on <see cref="ActiveEditLayer"/>.</summary>
    /// <param name="strength">Share of the ground in the middle that changes over to the layer, from 0 to 1.</param>
    /// <param name="falloff">Share of the radius over which the strength fades out, from 0 to 1.</param>
    public void Paint(int layer, Vector2 center, float radius, float strength = 1, float falloff = 0.5f)
    {
        var ground = Ground;
        ArgumentOutOfRangeException.ThrowIfNegative(layer);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(layer, ground.Splat.LayerCount);
        Check(center, radius);
        if (!(strength is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(strength));
        if (!(falloff is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(falloff));
        if (ActiveEditLayer is { } active)
        {
            var edit = EditLayers[TerrainEditLayers.Find(EditLayers, active)];
            if (edit.Kind != TerrainLayerKind.Sculpt) throw new InvalidOperationException($"The edit layer '{edit.Name}' makes its own ground. Select the base or a sculpt layer to paint.");
            SetEditLayers(TerrainEditLayers.Set(EditLayers, edit with { Brushes = [.. edit.Brushes ?? [], new(layer, center, radius, strength, falloff)] }));
        }
        else if (_apply is null || _scene.Landscape is not { } settings) ground.Paint(layer, center, radius, strength, falloff);
        else
        {
            _scene.Landscape = settings with { Brushes = [.. settings.Brushes ?? [], new(layer, center, radius, strength, falloff)] };
            _apply();
        }
    }

    /// <summary>Takes the ground away in a circle, or a square of half side <paramref name="radius"/>, around a world position.</summary>
    /// <remarks>A hole is made of whole cells of the heightfield, each <see cref="Heightfield.CellSize"/> wide.</remarks>
    public void CutHole(Vector2 center, float radius, bool square = false) => Apply(new(center, radius, Fill: false, square));

    /// <summary>Gives the ground back. See <see cref="CutHole"/>.</summary>
    public void FillHole(Vector2 center, float radius, bool square = false) => Apply(new(center, radius, Fill: true, square));

    private void Apply(LandscapeHole stroke)
    {
        var ground = Ground;
        Check(stroke.Center, stroke.Radius);
        if (_apply is null || _scene.Landscape is not { } settings) ground.Heightfield.Holes.Apply(stroke);
        else
        {
            _scene.Landscape = settings with { Holes = [.. settings.Holes ?? [], stroke] };
            _apply();
        }
    }

    /// <summary>The heights of a rectangle of samples in metres, row by row. <see cref="Heightfield.SamplesIn"/> finds the rectangle around a place.</summary>
    public float[] ReadHeights(TexelRect samples) => Ground.Heightfield.ReadHeights(samples);

    /// <summary>
    /// Gives a rectangle of samples new heights, row by row, kept to a quarter of a millimetre. Collision, shadows, layers that go
    /// by height and slope, grass, plants and what <see cref="Scene.PaintScatter"/> placed follow at once, and marks in the ground
    /// that moved are smoothed. Navigation baked with <see cref="NavigationBakeSettings.Terrain"/> follows by the next frame.
    /// </summary>
    public void WriteHeights(TexelRect samples, ReadOnlySpan<float> heights) => Edit(Ground.Heightfield.Sculpted(samples, heights, ActiveEditLayer));

    /// <summary>Applies one touch of a sculpting brush. What follows it is as in <see cref="WriteHeights"/>.</summary>
    /// <exception cref="ArgumentException">A value of the brush is out of range, or one its mode needs is missing.</exception>
    public void Sculpt(TerrainBrush brush) => Edit(Ground.Heightfield.Sculpted(brush, ActiveEditLayer));

    /// <summary>Reads a square grey PNG or RAW image of the project for <see cref="TerrainBrush.Stamp"/>. Keep it: this reads the file each time.</summary>
    /// <remarks>An exported game carries an image that a script names in a string when it was imported as a heightmap.</remarks>
    public TerrainStamp LoadStamp(string key) =>
        (StampReader ?? throw new InvalidOperationException("This scene has no project to load a stamp from."))(key);

    /// <summary>Takes back everything that was sculpted on <see cref="ActiveEditLayer"/>, in the editor and since.</summary>
    public void ResetHeights()
    {
        _ = Ground;
        Edit(null);
    }

    /// <summary>
    /// Changes how many samples the terrain has, how large it is, or both. The sculpting, painting and holes stay. This builds
    /// the terrain again, which takes as long as loading it, and navigation baked with <see cref="NavigationBakeSettings.Terrain"/> with it.
    /// </summary>
    /// <param name="samples">Per side: a multiple of <see cref="TerrainOptions.ChunkCells"/> plus one, up to 2049. Null keeps them.</param>
    /// <param name="size">Side in metres. Null keeps it.</param>
    /// <param name="keepGround">Leaves the ground where it is when the size changes, and cuts it off or carries its edge on. Otherwise the landscape stretches.</param>
    public void Resize(int? samples = null, float? size = null, bool keepGround = false)
    {
        var field = Ground.Heightfield;
        if (_apply is null || _scene.Landscape is not { } settings) throw new InvalidOperationException("Only a terrain made by Scene.Landscape can be resized.");
        var (next, rebase) = settings.Resize(samples, size, keepGround);
        _scene.Landscape = next;
        _apply();
        if (rebase) SetGround(Ground.Heightfield, TerrainSculpt.Between(Ground.Heightfield.Base, field.Base), next.EditLayers);
    }

    /// <summary>Goes back to the sculpting and the edit layers of an earlier moment on the same ground.</summary>
    internal void Return(TerrainSculpt? sculpt, TerrainEditLayer[]? layers)
    {
        var field = Ground.Heightfield;
        if (ReferenceEquals(sculpt, field.Sculpt) && ReferenceEquals(layers, EditLayers is TerrainEditLayer[] { Length: > 0 } now ? now : null)) return;
        SetGround(field, sculpt, layers);
    }

    /// <summary>Gives the active layer other heights.</summary>
    private void Edit(TerrainSculpt? next)
    {
        var field = Ground.Heightfield;
        if (ActiveEditLayer is { } active)
        {
            var layer = EditLayers[TerrainEditLayers.Find(EditLayers, active)];
            if (!ReferenceEquals(next, layer.Sculpt)) SetEditLayers(TerrainEditLayers.Set(EditLayers, layer with { Sculpt = next }));
        }
        else if (!ReferenceEquals(next, field.Sculpt)) SetGround(field, next, (Settings is { } settings ? settings.EditLayers : _ownLayers));
    }

    /// <summary>Follows the heights of the terrain that is there now, whoever changes them.</summary>
    internal void Watch()
    {
        var field = _ground()?.Heightfield;
        if (ReferenceEquals(field, _watched)) return;
        var old = _watched;
        StopWatching();
        if (field is not null)
        {
            field.HeightsChanged += Moved;
            field.Holes.Changed += Pierced;
        }
        _moved.Take();
        _replaced = old is not null && field is not null && !SameGround(old, field)
            ? (Vector2.Min(old.Origin, field.Origin), Vector2.Max(old.Origin + new Vector2(old.WorldSize), field.Origin + new Vector2(field.WorldSize))) : null;
        _watched = field;
        _clearedFor = null;

        // Other layers or grass build the terrain again too, on the same ground.
        static bool SameGround(Heightfield a, Heightfield b) => (a.Samples, a.CellSize, a.Origin) == (b.Samples, b.CellSize, b.Origin) && a.Holes.Count == b.Holes.Count && a.Heights.SequenceEqual(b.Heights);
    }

    internal void StopWatching()
    {
        if (_watched is not null)
        {
            _watched.HeightsChanged -= Moved;
            _watched.Holes.Changed -= Pierced;
        }
        _watched = null;
    }

    private void Pierced(TexelRect cells) => _moved.Add(new(cells.X, cells.Y, cells.Width + 1, cells.Height + 1));

    private void Moved(HeightChange change)
    {
        _moved.Add(change.Rect);
        _scene.GroundMarks.ClearMoved(_watched!, change);
        foreach (var (node, rise) in Carried(_scene, _watched!, change))
        {
            node.Transform.Position += Vector3.UnitY * rise;
            NodeMoved?.Invoke(node, rise);
        }
    }

    /// <summary>The objects <see cref="Scene.PaintScatter"/> placed on ground that moved, with how far it rose.</summary>
    internal static IEnumerable<(Node Node, float Rise)> Carried(Scene scene, Heightfield field, HeightChange change)
    {
        foreach (var node in scene.Root.Children)
            if (node.ScatterGroup is not null && node.Transform.Position is var at && change.Rise(field, at.X, at.Z) is var rise && rise != 0)
                yield return (node, rise);
    }

    /// <summary>Brings the roads and rivers up to date with their splines, and navigation with the ground that moved since the last call. The host calls it once a frame.</summary>
    internal void Update()
    {
        Watch();
        if (_watched is { } ground)
        {
            FollowSplines(ground);
            ClearPlaced(ground);
        }
        else ShowPlaced();
        if (!_moved.IsEmpty || _replaced is not null) FollowNavigation();
    }

    private void FollowNavigation()
    {
        var (field, moved, replaced) = (_watched!, _moved.Take(), _replaced);
        _replaced = null;
        if (_scene.Navigation.Mesh is not { } mesh || !_scene.Baking.Navigation.Terrain) return;
        if (replaced is var (from, to)) Rebake(from, to);
        else
            foreach (var rect in moved)
                // The triangles beside the outermost samples changed too.
                Rebake(field.Origin + new Vector2(rect.X - 1, rect.Y - 1) * field.CellSize, field.Origin + new Vector2(rect.X + rect.Width, rect.Y + rect.Height) * field.CellSize);

        void Rebake(Vector2 min, Vector2 max)
        {
            if (NavMeshBaker.Rebake(mesh, (low, high) => BakeGeometry.Navigable(_scene, field, low, high), _scene.Baking.Navigation, min, max) || _warnedNavigation) return;
            _warnedNavigation = true;
            Log.Warning("The terrain changed over more ground than navigation can follow at once, so agents still walk as before. Bake it again with larger cells.");
        }
    }

    private static void Check(Vector2 center, float radius)
    {
        if (!float.IsFinite(center.X) || !float.IsFinite(center.Y)) throw new ArgumentOutOfRangeException(nameof(center));
        if (!(radius > 0) || !float.IsFinite(radius)) throw new ArgumentOutOfRangeException(nameof(radius));
    }
}
