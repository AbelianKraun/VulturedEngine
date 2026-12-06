using System.Numerics;
using Vultured;
using Vultured.Physics;
using ImGuiNET;
using Silk.NET.Input;

internal sealed class JointsScene : DemoScene
{
    private readonly List<(PhysicsBody Body, Node Visual)> _moving = [];
    private readonly List<DebugLine> _lines = [];
    private PhysicsWorld _world = null!;
    private RevoluteJoint _motor = null!;
    private FixedJoint _breakable = null!;
    private PhysicsBody _load = null!;
    private readonly ColliderViewportTool _tool = new();
    private int _triggerEntries;

    public override string Name => "joints";
    public override string Description => "Banco PhysX con vincoli, motore, giunto a rottura, trigger e modifica dei collider.";

    protected override void OnLoad()
    {
        PlaceCamera(new(2.6f, 6.7f, 10.0f), new(0, 1.3f, -0.8f));
        AddGround(checkered: false);
        _world = Own(new PhysicsWorld());
        _world.CreateStatic(new ColliderShape.Box(new(20, 1, 20)), new(0, -0.5f, 0)).Layer = 1;
        var support = Paint(new(0.13f, 0.21f, 0.28f, 1), metallic: 0.2f);
        var amber = Paint(new(0.90f, 0.38f, 0.07f, 1), metallic: 0.2f);
        var blue = Paint(new(0.05f, 0.43f, 0.77f, 1), metallic: 0.4f);
        var mint = Paint(new(0.13f, 0.70f, 0.44f, 1), metallic: 0.2f);
        var red = Paint(new(0.79f, 0.14f, 0.09f, 1));
        var axle = Own(Mesh.Create(Device, MeshData.Cylinder()));

        var pivot = new Vector3(-5, 2.8f, 1.6f);
        PivotMarker("Hinge support", pivot, support);
        var pendulum = Box("Hinge pendulum", pivot + new Vector3(0, -0.85f, 0), new(0.28f, 1.7f, 0.38f), amber);
        var hinge = _world.CreateRevoluteJoint(null, pendulum, JointFrames.FromWorld(null, pendulum, pivot, Vector3.UnitZ));
        hinge.SetLimit(-0.88f, 0.88f);
        pendulum.AngularVelocity = 3.2f * Vector3.UnitZ;

        pivot = new(-1.85f, 3.25f, 1.55f);
        PivotMarker("Rope support", pivot, support);
        PhysicsBody? previous = null;
        for (var i = 0; i < 6; i++)
        {
            var anchor = pivot - new Vector3(0, i * 0.43f, 0);
            var ball = Ball($"Rope sphere {i + 1}", anchor - Vector3.UnitY * 0.215f, 0.18f, mint);
            var sphere = _world.CreateSphericalJoint(previous, ball, JointFrames.FromWorld(previous, ball, anchor));
            sphere.SetConeLimit(1.05f, 1.05f);
            previous = ball;
        }

        pivot = new(1.4f, 1.55f, 1.65f);
        PivotMarker("Motor support", pivot - new Vector3(0, 0, 0.34f), support);
        var wheel = Dynamic("Motor wheel", axle, blue, pivot, new(1.55f, 0.40f, 1.55f),
            new ColliderShape.Capsule(0.7f, 1.4f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2));
        var wheelNode = _moving[^1].Visual;
        wheelNode.Add(new Node("Rotation marker") { Mesh = Shared.Cube, Material = amber }).Transform.Position = new(0.27f, 0.64f, 0);
        wheelNode.Children[^1].Transform.Scale = new(0.14f, 0.20f, 0.38f);
        _motor = _world.CreateRevoluteJoint(null, wheel, JointFrames.FromWorld(null, wheel, pivot, Vector3.UnitZ));
        _motor.SetMotor(2, 100);

        pivot = new(4.5f, 0.73f, 1.65f);
        Add("Cart track", Shared.Cube, support, pivot - Vector3.UnitY * 0.43f, new(2.6f, 0.14f, 0.56f));
        var cart = Box("Prismatic slider", pivot, new(0.80f, 0.48f, 0.70f), amber);
        var slider = _world.CreatePrismaticJoint(null, cart, JointFrames.FromWorld(null, cart, pivot, Vector3.UnitX));
        slider.SetLimit(-0.9f, 0.9f, 30f, 4f);
        cart.LinearVelocity = Vector3.UnitX * 2.5f;

        pivot = new(-4.9f, 3.2f, -3.3f);
        PivotMarker("Spring support", pivot, support);
        var bob = Ball("Spring bob", pivot - Vector3.UnitY * 1.9f, 0.4f, blue);
        var spring = _world.CreateDistanceJoint(null, bob, new JointFrames(new(pivot, Quaternion.Identity), JointFrame.Identity));
        spring.SetRange(1.0f, 1.22f);
        spring.SetSpring(180, 8);

        pivot = new(-2.2f, 1.25f, -3.2f);
        Add("Door jamb", Shared.Cube, support, pivot, new(0.16f, 2.5f, 0.21f));
        var doorRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.75f);
        var door = Dynamic("D6 door", Shared.Cube, mint,
            pivot + Vector3.Transform(new Vector3(0.58f, 0, 0), doorRotation), new(1.16f, 1.75f, 0.16f),
            new ColliderShape.Box(new(1.16f, 1.75f, 0.16f)), doorRotation);
        var doorJoint = _world.CreateD6Joint(null, door, JointFrames.FromWorld(null, door, pivot, Vector3.UnitY));
        doorJoint.SetMotion(D6Axis.Twist, JointMotion.Limited);
        doorJoint.SetTwistLimit(-1.2f, 1.2f);
        doorJoint.SetDrive(D6Drive.Twist, 65, 12);
        doorJoint.SetDriveTarget(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.75f));

        pivot = new(1.35f, 2.65f, -3.1f);
        PivotMarker("Breakable support", pivot, support);
        _load = Box("Suspended weight", pivot - Vector3.UnitY * 0.65f, new(0.75f, 0.82f, 0.75f), red);
        _breakable = _world.CreateFixedJoint(null, _load, JointFrames.FromWorld(null, _load, _load.Position));
        _breakable.Tag = "Suspended weight";
        _breakable.SetBreakLimits(200, PhysicsJoint.Unbreakable);
        _world.JointBroken += joint => Log.Info($"JointBroken: {joint.Tag ?? joint.GetType().Name}");

        var pool = new Vector3(4.55f, 0.08f, -3.15f);
        Add("Pool", Shared.Cube, blue, pool, new(2.0f, 0.13f, 1.8f));
        var trigger = _world.CreateStatic(new ColliderShape.Box(new(1.92f, 1.05f, 1.72f)), pool + Vector3.UnitY * 0.65f);
        trigger.Tag = "Pool";
        trigger.Colliders[0].IsTrigger = true;
        _world.TriggerEntered += entry =>
        {
            _triggerEntries++;
            Log.Info($"TriggerEntered: {entry.OtherBody.Tag} entered {entry.TriggerBody.Tag}");
        };
        Ball("Pool float", pool + Vector3.UnitY * 3, 0.25f, amber);
    }

    private void PivotMarker(string label, Vector3 pivot, Material material) =>
        Add(label, Shared.Cube, material, pivot, new(0.60f, 0.19f, 0.38f));

    private PhysicsBody Box(string name, Vector3 at, Vector3 size, Material material) =>
        Dynamic(name, Shared.Cube, material, at, size, new ColliderShape.Box(size));

    private PhysicsBody Ball(string name, Vector3 at, float radius, Material material) =>
        Dynamic(name, Shared.Sphere, material, at, new(radius * 2), new ColliderShape.Sphere(radius));

    private PhysicsBody Dynamic(string name, Mesh mesh, Material material, Vector3 at, Vector3 scale,
        ColliderShape shape, Quaternion? rotation = null)
    {
        var node = Add(name, mesh, material, at, scale);
        var body = _world.CreateDynamic(shape, at, rotation);
        body.Mass = 2;
        body.Tag = name;
        _moving.Add((body, node));
        return body;
    }

    public override void KeyDown(Key key)
    {
        _tool.KeyDown(key);
        switch (key)
        {
            case Key.Number1: _motor.SetMotor(-2, 100); break;
            case Key.Number2: _motor.SetMotor(0, 100); break;
            case Key.Number3: _motor.SetMotor(2, 100); break;
            case Key.L when !_breakable.IsBroken && !_load.IsKinematic:
                _load.Mass += 7;
                // Give the sleeping constraint a step to react to the new load.
                _load.ApplyImpulse(-Vector3.UnitY * 0.02f);
                break;
        }
    }

    public override void Update(float deltaSeconds)
    {
        _world.Advance(deltaSeconds);
        foreach (var (body, visual) in _moving)
        {
            body.GetInterpolatedPose(_world.Alpha, out var position, out var rotation);
            visual.Transform.Position = position;
            visual.Transform.Rotation = rotation;
        }

        _tool.Update(App, _world);
        DrawPhysics();

        if (_tool.SelectedBody is { } selected)
        {
            ImGui.SetNextWindowPos(new(InspectorWindowX(), 12), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSize(new(340, 365), ImGuiCond.FirstUseEver);
            if (ImGui.Begin("Physics inspector"))
            {
                ImGui.TextUnformatted(selected.Tag?.ToString() ?? "Body");
                _tool.DrawMode();
                PhysicsInspector.DrawBody(selected);
                foreach (var joint in _world.Joints)
                    if (joint.BodyA == selected || joint.BodyB == selected) PhysicsInspector.DrawJoint(joint);
            }
            ImGui.End();
        }

        DrawWorldLabel("Hinge", new(-5, 3.12f, 1.6f));
        DrawWorldLabel("Spherical rope", new(-1.85f, 3.57f, 1.55f));
        DrawWorldLabel("Motor", new(1.4f, 2.62f, 1.65f));
        DrawWorldLabel("Prismatic", new(4.5f, 1.43f, 1.65f));
        DrawWorldLabel("Distance spring", new(-4.9f, 3.52f, -3.3f));
        DrawWorldLabel("D6 door", new(-2.2f, 2.65f, -3.2f));
        DrawWorldLabel(_breakable.IsBroken ? "Joint snapped" : $"Fixed joint  {_load.Mass:F0} kg", new(1.35f, 2.99f, -3.1f));
        DrawWorldLabel($"Pool trigger  {_triggerEntries}", new(4.55f, 1.4f, -3.15f));
        DrawHint(Options.Deterministic
            ? "Left click  inspect body    1 / 2 / 3  motor -2 / 0 / +2 rad/s    L  add 7 kg"
            : "Left click  select / drag    4 / 5 / 6  move / resize / rotate    1 / 2 / 3  motor    L  add 7 kg");
    }

    private float InspectorWindowX() => MathF.Max(12, App.Canvas.Size.X - 360);

    private void DrawPhysics()
    {
        var colliderColor = new Vector4(0.15f, 0.83f, 0.98f, 1);
        foreach (var body in _world.Bodies)
        {
            if (body.Layer == 1) continue;
            foreach (var collider in body.Colliders)
            {
                _lines.Clear();
                PhysicsDebugDraw.AddCollider(collider, _lines);
                foreach (var line in _lines)
                    DebugDraw.Line(line.From, line.To, collider == _tool.Selected ? DebugColors.Yellow : colliderColor);
            }
        }
        _lines.Clear();
        foreach (var joint in _world.Joints) PhysicsDebugDraw.AddJoint(joint, _lines);
        foreach (var line in _lines) DebugDraw.Line(line.From, line.To, new(1, 0.56f, 0.15f, 1));
    }
}
