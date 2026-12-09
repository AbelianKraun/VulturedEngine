using System.Numerics;
using Vultured;
using Vultured.Physics;
using Vultured.Splines;
using ImGuiNET;
using Silk.NET.Input;

/// <summary>
/// A test track for <see cref="Vehicle"/> with two stations beside the start. The track has a ramp, bumps, a banked
/// turn, grass and ice, two parked cars (one per backend when PhysX Vehicle2 is built) and boxes to push; the player
/// car has a chase camera, engine sound, skid marks and a HUD. The spline station extrudes a road with deformed
/// guardrails and drives a car along it; the trails station shows ribbons on a sword, two comets, a car and a projectile.
/// </summary>
internal sealed partial class VehiclesScene : DemoScene
{
    private static readonly Vector3 Start = new(0, 0.05f, 34);
    private static readonly Vector3 SplineOrigin = new(-15, 0, 40);
    private static readonly Vector3 TrailsOrigin = new(15, 0, 42);

    private static readonly Vector3[] Route =
    [
        new(-6.0f, 0.6f, 3.2f), new(-6.5f, 0.9f, -1.6f), new(-3.2f, 1.15f, -4.7f),
        new(1.0f, 0.75f, -3.1f), new(5.4f, 0.65f, -4.2f), new(6.6f, 0.65f, 0.2f),
        new(3.2f, 0.80f, 4.0f), new(-0.2f, 0.55f, 2.4f),
    ];

    private readonly VehicleCameraRig _camera = new();
    private readonly List<(PhysicsBody Body, Node Node)> _bodies = [];
    private readonly List<(Vehicle Car, Node Node, VehicleVisual Visual)> _cars = [];
    private readonly TrailEmitter _splineTrail = new() { Width = 0.24f, MaxAge = 1.8f, MinDistance = 0.10f, MaxLength = 6f };
    private PhysicsWorld _world = null!;
    private TyreSurfaceTable _surfaces = null!;
    private SkidMarks _skids = null!;
    private VehicleEngineSound _sound = null!;
    private VehicleControlsLatch _latch;
    private Vehicle _player = null!;
    private PhysicsBody? _roadBody;
    private Spline _spline = null!;
    private SplineFollower _splineFollower = null!;
    private Material _ballMaterial = null!;
    private Node _road = null!;
    private Node _leftRail = null!;
    private Node _rightRail = null!;
    private float _fieldOfView;
    private int _frame;
    private bool _chase;
    private bool _ride;

    public override string Name => "vehicles";
    public override string Description =>
        "Vehicle track with ramp, bumps, banked turn, grass, ice, parked cars and crates, an extruded spline road, and trail ribbons.";
    public override bool FreeCamera => !_chase && !_ride;

    protected override void OnLoad()
    {
        _world = Own(new PhysicsWorld());
        _fieldOfView = Scene.MainCamera.FieldOfView;
        Scene.MainCamera.Far = 400;
        Overview();
        BuildTrack();
        BuildSplineStation();
        BuildTrailsStation();
        _world.Advance(0);
    }

    private void Overview()
    {
        Scene.MainCamera.FieldOfView = _fieldOfView;
        PlaceCamera(new(0, 17, 63), new(0, 0.5f, 38));
    }

    private void BuildTrack()
    {
        var grassMaterial = _world.CreateMaterial(0.5f, 0.45f, 0.05f);
        var iceMaterial = _world.CreateMaterial(0.06f, 0.04f, 0.05f);
        _surfaces = new TyreSurfaceTable();
        _surfaces.Set(grassMaterial, TyreSurface.Grass);
        _surfaces.Set(iceMaterial, TyreSurface.Ice);

        Add("Asphalt", Own(Mesh.Create(Device, MeshData.Plane(180, 45))),
            Paint(new(0.2f, 0.21f, 0.23f, 1), roughness: 0.85f, albedo: Shared.Checker), Vector3.Zero);
        _world.CreateStatic(new ColliderShape.Box(new(180, 2, 180)), new(0, -1, 0));

        Patch("Grass", new(-14, 0, 10), new(14, 30), new(0.16f, 0.42f, 0.12f, 1), grassMaterial, 0.95f);
        Patch("Ice", new(30, 0, 0), new(9, 26), new(0.72f, 0.86f, 0.95f, 1), iceMaterial, 0.08f);

        var concrete = Paint(new(0.55f, 0.56f, 0.58f, 1), roughness: 0.8f);
        var stripes = Paint(new(0.9f, 0.68f, 0.1f, 1), roughness: 0.6f);
        // Ramp: a 10° slab rising towards -Z, its low edge flush with the ground.
        var pitch = float.DegreesToRadians(10);
        var rampSize = new Vector3(5, 0.4f, 9);
        StaticBox("Ramp", new(0, MathF.Sin(pitch) * rampSize.Z / 2 - 0.2f / MathF.Cos(pitch), 8), rampSize,
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch), stripes);
        // Bumps: half-buried capsules across the lane.
        var capsule = Own(Mesh.Create(Device, MeshData.Capsule(0.3f, 6f)));
        for (var i = 0; i < 4; i++)
        {
            var position = new Vector3(0, -0.12f, -10 - i * 2.2f);
            var across = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
            _world.CreateStatic(new ColliderShape.Capsule(0.3f, 6f), position, across);
            Add($"Bump {i}", capsule, concrete, position).Transform.Rotation = across;
        }
        BankedTurn(new(15, 0, -32), 15, concrete);

