using System.Numerics;
using Vultured;
using Vultured.Splines;
using Silk.NET.Input;

/// <summary>
/// The road station of the terrain scene. <see cref="RoadBuilder"/> lays a road and a river over the hills as layers that go
/// over the terrain, and moves one point of the road's spline while the ground follows it.
/// </summary>
internal partial class TerrainScene
{
    private static readonly Vector3 Pass = new(8, 18, -27);
    private RoadBuilder _roads = null!;

    private void LoadRoads() => _roads = _runtime.App.AddBehaviour<RoadBuilder>(Scene.Root.Add(new Node("Road builder")));

    private void ViewRoads()
    {
        PlaceCamera(new(-34, 47, 8), new(18, 12, -58));
        _roads.Begin();
    }

    private bool AtRoads => Vector2.Distance(new(Scene.MainCamera.Position.X, Scene.MainCamera.Position.Z), new(Pass.X, Pass.Z)) < 75;
}

/// <summary>
/// Lays a road and a river through <c>App.Terrain</c> and moves a point of the road with <c>App.GetSpline</c>: the hill is cut
/// at the new place, the old cut closes, and the paint, the trees, the mesh and the collision follow. P moves the point to the
/// other side, R turns the layer of the road off and on, and X the one of the river.
/// </summary>
internal sealed class RoadBuilder : KeyScript
{
    private const int Moved = 2;
    private const int Steps = 45;
    private static readonly Vector3 Near = new(10, 19, -36), Away = new(6, 17, -18);
    private Node? _road, _river;
    private int _step = Steps;
    private bool _away;
    private double _milliseconds, _slowest;
    private int _samples;

    public void Begin()
    {
        if (_road is null)
        {
            _river = App.Terrain.CreateRiver("Hill stream",
                [new(66, 21, -104), new(32, 16.5f, -86), new(2, 12, -74), new(-28, 10.3f, -60), new(-62, 7.5f, -52)],
                width: 7, depth: 1.4f, App.Terrain.FindLayer("Rippled sand"));
            _road = App.Terrain.CreateRoad("Hill road",
                [new(-74, 9.5f, -28), new(-32, 12, -32), Near, new(46, 23, -50), new(82, 22, -64), new(120, 24.5f, -86)],
                width: 6, App.Terrain.FindLayer("Dark gravel"), Asphalt());
        }
        App.GetSpline(_road)!.MovePoint(Moved, Near);
        _away = false;
        Move();
    }

    public override void Update(Time time)
    {
        if (_road is null) return;
        if (Pressed(Key.P)) Move();
        if (Pressed(Key.R)) Switch(_road);
        if (Pressed(Key.X)) Switch(_river!);
        if (_step == Steps) return;
        // What the last step composed: the ground follows the spline after the scripts.
        if (_step > 1) Measure();
        _step++;
        var way = MathF.Min(1, (float)_step / (Steps - 1));
        way = way * way * (3 - 2 * way);
        App.GetSpline(_road)!.MovePoint(Moved, Vector3.Lerp(_away ? Near : Away, _away ? Away : Near, way));
        if (_step < Steps) return;
        var ground = App.Terrain.Heightfield!;
        Log.Info(FormattableString.Invariant(
            $"Roads: the pass moved {Vector3.Distance(Near, Away):F0} m, {_samples} of {ground.Samples * ground.Samples} samples a step at most, {_milliseconds / (Steps - 2):F1} ms on average and {_slowest:F1} ms at most."));
    }

    /// <summary>Asphalt with a line along each edge and dashes in the middle. V grows by one for each width of the road.</summary>
    private Material Asphalt()
    {
        const int side = 256;
        var pixels = new byte[side * side * 4];
        for (var y = 0; y < side; y++)
        for (var x = 0; x < side; x++)
        {
            var u = (x + 0.5f) / side;
            var edge = MathF.Abs(MathF.Abs(u - 0.5f) - 0.45f) < 0.012f;
            var dash = MathF.Abs(u - 0.5f) < 0.012f && y < side / 2;
            var grain = HeightmapGenerator.GradientNoise(new Vector2(x, y) * 0.37f, 5) * 10;
            pixels.AsSpan((y * side + x) * 4, 3).Fill((byte)(edge || dash ? 205 + grain : 62 + grain));
            pixels[(y * side + x) * 4 + 3] = 255;
        }
        var material = App.CreateMaterial(Vector4.One, App.Own(new Texture(App.Graphics, side, side, pixels, name: "Road")));
        material.Roughness = 0.85f;
        return material;
    }

    private void Move()
    {
        _away = !_away;
        (_step, _samples, _milliseconds, _slowest) = (0, 0, 0, 0);
    }

    private void Measure()
    {
        var last = App.Terrain.LastComposition;
        _samples = Math.Max(_samples, last.Samples);
        _milliseconds += last.Milliseconds;
        _slowest = Math.Max(_slowest, last.Milliseconds);
    }

    /// <summary>Turns the edit layer of a road or river off or on, and what is drawn over it.</summary>
    private void Switch(Node path)
    {
        var layer = App.Terrain.EditLayers.First(edit => edit.Spline?.Node == path.Id);
        layer = layer with { Enabled = !layer.Enabled };
        App.Terrain.SetEditLayer(layer);
        path.Visible = layer.Enabled;
        var at = App.GetSpline(path)!.PositionAt(App.GetSpline(path)!.Length * 0.45f);
        Log.Info(FormattableString.Invariant(
            $"Roads: '{layer.Name}' is {(layer.Enabled ? "on" : "off")}, and the ground under it lies {at.Y - App.Terrain.Heightfield!.GetHeight(at.X, at.Z):F1} m below its spline."));
    }
}
