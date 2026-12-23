using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

/// <summary>
/// The body settings bay at the right edge: a launcher fires at a thin wall and a box is kicked along a rail.
/// <see cref="BodySettingsDemo"/> owns the bodies.
/// </summary>
internal sealed partial class PhysicsScene
{
    private static readonly Vector3 BodiesOrigin = new(9.0f, 0, 3.9f);
    private BodySettingsDemo _bodies = null!;

    private void BuildBodySettings()
    {
        var dark = Paint(new(0.13f, 0.21f, 0.28f, 1), metallic: 0.2f);
        var o = BodiesOrigin;
        Add("Launcher", Shared.Cube, dark, o + new Vector3(-2, 0.6f, 0), new(0.7f, 0.3f, 0.3f));
        Add("Launcher stand", Shared.Cube, dark, o + new Vector3(-2, 0.23f, 0), new(0.2f, 0.46f, 0.2f));
        Add("Thin wall", Shared.Cube, Paint(new(0.05f, 0.43f, 0.77f, 1)), o + new Vector3(0, BodySettingsDemo.WallSize.Y / 2, 0), BodySettingsDemo.WallSize);
        Add("Backstop", Shared.Cube, dark, o + BodySettingsDemo.BackstopOffset, BodySettingsDemo.BackstopSize);
        Add("Rail", Shared.Cube, dark, o + new Vector3(0, 0.01f, BodySettingsDemo.RailZ), new(4, 0.02f, 0.06f));
        var bullet = Add("Bullet", Shared.Sphere, Paint(new(0.90f, 0.38f, 0.07f, 1)), o, new(BodySettingsDemo.BulletRadius * 2));
        var box = Add("Plane-locked box", Shared.Cube, Paint(new(0.13f, 0.70f, 0.44f, 1)), o, new(BodySettingsDemo.BoxSize));
        _bodies = _runtime.App.AddBehaviour<BodySettingsDemo>(Scene.Root.Add(new Node("Body settings")));
        _bodies.Configure(o, bullet, box);
    }

    private void DrawBodySettingsLabels()
    {
        DrawWorldLabel($"{(_bodies.Swept ? "CONTINUOUS" : "DISCRETE")} COLLISION  {_bodies.Stopped} stopped, {_bodies.Passed} passed",
            BodiesOrigin + new Vector3(0, 0.2f, 1.0f));
        DrawWorldLabel(_bodies.PlaneLocked ? "Locked to a plane" : "Free", BodiesOrigin + new Vector3(0, 1.7f, BodySettingsDemo.RailZ));
    }
}

/// <summary>
/// Changes body settings from script, on bodies it creates in <see cref="AppServices.Physics"/>. A bullet crosses 60 cm
/// a step, so it passes a 4 cm wall until C turns on <see cref="CollisionDetection.Continuous"/>. A box takes kicks in
/// every direction and stays over its rail while <see cref="PhysicsBody.LockedAxes"/> holds it to a plane; P frees it.
/// </summary>
internal sealed class BodySettingsDemo : KeyScript
{
    public const float BulletRadius = 0.12f, BoxSize = 0.5f, RailZ = -2;
    public static readonly Vector3 WallSize = new(0.04f, 0.9f, 0.5f), BackstopSize = new(0.5f, 0.9f, 0.5f), BackstopOffset = new(1.2f, 0.45f, 0);
    private const BodyAxes Plane = BodyAxes.PositionZ | BodyAxes.RotationX | BodyAxes.RotationY;
    private const float ShotSeconds = 1.2f;

    private Vector3 _origin;
    private Node _bulletNode = null!, _boxNode = null!;
    private PhysicsBody _bullet = null!, _box = null!;
    private float _untilShot;
    private int _shots;

    public bool Swept => _bullet.CollisionDetection == CollisionDetection.Continuous;
    public bool PlaneLocked => _box.LockedAxes == Plane;
    public int Stopped { get; private set; }
    public int Passed { get; private set; }

    public void Configure(Vector3 origin, Node bullet, Node box)
    {
        (_origin, _bulletNode, _boxNode) = (origin, bullet, box);
        var physics = App.Physics;
        physics.CreateStatic(new ColliderShape.Box(new(8, 1, 8)), origin - Vector3.UnitY * 0.5f);
        physics.CreateStatic(new ColliderShape.Box(WallSize), origin + new Vector3(0, WallSize.Y / 2, 0));
        physics.CreateStatic(new ColliderShape.Box(BackstopSize), origin + BackstopOffset);
        _bullet = physics.CreateDynamic(new ColliderShape.Sphere(BulletRadius), origin);
        _bullet.AngularDamping = 3;
        _box = physics.CreateDynamic(new ColliderShape.Box(new(BoxSize)), origin);
        _box.LockedAxes = Plane;
        ResetBox();
        Fire();
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.C))
        {
            _bullet.CollisionDetection = Swept ? CollisionDetection.Discrete : CollisionDetection.Continuous;
            Stopped = Passed = 0;
            Fire();
            Log.Info($"Body settings demo: Behaviour set collision detection to {_bullet.CollisionDetection}.");
        }
        if (Pressed(Key.P))
        {
            _box.LockedAxes = PlaneLocked ? BodyAxes.None : Plane;
            ResetBox();
            Log.Info($"Body settings demo: Behaviour set the locked axes to {_box.LockedAxes}.");
        }

        _untilShot -= time.Delta;
        if (_untilShot <= 0)
        {
            var passed = _bullet.Position.X > _origin.X;
            if (passed) Passed++;
            else Stopped++;
            Log.Info($"Body settings demo: the bullet {(passed ? "passed" : "stopped at")} the wall ({_bullet.CollisionDetection}).");
            Fire();
        }
        Follow(_bulletNode, _bullet);
        Follow(_boxNode, _box);
    }

    private void Fire()
    {
        _untilShot = ShotSeconds;
        // From here the steps land 30 cm before and 30 cm behind the wall's centre.
        _bullet.SetPose(_origin + new Vector3(-1.5f, 0.6f, 0), Quaternion.Identity);
        _bullet.AngularVelocity = Vector3.Zero;
        _bullet.LinearVelocity = new(36, 0, 0);

        if (MathF.Abs(_box.Position.Z - _origin.Z - RailZ) > 1.2f) ResetBox();
        var side = _shots++ % 2 == 0 ? 1 : -1;
        _box.ApplyImpulseAt(new Vector3(1.2f * side, 3, 0.9f) * _box.Mass, _box.Position + new Vector3(-0.1f * side, 0, 0.1f));
    }

    private void ResetBox()
    {
        _box.SetPose(_origin + new Vector3(0, BoxSize / 2, RailZ), Quaternion.Identity);
        _box.LinearVelocity = _box.AngularVelocity = Vector3.Zero;
    }

    private void Follow(Node node, PhysicsBody body)
    {
        body.GetInterpolatedPose(App.Physics.Alpha, out var position, out var rotation);
        node.Transform.Position = position;
        node.Transform.Rotation = rotation;
    }
}
