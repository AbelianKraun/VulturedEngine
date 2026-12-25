using System.Numerics;
using Vultured;
using Vultured.Physics;
using ImGuiNET;
using Silk.NET.Input;

/// <summary>
/// Fourteen stations: a pile of rigid bodies, colliders edited while they simulate, a joint bench (hinge, rope, motor, slider,
/// spring, D6 door, breakable joint, trigger), scene and PhysX queries, the web player's CPU queries driving a character
/// from a Behaviour, continuous collision and axis locks switched from a Behaviour, a prefab spawner, force zones, a walk
/// over floors of several surfaces, a yard of cables, one of compound colliders, one of breakable objects, a ground where mannequins fall and a yard where time runs back. The last nine use the scene runtime's own PhysX world.
/// </summary>
internal sealed partial class PhysicsScene : DemoScene
{
    private static readonly Vector3 PileOrigin = new(-6, 0, 3.5f);
    private static readonly Vector3 CollidersOrigin = new(2.5f, 0, 3.5f);
    private static readonly Vector3 JointsOrigin = new(0, 0, -5);
    private static readonly Vector3 QueriesOrigin = new(10, 0, -4.5f);
    private static readonly Vector3 WebOrigin = new(-10.5f, 0, -4.5f);

    private readonly ColliderViewportTool _tool = new();
    private readonly List<(PhysicsBody Body, Node Visual)> _moving = [];
    private readonly List<PhysicsBody> _overlaps = [];
    private readonly List<DebugLine> _lines = [];
    private PhysicsPlayground _physics = null!;
    private PhysicsWorld _world = null!;
    private RevoluteJoint _motor = null!;
    private FixedJoint _breakable = null!;
    private PhysicsBody _load = null!;
    private PhysicsBody _capsule = null!;
    private PhysicsBody _queryBody = null!;
    private Node _querySphere = null!;
    private Node _ground = null!;
    private SceneRuntime _runtime = null!;
    private WebCharacter _webCharacter = null!;
    private WebPhysics _webQueries = null!;
    private float _elapsed;
    private int _liveEdits;
    private int _triggerEntries;
    private bool _throwRequested;
    private bool _sweep;
    private bool _overlap;

    public override string Name => "physics";
    public override string Description =>
        "PhysX rigid bodies, live collider editing, joints, triggers, raycasts, sweeps and overlaps, continuous collision, axis locks, prefabs spawned at runtime, force zones and explosions, surface types with their footsteps and impacts, cables and ropes, bodies of several shapes and meshes split into convex hulls, a pane and a wall that break into pieces, mannequins that balls knock over and that get up again, a tower that time puts back up while a ghost repeats a path, a bowling lane whose play session is recorded and replayed exactly, and the web player's CPU queries.";

    public override IReadOnlyList<AppServices> SessionScenes => [_runtime.App];

    protected override void OnLoad()
    {
        // Created before the nodes, so it runs only what is added to it below. The spawner's prefab names its behaviours, as a
        // project's nodes do, so they need a script assembly to come from.
        _runtime = Own(new SceneRuntime(App, Scene, null, new() { ResolveTexture = key => key == SurfaceWalk.Dent ? _dent : null, ReadPcm = SurfaceSounds.Read, ReadModel = key => key == Mannequin ? MannequinModel : throw new FileNotFoundException(key) }, isolatedWidgets: true, sharedScripts: new([typeof(CrateSpawner), typeof(SpawnedCrate)])));
        PlaceCamera(new(0, 9, 12.5f), new(0, 0.6f, -1.8f));
        var ground = _ground = AddGround(new(0.42f, 0.47f, 0.52f, 1), checkered: false);
        ground.Transform.Scale = new(2, 1, 2);
        // The web station's CPU queries see the ground through this authored body (scaled with the node).
        ground.Components = ground.Components! with { Body = new() { BoxSize = new(20, 1, 20), Offset = new(0, -0.5f, 0) } };
        _physics = Own(PhysicsPlayground.TryCreate(Scene, Shared.Sphere, Paint(new(0.95f, 0.9f, 0.2f, 1), roughness: 0.25f))
            ?? throw new InvalidOperationException("The physics scene needs the PhysX runtime."));
        _world = _physics.World;
        // Layer 1 holds the scenery: no outline, not pickable, ignored by the sweep and overlap queries.
        _world.CreateStatic(new ColliderShape.Box(new(40, 1, 40)), new(0, -0.5f, 0)).Layer = 1;

        BuildPile();
        BuildColliders();
        BuildJoints();
        BuildQueries();
        BuildWebQueries();
        BuildBodySettings();
        BuildSpawner();
        BuildForceZones();
        BuildSurfaces();
        BuildCables();
        BuildCompounds();
        BuildBreakables();
        BuildRagdolls();
        BuildRewind();
        BuildSession();
    }

