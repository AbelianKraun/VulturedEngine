using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

/// <summary>
/// The force zones at the left edge: a belt carries a crate, a fan holds a ball in the air and a gravity well keeps moons in
/// orbit. <see cref="ForceZoneDemo"/> changes them while they run, and blows up the crates in the spawner's tray.
/// </summary>
internal sealed partial class PhysicsScene
{
    private static readonly Vector3 BeltOrigin = new(-10.6f, 0, 3.6f), FanOrigin = new(-11.8f, 0, 0.4f), WellOrigin = new(-9.2f, 1.15f, 0.2f);
    private ForceZoneDemo _forces = null!;

    private void BuildForceZones()
    {
        var game = _runtime.App;
        var dark = Paint(new(0.13f, 0.21f, 0.28f, 1), metallic: 0.2f);
        var orange = Paint(new(0.90f, 0.38f, 0.07f, 1));
        var blue = Paint(new(0.05f, 0.43f, 0.77f, 1));

        var belt = Body("Belt", Shared.Cube, dark, BeltOrigin + new Vector3(0, 0.15f, 0), new(3, 0.3f, 0.8f), new());
        var beltZone = Zone("Belt zone", belt.Transform.Position, new()
        {
            Mode = ForceZoneMode.Conveyor, Size = new(3.1f, 0.4f, 0.9f), Direction = Vector3.UnitX, Strength = ForceZoneDemo.BeltSpeed,
        });
        var parcel = Body("Parcel", Shared.Cube, orange, BeltOrigin + new Vector3(-1, 0.52f, 0), new(0.4f), new() { Motion = BodyMotion.Dynamic });

        Body("Fan base", Shared.Cube, dark, FanOrigin + new Vector3(0, 0.06f, 0), new(0.9f, 0.12f, 0.9f), new());
        // Full at the base and nothing two metres up, so the ball settles where the wind matches its weight.
        var fan = Zone("Fan", FanOrigin, new()
        {
            Shape = ForceZoneShape.Sphere, Radius = 2, Mode = ForceZoneMode.Wind, Direction = Vector3.UnitY, Strength = 24,
            Falloff = [new(0, 1), new(1, 0)],
        });
        Body("Hovering ball", Shared.Sphere, blue, FanOrigin + new Vector3(0, 1.3f, 0), new(0.5f),
            new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, LinearDamping = 1.2f });

        Add("Planet", Shared.Sphere, blue, WellOrigin, new(0.5f));
        Zone("Gravity well", WellOrigin, new() { Shape = ForceZoneShape.Sphere, Radius = 1.6f, Mode = ForceZoneMode.GravityWell, Strength = 5 });
        foreach (var (at, speed) in new[] { (new Vector3(0.7f, 0, 0), new Vector3(0, 0.6f, 1.77f)), (new(-1, 0, 0), new(0, 0.8f, -2.09f)) })
        {
            var moon = Body("Moon", Shared.Sphere, orange, WellOrigin + at, new(0.18f),
                new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere });
            game.GetBody(moon)!.LinearVelocity = speed;
        }

        _forces = game.AddBehaviour<ForceZoneDemo>(Scene.Root.Add(new Node("Force zones")));
        _forces.Configure(beltZone, fan, parcel, BeltOrigin, SpawnerOrigin);

        // Nodes built in code get their bodies as soon as they join the running scene.
        Node Body(string name, Mesh mesh, Material material, Vector3 position, Vector3 scale, BodySettings settings)
        {
            var node = new Node(name, mesh, material);
            node.Components = node.Components! with { Body = settings };
            node.Transform.Position = position;
            node.Transform.Scale = scale;
            return game.Spawn(node);
        }

        Node Zone(string name, Vector3 position, ForceZoneSettings settings)
        {
            var node = new Node(name) { Components = new() { ForceZone = settings } };
            node.Transform.Position = position;
            return game.Spawn(node);
        }
    }

    private void DrawForceZoneLabels()
    {
        DrawWorldLabel(_forces.BeltRight ? "CONVEYOR  >" : "CONVEYOR  <", BeltOrigin + new Vector3(0, 0.1f, 1.1f));
        DrawWorldLabel(_forces.FanOn ? "Wind zone" : "Wind zone  off", FanOrigin + new Vector3(0, 0.1f, 0.9f));
        DrawWorldLabel("Gravity well", WellOrigin with { Y = 0.1f } + new Vector3(0, 0, 0.8f));
    }
}

/// <summary>
/// Drives force zones through <c>App.GetForceZone</c>. The belt turns round before its parcel falls off, or when Z is
/// pressed; V switches the fan; B calls <c>App.Explode</c> in the spawner's tray.
/// </summary>
internal sealed class ForceZoneDemo : KeyScript
{
    public const float BeltSpeed = 0.9f;
    private const float FanStrength = 24;

    private ForceZone _belt = null!, _fan = null!;
    private Node _parcel = null!;
    private Vector3 _beltCenter, _blast;

    public bool BeltRight => _belt.Settings.Strength > 0;
    public bool FanOn => _fan.Settings.Strength > 0;

    public void Configure(Node belt, Node fan, Node parcel, Vector3 beltCenter, Vector3 blast) =>
        (_belt, _fan, _parcel, _beltCenter, _blast) = (App.GetForceZone(belt)!, App.GetForceZone(fan)!, parcel, beltCenter, blast);

    public override void Update(Time time)
    {
        var along = _parcel.Transform.Position.X - _beltCenter.X;
        if (Pressed(Key.Z) || (BeltRight ? along > 1.1f : along < -1.1f))
        {
            _belt.Settings = _belt.Settings with { Strength = -_belt.Settings.Strength };
            Log.Info(FormattableString.Invariant($"Force zone demo: the belt now runs {(BeltRight ? "right" : "left")}, parcel at {along:0.0} m."));
        }
        if (Pressed(Key.V))
        {
            _fan.Settings = _fan.Settings with { Strength = FanOn ? 0 : FanStrength };
            Log.Info($"Force zone demo: fan {(FanOn ? "on" : "off")}.");
        }
        if (Pressed(Key.B))
        {
            var pushed = App.Explode(_blast, 2, 12);
            Log.Info($"Force zone demo: the explosion pushed {pushed} crates.");
        }
    }
}
