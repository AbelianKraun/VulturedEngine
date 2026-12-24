using System.Diagnostics;
using System.Numerics;
using Vultured;
using Vultured.Physics;
using Silk.NET.Input;

/// <summary>
/// The sculpting station of the terrain scene. <see cref="GroundSculptor"/> digs a crater and raises a mound beside it while
/// the scene runs, and a ball that lies on the ground rolls into the crater.
/// </summary>
internal partial class TerrainScene
{
    private static readonly Vector2 Dig = new(-110, -60);
    private GroundSculptor _sculptor = null!;
    private PhysicsBody? _marble;
    private bool _marbleInside;

    private void LoadSculpting()
    {
        var node = Scene.Root.Add(new Node("Ground sculptor"));
        node.Transform.Position = new(Dig.X, _field.GetHeight(Dig.X, Dig.Y), Dig.Y);
        _sculptor = _runtime.App.AddBehaviour<GroundSculptor>(node);
    }

    private void ViewSculpting()
    {
        var ground = _field.GetHeight(Dig.X, Dig.Y);
        PlaceCamera(new(Dig.X + 2, ground + 17, Dig.Y + 27), new(Dig.X + 9, ground - 1, Dig.Y));
        _sculptor.Begin();
        if (_physics is null) return;
        var at = Dig + new Vector2(-7, 3);
        var above = new Vector3(at.X, _field.GetHeight(at.X, at.Y) + 1, at.Y);
        _marble ??= _physics.AddBody(new ColliderShape.Sphere(1), Shared.Sphere, Paint(new Vector4(0.9f, 0.35f, 0.05f, 1), roughness: 0.3f), new Vector3(2), above);
        _marble.SetPose(above, Quaternion.Identity);
        _marble.LinearVelocity = _marble.AngularVelocity = Vector3.Zero;
        _marbleInside = false;
    }

    private void UpdateSculpting()
    {
        if (_marble is null || _marbleInside) return;
        var offset = new Vector2(_marble.Position.X, _marble.Position.Z) - Dig;
        var depth = _sculptor.Ground - _marble.Position.Y;
        if (offset.Length() > 4 || depth < 3) return;
        _marbleInside = true;
        Log.Info(FormattableString.Invariant($"Sculpting: the ball rolled into the crater, {depth:F1} m down."));
    }

    private bool AtSculpting => Vector2.Distance(new(Scene.MainCamera.Position.X, Scene.MainCamera.Position.Z), Dig) < 50;
}

/// <summary>
/// Shapes the ground around its node through <c>App.Terrain</c>: a crater dug a little deeper every frame, a mound raised
/// beside it with a ramp up its side. J takes everything back and presses a relief into the ground instead.
/// </summary>
internal sealed class GroundSculptor : KeyScript
{
    private const int Touches = 30;
    private const float Radius = 11;
    private int _touch = Touches;
    private double _milliseconds;

    private Vector2 Center => new(Node.Transform.Position.X, Node.Transform.Position.Z);
    private Vector2 Mound => Center + new Vector2(21, -4);

    /// <summary>How high the ground was in the middle before the digging.</summary>
    public float Ground { get; private set; }

    public void Begin()
    {
        App.Terrain.ResetHeights();
        Ground = App.Terrain.Heightfield!.GetHeight(Center.X, Center.Y);
        (_touch, _milliseconds) = (0, 0);
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.J)) Press();
        if (_touch == Touches) return;
        var start = Stopwatch.GetTimestamp();
        App.Terrain.Sculpt(new(TerrainBrushMode.Lower, Center, Radius) { Amount = 6f / Touches, Curve = TerrainFalloff.Dome });
        App.Terrain.Sculpt(new(TerrainBrushMode.Raise, Mound, Radius) { Amount = 7f / Touches, Falloff = 0.8f });
        if (++_touch == Touches)
        {
            var top = App.Terrain.Heightfield!.GetHeight(Mound.X, Mound.Y);
            App.Terrain.Sculpt(new(TerrainBrushMode.Ramp, Mound, 1.6f) { End = Mound + new Vector2(1, 17), Height = top, Falloff = 0.4f });
            App.Terrain.Paint(App.Terrain.FindLayer("Dark gravel"), Center, Radius * 0.8f, strength: 1, falloff: 0.5f);
            App.Terrain.Paint(App.Terrain.FindLayer("Rippled sand"), Mound + new Vector2(0.6f, 10), 2.4f, strength: 1, falloff: 0.5f);
        }
        _milliseconds += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (_touch < Touches) return;
        Log.Info(FormattableString.Invariant(
            $"Sculpting: the crater is {Ground - Height(Center):F1} m deep and the mound {Height(Mound) - Ground:F1} m above it, {_milliseconds / Touches:F2} ms a frame."));
    }

    /// <summary>A stamp made in code. <c>App.Terrain.LoadStamp</c> reads one from an image.</summary>
    private void Press()
    {
        App.Terrain.ResetHeights();
        _touch = Touches;
        const int side = 65;
        var rings = new float[side * side];
        for (var z = 0; z < side; z++)
        for (var x = 0; x < side; x++)
        {
            var distance = new Vector2(x - side / 2, z - side / 2).Length() / (side / 2);
            rings[z * side + x] = distance < 1 ? 0.5f + 0.5f * MathF.Cos(distance * MathF.Tau * 2.5f) : 0;
        }
        App.Terrain.Sculpt(new(TerrainBrushMode.Stamp, Center + new Vector2(8, 0), 16) { Amount = 3, Falloff = 0.15f, Stamp = new(rings, side) });
        Log.Info(FormattableString.Invariant($"Sculpting: pressed rings into the ground, {Height(Center + new Vector2(8, 0)) - Height(Center + new Vector2(11.2f, 0)):F1} m high."));
    }

    private float Height(Vector2 at) => App.Terrain.Heightfield!.GetHeight(at.X, at.Y);
}