    private void BuildPile()
    {
        var wood = Paint(new(0.85f, 0.55f, 0.25f, 1), 0f, 0.6f);
        var teal = Paint(new(0.1f, 0.75f, 0.8f, 1), 0f, 0.35f);
        var steel = Paint(new(0.8f, 0.82f, 0.85f, 1), 1f, 0.3f);
        var pink = Paint(new(0.95f, 0.3f, 0.55f, 1), 0f, 0.4f);
        var capsuleMesh = Own(Mesh.Create(Device, MeshData.Capsule(radius: 0.2f, height: 0.9f)));
        var cylinderMesh = Own(Mesh.Create(Device, MeshData.Cylinder(radius: 0.3f, height: 0.7f)));
        var surface = _world.CreateMaterial(0.7f, 0.6f, 0.15f);

        void Body(ColliderShape shape, Mesh mesh, Vector3 scale, Material material, Vector3 position, Quaternion? rotation = null) =>
            // Rolling shapes settle within a few seconds.
            _physics.AddBody(shape, mesh, material, scale, PileOrigin + position, rotation, surface).AngularDamping = 1.5f;

        var box = new ColliderShape.Box(new Vector3(0.6f));
        foreach (var (position, yaw) in (ReadOnlySpan<(Vector3, float)>)
                 [(new Vector3(0, 0.3f, 0), 0f), (new Vector3(0.05f, 1.0f, 0.02f), 0.4f),
                  (new Vector3(-1.1f, 0.3f, -0.3f), 0.2f), (new Vector3(-1.12f, 1.0f, -0.28f), 0.9f),
                  (new Vector3(0.9f, 0.3f, 0.6f), 0.6f)])
            Body(box, Shared.Cube, new Vector3(0.6f), wood, position, Quaternion.CreateFromYawPitchRoll(yaw, 0, 0));

        Body(new ColliderShape.Sphere(0.3f), Shared.Sphere, new Vector3(0.6f), teal, new(0.45f, 2.6f, 0.1f));
        Body(new ColliderShape.Sphere(0.3f), Shared.Sphere, new Vector3(0.6f), teal, new(-0.5f, 1.8f, 0.8f));
        Body(new ColliderShape.Capsule(0.2f, 0.9f), capsuleMesh, Vector3.One, steel, new(0.2f, 3.3f, -0.35f),
            Quaternion.CreateFromYawPitchRoll(0.5f, 0, 0.9f));
        Body(new ColliderShape.Capsule(0.2f, 0.9f), capsuleMesh, Vector3.One, steel, new(0.9f, 2.4f, -0.4f),
            Quaternion.CreateFromYawPitchRoll(0, 0, 1.4f));
        Body(ColliderShape.Cylinder(0.3f, 0.7f), cylinderMesh, Vector3.One, pink, new(0.7f, 2.0f, 0.55f),
            Quaternion.CreateFromYawPitchRoll(0, 0.3f, 0));
    }