        // Parked cars, handbrake on: one per backend when Vehicle2 is available.
        var parkedBackend = Vehicle.IsPhysXBackendAvailable ? VehicleBackend.PhysX : VehicleBackend.Raycast;
        AddCar(new(9, 0.05f, 30), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f), new(0.1f, 0.35f, 0.8f, 1), VehicleBackend.Raycast).Handbrake = 1;
        AddCar(new(13.5f, 0.05f, 25), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f), new(0.95f, 0.75f, 0.1f, 1), parkedBackend).Handbrake = 1;
        _player = AddCar(Start, Quaternion.Identity, new(0.78f, 0.06f, 0.05f, 1), VehicleBackend.Raycast);

        var crate = Paint(new(0.75f, 0.5f, 0.25f, 1), roughness: 0.7f);
        for (var row = 0; row < 3; row++)
        for (var column = 0; column < 3 - row; column++)
        {
            var position = new Vector3(-6 + column * 1.05f + row * 0.52f, 0.5f + row * 1.0f, -2);
            var body = _world.CreateDynamic(new ColliderShape.Box(Vector3.One), position, density: 90);
            _bodies.Add((body, Add("Crate", Shared.Cube, crate, position)));
        }

        _skids = Own(new SkidMarks(Device));
        Add("Skid marks", _skids.Mesh, Paint(new(0.02f, 0.02f, 0.02f, 1), roughness: 1), Vector3.Zero);
        _sound = Own(new VehicleEngineSound(App.Audio));
    }

    private Vehicle AddCar(Vector3 position, Quaternion rotation, Vector4 color, VehicleBackend backend)
    {
        var car = Own(new Vehicle(_world, VehicleDescription.Sedan(), position, rotation, backend) { Surfaces = _surfaces });
        var node = Scene.Root.Add(new Node($"Car ({backend})"));
        node.Transform.Position = position;
        node.Transform.Rotation = rotation;
        var visual = Own(new VehicleVisual(Device, Renderer, car, node, color));
        _cars.Add((car, node, visual));
        return car;
    }

    /// <summary>Replaces the player car by one on the other backend, at the same pose and speed.</summary>
    private void SwitchBackend()
    {
        if (!Vehicle.IsPhysXBackendAvailable) return;
        var index = _cars.FindIndex(entry => entry.Car == _player);
        var (old, node, visual) = _cars[index];
        var backend = old.Backend == VehicleBackend.Raycast ? VehicleBackend.PhysX : VehicleBackend.Raycast;
        var car = Own(new Vehicle(_world, old.Description, old.Body.Position, old.Body.Rotation, backend) { Surfaces = _surfaces });
        car.Body.LinearVelocity = old.Body.LinearVelocity;
        car.Body.AngularVelocity = old.Body.AngularVelocity;
        var color = visual.Paint.BaseColor;
        Device.WaitIdle();
        visual.Dispose();
        old.Dispose();
        _cars[index] = (car, node, Own(new VehicleVisual(Device, Renderer, car, node, color)));
        _player = car;
    }

    private void Patch(string name, Vector3 centre, Vector2 size, Vector4 color, PhysicsMaterial material, float roughness)
    {
        // A slab 1 cm above the asphalt, so the wheel casts meet it first and it does not z-fight.
        var box = new Vector3(size.X, 0.1f, size.Y);
        var position = centre + new Vector3(0, 0.01f - 0.05f, 0);
        _world.CreateStatic(new ColliderShape.Box(box), position, material: material);
        Add(name, Shared.Cube, Paint(color, roughness: roughness), position, box);
    }

    private void StaticBox(string name, Vector3 position, Vector3 size, Quaternion rotation, Material material)
    {
        _world.CreateStatic(new ColliderShape.Box(size), position, rotation);
        Add(name, Shared.Cube, material, position, size).Transform.Rotation = rotation;
    }

    /// <summary>A half circle of slabs around <paramref name="centre"/> (north side), banked inwards up to 20° in the middle.</summary>
    private void BankedTurn(Vector3 centre, float radius, Material material)
    {
        const int segments = 20;
        const float width = 8, thickness = 0.4f;
        var length = MathF.PI * radius / segments * 1.12f;
        for (var k = 0; k < segments; k++)
        {
            var angle = MathF.PI * (k + 0.5f) / segments; // From west (π) to east (0) through north (-Z).
            var theta = MathF.PI - angle;
            var position = centre + radius * new Vector3(MathF.Cos(theta), 0, -MathF.Sin(theta));
            var tangent = new Vector3(MathF.Sin(theta), 0, MathF.Cos(theta)); // Direction of travel, clockwise seen from above.
            var ramp = MathF.Min(1, MathF.Min(k + 0.5f, segments - k - 0.5f) / 4);
            var bank = float.DegreesToRadians(20) * ramp * ramp * (3 - 2 * ramp);
            // Yaw so the slab's -Z runs along the tangent, then roll about it so the outer (left) edge rises.
            var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-tangent.X, -tangent.Z));
            var roll = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -bank);
            var rotation = Quaternion.Normalize(yaw * roll);
            var up = Vector3.Transform(Vector3.UnitY, rotation);
            var surfaceHeight = width / 2 * MathF.Sin(bank) + 0.02f;
            StaticBox($"Banked turn {k}", position + Vector3.UnitY * surfaceHeight - up * (thickness / 2), new(width, thickness, length), rotation, material);
        }
    }

    private void BuildSplineStation()
    {
        // A lawn 1 cm thick over the asphalt marks the station; the road's own collider carries the dropped balls.
        Add("Spline lawn", Shared.Cube, Paint(new(0.20f, 0.32f, 0.26f, 1), roughness: 0.9f), SplineOrigin + new Vector3(0, 0.005f, 0), new(16, 0.01f, 12));
        var pavement = Paint(new(0.16f, 0.20f, 0.24f, 1), roughness: 0.93f);
        var metal = Paint(new(0.72f, 0.77f, 0.82f, 1), metallic: 0.48f);
        _road = Scene.Root.Add(new Node("Road", null, pavement));
        _leftRail = Scene.Root.Add(new Node("Left guardrail", null, metal));
        _rightRail = Scene.Root.Add(new Node("Right guardrail", null, metal));

        _spline = Spline.FromPositions(SplineType.CatmullRom, closed: true, [.. Route.Select(point => SplineOrigin + point)]);
        _spline.AutoSmoothHandles();
        var car = Scene.Root.Add(new Node("Spline car"));
        Part(car, "Chassis", Shared.Cube, Paint(new(0.93f, 0.22f, 0.06f, 1), metallic: 0.25f), new(0, 0.24f, 0), new(0.85f, 0.33f, 1.34f));
        Part(car, "Cabin", Shared.Cube, Paint(new(0.11f, 0.26f, 0.35f, 1), metallic: 0.35f), new(0, 0.49f, -0.19f), new(0.67f, 0.25f, 0.65f));
        var tires = Paint(new(0.045f, 0.052f, 0.06f, 1), roughness: 0.9f);
        foreach (var x in new[] { -0.43f, 0.43f })
        foreach (var z in new[] { -0.43f, 0.43f })
            Part(car, "Tire", Shared.Cube, tires, new(x, 0.19f, z), new(0.16f, 0.31f, 0.32f));

        _ballMaterial = Paint(new(0.93f, 0.58f, 0.09f, 1), metallic: 0.25f);
        _splineFollower = new SplineFollower(_spline) { Target = car, Speed = 3.8f };
        RebuildRoad();
    }

    private void RebuildRoad()
    {
        var surface = SplineExtruder.Extrude(_spline, ExtrusionProfile.Road(2.4f, 0.12f, 0.24f, 0.32f),
            new ExtrudeOptions { Spacing = 0.25f });
        _roadBody?.Destroy();
        _roadBody = _world.CreateStaticMesh(surface);
        ReplaceMesh(_road, surface);

        var module = MeshData.Cube();
        for (var i = 0; i < module.Vertices.Count; i++)
        {
            var vertex = module.Vertices[i];
            module.Vertices[i] = vertex with { Position = vertex.Position * new Vector3(0.46f, 0.12f, 0.10f) };
        }
        ReplaceMesh(_leftRail, SplineDeformer.Deform(_spline, module, new DeformOptions { Offset = new(-1.32f, 0.36f) }));
        ReplaceMesh(_rightRail, SplineDeformer.Deform(_spline, module, new DeformOptions { Offset = new(1.32f, 0.36f) }));
        _splineTrail.Clear();
    }

    private void ReplaceMesh(Node node, MeshData data)
    {
        var old = node.MeshRenderer!.Mesh;
        node.MeshRenderer!.Mesh = Mesh.Create(Device, data);
        old?.Dispose();
    }

    protected override void OnUnload()
    {
        _road.MeshRenderer!.Mesh?.Dispose();
        _leftRail.MeshRenderer!.Mesh?.Dispose();
        _rightRail.MeshRenderer!.Mesh?.Dispose();
    }

    public override void KeyDown(Key key)
    {
        switch (key)
        {
            case Key.C:
                _chase = !_chase;
                _ride = false;
                _camera.Reset();
                if (!_chase) Overview();
                break;
            case Key.V:
                _ride = !_ride;
                _chase = false;
                if (!_ride) Overview();
                break;
            case Key.R:
                _player.Reset(Start, Quaternion.Identity);
                _camera.Reset();
                _skids.Clear();
                break;
            case Key.B: SwitchBackend(); break;
            case Key.M: _player.Description.Gearbox.Automatic = !_player.Description.Gearbox.Automatic; break;
            case Key.F:
                var position = _splineFollower.Frame.Position + Vector3.UnitY * 3.8f;
                var ball = _world.CreateDynamic(new ColliderShape.Sphere(0.25f), position);
                _bodies.Add((ball, Add("Dropped ball", Shared.Sphere, _ballMaterial, position, new(0.50f))));
                break;
            case Key.T:
                _spline.Type = _spline.Type switch
                {
                    SplineType.CatmullRom => SplineType.Bezier,
                    SplineType.Bezier => SplineType.Linear,
                    _ => SplineType.CatmullRom,
                };
                _splineFollower.Distance %= _spline.Length;
                RebuildRoad();
                break;
            case Key.P: _trailsPaused = !_trailsPaused; break;
            case Key.U: ToggleTrailUvMode(); break;
        }
    }

    public override void Update(float dt)
    {
        _frame++;
        // The fly camera owns WASD unless C puts the camera behind the car.
        var drive = _chase && !Options.Deterministic;
        var keyboard = !drive || App.Ui.WantsKeyboard || App.Gui.WantsKeyboard ? null : App.Input.Keyboards.FirstOrDefault();
        var gamepad = !drive || App.Ui.WantsGamepad ? null : GamepadActions.FirstConnected(App.Input);
        var controls = VehicleControls.Read(keyboard, gamepad, ref _latch);
        // Reproducible runs (render test) launch the car for one second, so the reference shows it moving.
        if (Options.Deterministic && _frame <= 60) controls = controls with { Drive = 1 };
        controls.ApplyTo(_player);

        _world.Advance(dt);

        foreach (var (car, node, visual) in _cars)
        {
            car.Body.GetInterpolatedPose(_world.Alpha, out var position, out var rotation);
            node.Transform.Position = position;
            node.Transform.Rotation = rotation;
            visual.Update();
        }
        foreach (var (body, node) in _bodies)
        {
            body.GetInterpolatedPose(_world.Alpha, out var position, out var rotation);
            node.Transform.Position = position;
            node.Transform.Rotation = rotation;
        }
        foreach (var (car, _, _) in _cars) _skids.Update(car);
        _sound.Update(_player);
        UpdateSplineStation(dt);
        UpdateTrails(dt);
        if (_chase) _camera.Update(Scene.MainCamera, _player, dt);

        DrawWorldLabel("SPLINE ROAD", SplineOrigin + new Vector3(0, 0.25f, 6.3f));
        DrawHud();
        DrawHint($"C  {(_chase ? "free camera" : "drive the car")}    V  {(_ride ? "free camera" : "ride the spline car")}    " +
            $"F  drop a ball    T  spline: {_spline.Type}    P  {(_trailsPaused ? "resume" : "pause")} trails    U  trail UV: {(_trailTile ? "tile by distance" : "stretch")}\n" +
            (_chase
                ? "WASD / arrows  drive    Space / A  handbrake    Q E / LB RB  gears    M  manual gearbox    B  backend    R  restart"
                : "WASD + mouse  fly    M  manual gearbox    B  backend    R  restart the car"));
    }

    private void UpdateSplineStation(float dt)
    {
        _splineFollower.Update(dt);
        var frame = _splineFollower.Frame;
        if (_ride)
            PlaceCamera(frame.Position + frame.Up * 1.29f - frame.Tangent * 1.9f,
                _spline.GetPositionAtDistance((_splineFollower.Distance + 3.3f) % _spline.Length) + frame.Up * 0.55f);

        _splineTrail.Update(dt, frame.Position + frame.Up * 0.25f - frame.Tangent * 0.68f);
        _splineTrail.Build(Scene.MainCamera.Position);
        for (var i = 2; i < _splineTrail.Vertices.Count; i += 2)
        {
            var previous = (_splineTrail.Vertices[i - 2].Position + _splineTrail.Vertices[i - 1].Position) / 2;
            var current = (_splineTrail.Vertices[i].Position + _splineTrail.Vertices[i + 1].Position) / 2;
            DebugDraw.Line(previous, current, new(1, 0.58f, 0.16f, 1));
        }
    }

    private void DrawHud()
    {
        var canvas = App.Canvas;
        var origin = new Vector2(canvas.Size.X - 300, canvas.Size.Y - 150);
        canvas.DrawRect(origin, new(282, 92), new(0.035f, 0.055f, 0.08f, 0.88f));
        var gear = _player.Gear switch { < 0 => "R", 0 => "N", var g => g.ToString() };
        canvas.DrawText($"{_player.SpeedKmh:F0}", origin + new Vector2(14, 6), 46, Vector4.One);
        canvas.DrawText("km/h", origin + new Vector2(104, 30), 17, new(0.7f, 0.78f, 0.86f, 1));
        canvas.DrawText(gear, origin + new Vector2(232, 6), 46, _player.IsShifting ? new(1, 0.75f, 0.2f, 1) : Vector4.One);
        var engine = _player.Description.Engine;
        var fraction = Math.Clamp(_player.EngineRpm / (engine.RedlineRpm * 1.05f), 0, 1);
        canvas.DrawRect(origin + new Vector2(14, 64), new(254, 12), new(0.15f, 0.18f, 0.22f, 1));
        var hot = _player.EngineRpm > engine.RedlineRpm * 0.92f;
        canvas.DrawRect(origin + new Vector2(14, 64), new(254 * fraction, 12), hot ? new(0.95f, 0.25f, 0.15f, 1) : new(0.3f, 0.75f, 0.95f, 1));
        var surface = _player.WheelStates[^1].Surface?.Name ?? "airborne";
        canvas.DrawText($"{_player.EngineRpm:F0} rpm  {surface}  {_player.Backend}{(_player.Description.Gearbox.Automatic ? "" : "  manual")}",
            origin + new Vector2(14, 78), 13, new(0.7f, 0.78f, 0.86f, 1));
    }

    public override void DrawStats()
    {
        if (!ImGui.CollapsingHeader("Vehicle")) return;
        ImGui.Text($"{_player.Backend}, gear {_player.Gear}, {_player.EngineRpm:F0} rpm, {_player.SpeedKmh:F1} km/h, {_skids.SegmentCount} skid segments");
        for (var i = 0; i < _player.WheelStates.Count; i++)
        {
            var w = _player.WheelStates[i];
            ImGui.Text($"{i}: load {w.Load:F0} N  slip {w.SlipRatio:F2} / {float.RadiansToDegrees(w.SlipAngle):F1}°  {w.AngularVelocity:F1} rad/s  {w.Surface?.Name}");
        }
        var grip = _player.Description.Wheels[0].Tyre.LateralGrip;
        if (ImGui.SliderFloat("Grip", ref grip, 0.2f, 1.6f))
            foreach (var wheel in _player.Description.Wheels) wheel.Tyre.LateralGrip = wheel.Tyre.LongitudinalGrip = grip;
        var torque = _player.Description.Engine.TorqueCurve.Max(point => point.Y);
        if (ImGui.SliderFloat("Peak torque (N·m)", ref torque, 100, 900))
            _player.Description.Engine.TorqueCurve = EngineDescription.ShapedCurve(torque, 4200, _player.Description.Engine.RedlineRpm);
        var layout = (int)_player.Description.Differential.Layout;
        if (ImGui.Combo("Drive", ref layout, "FWD\0RWD\0AWD\0")) _player.Description.Differential.Layout = (DriveLayout)layout;
    }
}
