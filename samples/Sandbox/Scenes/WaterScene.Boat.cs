using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

/// <summary>The boat off the quay, a floating body with a few parts on it. <see cref="Boat"/> drives it.</summary>
internal sealed partial class WaterScene
{
    private Boat _boat = null!;

    private void LoadBoat()
    {
        var hull = new Node("Boat")
        {
            Components = new() { Body = new() { Motion = BodyMotion.Dynamic, BoxSize = Boat.Size, Mass = 900, BuoyancyDensity = 330 } },
        };
        hull.Transform.Position = Boat.Mooring;
        var red = Paint(new(0.72f, 0.1f, 0.07f, 1), roughness: 0.4f);
        var white = Paint(new(0.86f, 0.86f, 0.82f, 1), roughness: 0.45f);
        var dark = Paint(new(0.1f, 0.13f, 0.17f, 1), roughness: 0.3f);
        Part(red, Vector3.Zero, Boat.Size);
        Part(red, new(0, 0.05f, -1.5f), new(0.98f, 0.55f, 0.98f), turned: true);
        Part(white, new(0, 0.36f, 0), new(1.5f, 0.08f, 3.05f));
        Part(white, new(0, 0.75f, 0.35f), new(1, 0.75f, 1.1f));
        Part(dark, new(0, 0.85f, 0.34f), new(1.04f, 0.3f, 1.14f));
        Part(dark, new(0, 0.1f, 1.62f), new(0.3f, 0.7f, 0.3f));
        _boat = _runtime.App.AddBehaviour<Boat>(_runtime.App.Spawn(hull));

        void Part(Material material, Vector3 position, Vector3 size, bool turned = false)
        {
            var part = hull.Add(new Node("Boat part", Shared.Cube, material));
            part.Transform.Position = position;
            part.Transform.Scale = size;
            if (turned) part.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4);
        }
    }
}

/// <summary>
/// A boat driven with the input action "Steer": up and down are the throttle, left and right the rudder. The propeller
/// pushes at the stern, and only while it is under water. X follows the boat with the camera and V starts or stops a
/// current in the sea, which carries everything that floats.
/// </summary>
internal sealed class Boat : KeyScript
{
    public static readonly Vector3 Size = new(1.4f, 0.65f, 3), Mooring = new(-1.5f, 0.2f, -9);
    private const float Thrust = 6, RudderAngle = 0.45f, KeelGrip = 1.5f;

    private static readonly InputActionMap Actions = new([
        new("Boat", true, [
            new("Steer", InputActionType.Vector, [new(Up: "Key/Up", Down: "Key/Down", Left: "Key/Left", Right: "Key/Right"), new("Pad/LeftStick")]),
        ]),
    ]);

    private (Vector3 Position, Vector3 Target) _quayView;
    private bool _watched;

    /// <summary>Whether the camera follows the boat. Clearing it leaves the camera to whoever moves it next.</summary>
    public bool Watched
    {
        get => _watched;
        set
        {
            if (value && !_watched) _quayView = (Scene.MainCamera.Position, Scene.MainCamera.Position + Scene.MainCamera.Forward);
            _watched = value;
        }
    }

    public string Status => App.GetBody(Node) is { } hull
        ? FormattableString.Invariant($"{hull.LinearVelocity.Length():0.0} m/s, heading {Heading(hull):0}°") : "";

    public override void Start() => App.Input.Load(Actions);

    public override void FixedUpdate(Time time)
    {
        if (App.GetBody(Node) is not { } hull) return;
        var steer = App.Input.Vector("Steer");
        var forward = Vector3.Transform(-Vector3.UnitZ, hull.Rotation);
        var stern = hull.Position + Vector3.Transform(new Vector3(0, -Size.Y / 2, Size.Z / 2), hull.Rotation);
        if (App.WaterAt(stern) is not { } water || !(water.GetHeight(stern.X, stern.Z) > stern.Y)) return;

        var push = Vector3.Transform(forward, Quaternion.CreateFromAxisAngle(Vector3.UnitY, steer.X * RudderAngle));
        if (steer.Y != 0) hull.ApplyImpulseAt(push * (steer.Y * Thrust * hull.Mass * time.Delta), stern);
        // The keel keeps the hull from sliding sideways.
        var side = Vector3.Transform(Vector3.UnitX, hull.Rotation);
        hull.ApplyImpulse(side * (-Vector3.Dot(hull.LinearVelocity, side) * KeelGrip * hull.Mass * time.Delta));
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.X))
        {
            Watched = !Watched;
            if (!Watched)
            {
                Scene.MainCamera.Position = _quayView.Position;
                Scene.MainCamera.LookAt(_quayView.Target);
            }
            Log.Info($"Boat demo: {(Watched ? "watching the boat" : "back on the quay")}, {Status}.");
        }
        if (Pressed(Key.V) && App.GetWater(Scene.Root.Find("Sea")!) is { } sea)
        {
            sea.Settings = sea.Settings with { CurrentSpeed = sea.Settings.CurrentSpeed == 0 ? 1.2f : 0, CurrentDirectionDegrees = 180 };
            Log.Info(FormattableString.Invariant($"Boat demo: the sea current is {sea.Settings.CurrentSpeed:0.0} m/s."));
        }
    }

    public override void LateUpdate(Time time)
    {
        if (!Watched) return;
        var camera = Scene.MainCamera;
        camera.Position = Node.Transform.Position + new Vector3(4.2f, 3.4f, 6.5f);
        camera.LookAt(Node.Transform.Position);
    }

    /// <summary>Degrees from north (−Z), clockwise seen from above.</summary>
    private static float Heading(PhysicsBody hull)
    {
        var forward = Vector3.Transform(-Vector3.UnitZ, hull.Rotation);
        return (MathF.Atan2(forward.X, -forward.Z) * 180 / MathF.PI + 360) % 360;
    }
}