    private void BuildColliders()
    {
        var stage = Paint(new(0.12f, 0.20f, 0.29f, 1), metallic: 0.35f);
        foreach (var x in new[] { -2.6f, 0f, 2.6f })
        {
            var position = CollidersOrigin + new Vector3(x, 0.15f, 0);
            var size = new Vector3(2.15f, 0.30f, 2.05f);
            Add("Platform", Shared.Cube, stage, position, size);
            _world.CreateStatic(new ColliderShape.Box(size), position).Layer = 1;
        }

        var sphere = _world.CreateDynamic(new ColliderShape.Sphere(0.55f), CollidersOrigin + new Vector3(-2.6f, 0.85f, 0));
        Track("Sphere", sphere, Shared.Sphere, Paint(new(0.08f, 0.42f, 0.69f, 1)), new(1.1f));
        var boxSize = new Vector3(1.25f, 1.05f, 1.15f);
        var box = _world.CreateDynamic(new ColliderShape.Box(boxSize), CollidersOrigin + new Vector3(0, 0.825f, 0));
        Track("Box", box, Shared.Cube, Paint(new(0.82f, 0.40f, 0.10f, 1)), boxSize);
        _tool.Selected = box.Colliders[0];
        _capsule = _world.CreateKinematic(new ColliderShape.Capsule(0.42f, 1.8f), CollidersOrigin + new Vector3(2.6f, 1.25f, 0));
        _capsule.Colliders[0].OffsetRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.2f);
        Track("Capsule", _capsule, Own(Mesh.Create(Device, MeshData.Capsule(0.42f, 1.8f))),
            Paint(new(0.10f, 0.57f, 0.37f, 1)), Vector3.One);
        _moving[^1].Visual.Transform.Rotation = _capsule.Colliders[0].OffsetRotation;
    }

    private void Track(string name, PhysicsBody body, Mesh mesh, Material material, Vector3 scale)
    {
        body.Tag = name;
        _moving.Add((body, Add(name, mesh, material, body.Position, scale)));
    }

    private void BuildJoints()
    {
        var o = JointsOrigin;
        var support = Paint(new(0.13f, 0.21f, 0.28f, 1), metallic: 0.2f);
        var amber = Paint(new(0.90f, 0.38f, 0.07f, 1), metallic: 0.2f);
        var blue = Paint(new(0.05f, 0.43f, 0.77f, 1), metallic: 0.4f);
        var mint = Paint(new(0.13f, 0.70f, 0.44f, 1), metallic: 0.2f);
        var red = Paint(new(0.79f, 0.14f, 0.09f, 1));
        var axle = Own(Mesh.Create(Device, MeshData.Cylinder()));

        var pivot = o + new Vector3(-5, 2.8f, 1.6f);
        PivotMarker("Hinge support", pivot, support);
        var pendulum = Box("Hinge pendulum", pivot + new Vector3(0, -0.85f, 0), new(0.28f, 1.7f, 0.38f), amber);
        var hinge = _world.CreateRevoluteJoint(null, pendulum, JointFrames.FromWorld(null, pendulum, pivot, Vector3.UnitZ));
        hinge.SetLimit(-0.88f, 0.88f);
        pendulum.AngularVelocity = 3.2f * Vector3.UnitZ;

        pivot = o + new Vector3(-1.85f, 3.25f, 1.55f);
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

        pivot = o + new Vector3(1.4f, 1.55f, 1.65f);
        PivotMarker("Motor support", pivot - new Vector3(0, 0, 0.34f), support);
        var wheel = Dynamic("Motor wheel", axle, blue, pivot, new(1.55f, 0.40f, 1.55f),
            new ColliderShape.Capsule(0.7f, 1.4f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2));
        var wheelNode = _moving[^1].Visual;
        wheelNode.Add(new Node("Rotation marker", Shared.Cube, amber)).Transform.Position = new(0.27f, 0.64f, 0);
        wheelNode.Children[^1].Transform.Scale = new(0.14f, 0.20f, 0.38f);
        _motor = _world.CreateRevoluteJoint(null, wheel, JointFrames.FromWorld(null, wheel, pivot, Vector3.UnitZ));
        _motor.SetMotor(2, 100);

        pivot = o + new Vector3(4.5f, 0.73f, 1.65f);
        Add("Cart track", Shared.Cube, support, pivot - Vector3.UnitY * 0.43f, new(2.6f, 0.14f, 0.56f));
        var cart = Box("Prismatic slider", pivot, new(0.80f, 0.48f, 0.70f), amber);
        var slider = _world.CreatePrismaticJoint(null, cart, JointFrames.FromWorld(null, cart, pivot, Vector3.UnitX));
        slider.SetLimit(-0.9f, 0.9f, 30f, 4f);
        cart.LinearVelocity = Vector3.UnitX * 2.5f;

        pivot = o + new Vector3(-4.9f, 3.2f, -3.3f);
        PivotMarker("Spring support", pivot, support);
        var bob = Ball("Spring bob", pivot - Vector3.UnitY * 1.9f, 0.4f, blue);
        var spring = _world.CreateDistanceJoint(null, bob, new JointFrames(new(pivot, Quaternion.Identity), JointFrame.Identity));
        spring.SetRange(1.0f, 1.22f);
        spring.SetSpring(180, 8);

        pivot = o + new Vector3(-2.2f, 1.25f, -3.2f);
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

        pivot = o + new Vector3(1.35f, 2.65f, -3.1f);
        PivotMarker("Breakable support", pivot, support);
        _load = Box("Suspended weight", pivot - Vector3.UnitY * 0.65f, new(0.75f, 0.82f, 0.75f), red);
        _breakable = _world.CreateFixedJoint(null, _load, JointFrames.FromWorld(null, _load, _load.Position));
        _breakable.Tag = "Suspended weight";
        _breakable.SetBreakLimits(200, PhysicsJoint.Unbreakable);
        _world.JointBroken += joint => Log.Info($"JointBroken: {joint.Tag ?? joint.GetType().Name}");

        var pool = o + new Vector3(4.55f, 0.08f, -3.15f);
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

    private void BuildQueries()
    {
        var blue = Paint(new(0.06f, 0.38f, 0.82f, 1), roughness: 0.29f);
        _querySphere = Add("Moving sphere", Shared.Sphere, blue, QueriesOrigin + new Vector3(0, 1, 0), new(1.7f));
        _queryBody = _world.CreateDynamic(new ColliderShape.Sphere(0.85f), _querySphere.Transform.Position);
        _queryBody.IsKinematic = true;

        var orange = Paint(new(0.85f, 0.31f, 0.08f, 1), roughness: 0.35f, albedo: Shared.Checker);
        var mint = Paint(new(0.12f, 0.64f, 0.36f, 1));
        var boxes = new (Vector3, Material)[]
            { (new(-2.2f, 0.65f, 0.5f), orange), (new(2.1f, 0.65f, -0.5f), mint), (new(0.1f, 0.65f, -2.6f), orange) };
        for (var i = 0; i < boxes.Length; i++)
        {
            var (offset, material) = boxes[i];
            var position = QueriesOrigin + offset;
            var node = Add($"Query box {i + 1}", Shared.Cube, material, position, new(1.3f));
            node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.35f);
            _world.CreateStatic(new ColliderShape.Box(new(1.3f)), position, node.Transform.Rotation);
        }
    }

    private void BuildWebQueries()
    {
        var cube = Add("Triangle mesh", Shared.Cube, Paint(new(0.82f, 0.32f, 0.07f, 1)), WebOrigin + new Vector3(0, 0.6f, 0), new(1.2f));
        cube.Components = cube.Components! with { MeshRenderer = new() { Mesh = "query-cube" } };
        cube.Components = cube.Components! with { Body = new() { Shape = BodyShape.TriangleMesh } };
        var sphere = Add("Sphere collider", Shared.Sphere, Paint(new(0.13f, 0.62f, 0.38f, 1)),
            WebOrigin + new Vector3(-2, 0.6f, -0.3f), new(1.2f));
        sphere.Components = sphere.Components! with { Body = new() { Shape = BodyShape.Sphere } };
        var player = Scene.Root.Add(new Node("Character") { Components = new() { Character = new() } });
        player.Transform.Position = WebOrigin + new Vector3(1.9f, 0, 0.3f);
        var avatar = Add("Character mesh", Shared.Sphere, Paint(new(0.07f, 0.34f, 0.83f, 1)), new(0, 0.7f, 0), new(0.65f, 1.4f, 0.65f));
        player.Add(avatar);

        var mesh = MeshData.Cube();
        _webQueries = new WebPhysics(() => [Scene], key => key == "query-cube" ? mesh : null);
        _webCharacter = new WebCharacter(player, _webQueries);
        _runtime.App.AddBehaviour<QueryMovement>(player).Controller = _webCharacter;
    }

    public override void KeyDown(Key key)
    {
        _tool.KeyDown(key);
        switch (key)
        {
            case Key.F: _throwRequested = true; break;
            case Key.Q: _sweep = true; break;
            case Key.E: _overlap = !_overlap; break;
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
        _elapsed += deltaSeconds;
        var webStart = System.Diagnostics.Stopwatch.GetTimestamp();
        _runtime.Update(Time);
        Renderer.Timings.Lap("Web CPU queries", webStart);

        _querySphere.Transform.Position = QueriesOrigin + new Vector3(MathF.Sin((float)Time.Total * 1.3f) * 0.95f, 1.1f, 0);
        _queryBody.SetPose(_querySphere.Transform.Position, Quaternion.Identity);
        _capsule.SetKinematicTarget(CollidersOrigin + new Vector3(2.6f, 1.25f, 0),
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, _elapsed * 0.65f));
        if (_throwRequested)
        {
            _throwRequested = false;
            _physics.Throw(Scene.MainCamera, 0.6f);
        }
        _physics.Step(deltaSeconds);
        foreach (var (body, visual) in _moving)
        {
            body.GetInterpolatedPose(_world.Alpha, out var position, out var rotation);
            visual.Transform.Position = position;
            visual.Transform.Rotation = body == _capsule ? rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.2f) : rotation;
        }

        var selected = _tool.Selected;
        var before = selected is null ? default : (selected.Shape, selected.Offset, selected.OffsetRotation);
        _tool.Update(App, _world);
        if (selected is not null && before != (selected.Shape, selected.Offset, selected.OffsetRotation)) _liveEdits++;
        DrawOutlines();
        DrawInspector();
        DrawQueries();
        DrawLabels();
        DrawHint("F  throw sphere    Left click  select / drag collider    4 / 5 / 6  move / resize / rotate    1 / 2 / 3  motor -2 / 0 / +2 rad/s    L  add 7 kg\n" +
            "Q  sphere cast    E  overlap    Mouse  inspect surface    Arrows  move the CPU character    Space  jump    C  continuous collision    P  plane lock    N  drop a crate    X  despawn\n" +
            "Z  reverse the belt    V  fan    B  explosion in the tray    U  surface walk, there  I  drop    H  shoot    O  freeze the water    Y  cable yard, there  G  winch    J  cut    K  compound yard, there  T  tub bottom    M  shapes\n" +
            "R  breaking yard, there  7  throw a ball    8  explosion    9  shatter the crate    0  repair    Enter  training ground" + (_knockdown.IsOpen ? ", there  7  throw    8  punch    9  fall, get up    0  bodies" : "") + "    Comma  rewind yard    Period  bowling lane");
    }

    private void DrawOutlines()
    {
        foreach (var (body, _) in _moving)
            foreach (var collider in body.Colliders)
            {
                _lines.Clear();
                PhysicsDebugDraw.AddCollider(collider, _lines);
                var tint = collider == _tool.Selected ? new Vector4(1, 0.88f, 0.33f, 1) : new(0.15f, 0.83f, 0.98f, 1);
                foreach (var line in _lines) DebugDraw.Line(line.From, line.To, tint);
            }
        _lines.Clear();
        foreach (var joint in _world.Joints) PhysicsDebugDraw.AddJoint(joint, _lines);
        foreach (var line in _lines) DebugDraw.Line(line.From, line.To, new(1, 0.56f, 0.15f, 1));
    }

    private void DrawInspector()
    {
        // Reproducible runs show the inspector only when an input script can click.
        if (_surfaces.IsOpen || _cables.IsOpen || _compounds.IsOpen || _rewind.IsOpen || _session.IsOpen || _tool.SelectedBody is not { } selected || (Options.Deterministic && Options.InputScript is null)) return;
        ImGui.SetNextWindowPos(new(MathF.Max(12, App.Canvas.Size.X - 360), 12), ImGuiCond.FirstUseEver);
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

    private void DrawQueries()
    {
        var filter = new QueryFilter { LayerMask = PhysicsLayers.Bit(0) };
        if (_sweep)
        {
            _sweep = false;
            const float sweepSeconds = 1.4f;
            var start = Scene.MainCamera.Position + Scene.MainCamera.Forward;
            var direction = Scene.MainCamera.Forward;
            var hit = _world.SphereCast(start, 0.42f, direction, 30, out var sweep, filter);
            var end = start + direction * (hit ? sweep.Distance : 30);
            DebugDraw.Sphere(end, 0.42f, new(1, 0.65f, 0.1f, 1), sweepSeconds);
            DebugDraw.Line(start, end, new(1, 0.65f, 0.1f, 1), sweepSeconds);
        }

        if (_cables.IsOpen || _compounds.IsOpen || _rewind.IsOpen || _session.IsOpen || !TryPointerRay(out var ray)) return;
        if (Scene.Raycast(ray, out var hitResult, precision: RaycastPrecision.Triangles))
        {
            DebugDraw.Point(hitResult.Point, 0.21f, new(1, 0.92f, 0.3f, 1));
            DebugDraw.Line(hitResult.Point, hitResult.Point + hitResult.Normal * 0.65f, new(0.2f, 1, 0.7f, 1));
            var label = FormattableString.Invariant($"{hitResult.Node.Name}   UV {hitResult.TexCoord.X:F2}, {hitResult.TexCoord.Y:F2}");
            if (_overlap)
            {
                _world.OverlapSphere(hitResult.Point, 1.1f, _overlaps, filter);
                _lines.Clear();
                foreach (var body in _overlaps) PhysicsDebugDraw.AddBody(body, _lines);
                var highlight = new Vector4(0.25f, 1, 0.55f, 1);
                DebugDraw.Sphere(hitResult.Point, 1.1f, highlight);
                foreach (var line in _lines) DebugDraw.Line(line.From, line.To, highlight);
                label += $"   {_overlaps.Count} overlapping";
            }
            DrawWorldLabel(label, hitResult.Point + Vector3.UnitY * 0.5f);
        }

        // The web player's CPU queries see only nodes with an authored body: the ground and the web station.
        if (_webQueries.Raycast(ray, 40) is { } webHit && webHit.Node != _ground)
        {
            DebugDraw.Sphere(webHit.Point, 0.45f, new(0.3f, 1, 0.6f, 1));
            var count = _webQueries.OverlapSphere(webHit.Point, 0.45f).Count;
            DrawWorldLabel($"CPU query: {webHit.Node.Name}, {count} overlap", webHit.Point - Vector3.UnitY * 0.4f);
        }
    }

    private void DrawLabels()
    {
        var o = JointsOrigin;
        DrawWorldLabel("RIGID BODIES", PileOrigin + new Vector3(0, 0.2f, 1.6f));
        DrawWorldLabel("COLLIDER EDITING", CollidersOrigin + new Vector3(0, 0.2f, 1.6f));
        DrawWorldLabel("SCENE AND PHYSX QUERIES", QueriesOrigin + new Vector3(0, 0.2f, 1.9f));
        DrawWorldLabel($"WEB CPU QUERIES  {(_webCharacter.Grounded ? "grounded" : "in air")}", WebOrigin + new Vector3(0, 0.2f, 1.9f));
        DrawBodySettingsLabels();
        DrawSpawnerLabel();
        DrawSurfaceLabels();
        DrawCableLabels();
        DrawCompoundLabels();
        DrawBreakingLabels();
        DrawRagdollLabels();
        DrawRewindLabels();
        DrawSessionLabels();
        DrawForceZoneLabels();
        DrawWorldLabel("Hinge", o + new Vector3(-5, 3.12f, 1.6f));
        DrawWorldLabel("Spherical rope", o + new Vector3(-1.85f, 3.57f, 1.55f));
        DrawWorldLabel("Motor", o + new Vector3(1.4f, 2.62f, 1.65f));
        DrawWorldLabel("Prismatic", o + new Vector3(4.5f, 1.43f, 1.65f));
        DrawWorldLabel("Distance spring", o + new Vector3(-4.9f, 3.52f, -3.3f));
        DrawWorldLabel("D6 door", o + new Vector3(-2.2f, 2.65f, -3.2f));
        DrawWorldLabel(_breakable.IsBroken ? "Joint snapped" : $"Fixed joint  {_load.Mass:F0} kg", o + new Vector3(1.35f, 2.99f, -3.1f));
        DrawWorldLabel($"Pool trigger  {_triggerEntries}", o + new Vector3(4.55f, 1.4f, -3.15f));
    }

    public override void DrawStats()
    {
        if (ImGui.CollapsingHeader("Collider editing")) ImGui.Text($"Tool: {_tool.Mode} | Gizmo updates: {_liveEdits}");
        if (ImGui.CollapsingHeader("Web CPU queries")) ImGui.TextUnformatted(_webCharacter.Grounded ? "Grounded" : "In air");
    }

    /// <summary>Walks the web station's character with the CPU queries, as the web player does.</summary>
    private sealed class QueryMovement : Behaviour
    {
        public WebCharacter Controller { get; set; } = null!;

        public override void Update(Time time)
        {
            var keyboard = Input.Keyboards[0];
            float Down(Key key) => keyboard.IsKeyPressed(key) ? 1 : 0;
            var velocity = new Vector3(Down(Key.Right) - Down(Key.Left), 0, Down(Key.Down) - Down(Key.Up));
            Controller.Move(velocity * 2.5f, time.Delta, keyboard.IsKeyPressed(Key.Space));
        }
    }
}
