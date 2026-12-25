using System.Diagnostics;
using System.Numerics;
using Vultured;
using Vultured.Physics;
using Vultured.Physics.Soft;
using ImGuiNET;
using Silk.NET.Input;

/// <summary>
/// One PhysX world with three stations: procedural mannequins that switch between animation and ragdoll, cloth and
/// soft bodies in the wind, and a character course with a lift, a turntable, crates, a low beam and a ramp. C swaps
/// the free camera for a third-person camera on the course's character, T for the camera director's virtual cameras, and
/// H for the yard of a guard.
/// </summary>
internal sealed partial class ActorsScene : DemoScene
{
    private static readonly Vector3 RagdollOrigin = new(0, 0, 4);
    private static readonly Vector3 ClothOrigin = new(-8.5f, 0, -3);
    private static readonly Vector3 CourseOrigin = new(8, 0, -1);

    private sealed record Mannequin(Model Model, Ragdoll Rig, AnimationClip Clip, bool Walk, float Phase)
    {
        public float Time { get; set; }
        public float Travel { get; set; }
    }

    private readonly List<Mannequin> _mannequins = [];
    private readonly Queue<(PhysicsBody Body, Node Node)> _projectiles = [];
    private readonly List<SoftMesh> _softMeshes = [];
    private readonly List<(PhysicsBody Body, Node Node)> _moving = [];
    private readonly ThirdPersonCameraRig _rig = new() { Distance = 5.7f, Pitch = -0.24f, ShoulderOffset = 0.65f };
    private PhysicsWorld? _world;
    private SoftWorld _soft = null!;
    private Material _projectileMaterial = null!;
    private Vultured.Physics.CharacterController _character = null!;
    private PhysicsBody _lift = null!;
    private PhysicsBody _turntable = null!;
    private Node _avatar = null!;
    private float _impactThreshold = 10;
    private float _recoverySeconds = 1.15f;
    private int _impacts;
    private bool _wind = true;
    private bool _play;
    private bool _jumpHeld;
    private bool _drag;
    private Vector2 _mouse;

    public override string Name => "actors";
    public override string Description =>
        "Ragdoll mannequins with powered joints and get-up, cloth and soft bodies in the wind, a character course with a third-person camera, virtual cameras that blend and shake, and a guard with a behaviour tree and a beacon with a state machine.";
    public override bool FreeCamera => !_play && !_cameras.Active;

    protected override void OnLoad()
    {
        Overview();
        SetSun(direction: new Vector3(.55f, -1, -.65f));
        AddGround(new(.30f, .36f, .42f, 1), checkered: false).Transform.Scale = new(2, 1, 2);
        BuildCameraStation();
        BuildGuardStation();
        if (!PhysicsWorld.IsNativeAvailable) return;
        _world = Own(new PhysicsWorld());
        _soft = Own(new SoftWorld(_world, new SoftWorldOptions { Substeps = 7 }));
        _world.CreateStatic(new ColliderShape.Box(new(40, 1, 40)), new(0, -.5f, 0));
        BuildRagdolls();
        BuildCloth();
        BuildCourse();
    }

    private void Overview() => PlaceCamera(new(0, 8, 13.5f), new(0, 1, -2.2f));

    private void BuildRagdolls()
    {
        var o = RagdollOrigin;
        var mat = _world!.CreateMaterial(.8f, .65f, .05f);
        _projectileMaterial = Paint(new(.95f, .30f, .065f, 1), metallic: .45f, roughness: .28f);
        var lane = Paint(new(.38f, .55f, .60f, 1), roughness: .8f);
        var mark = Paint(new(.78f, .53f, .17f, 1), roughness: .55f);
        Add("Front line", Shared.Cube, lane, o + new Vector3(0, .003f, 1.30f), new(6.6f, .006f, .035f));
        Add("Back line", Shared.Cube, lane, o + new Vector3(0, .003f, -1.75f), new(6.6f, .006f, .035f));
        for (var i = 0; i < 7; i++)
            Add("Center line", Shared.Cube, mark, o + new Vector3(0, .003f, -1.5f + .43f * i), new(.035f, .006f, .17f));
        AddMannequin(new(-1.95f, .018f, -.24f), -.28f, new(.095f, .57f, .60f, 1), true, .13f);
        AddMannequin(new(0, .018f, .10f), .03f, new(.82f, .31f, .075f, 1), false, .65f);
        AddMannequin(new(1.95f, .018f, -.28f), .29f, new(.27f, .46f, .84f, 1), true, .82f);

        void AddMannequin(Vector3 position, float yaw, Vector4 color, bool walk, float phase)
        {
            var data = RagdollHumanoid.Create(color);
            var model = Own(Model.Create(Device, Renderer, data));
            Scene.Root.Add(model.Root);
            model.Root.Transform.Position = o + position;
            model.Root.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
            var rig = Own(RagdollBuilder.Build(_world, model.GetSkinPose(0), RagdollHumanoid.Description,
                model.Root.WorldMatrix, mat));
            rig.ImpactThreshold = _impactThreshold;
            rig.AcceptImpactFrom = body => _projectiles.Any(projectile => projectile.Body == body);
            rig.ImpactTriggered += hit =>
            {
                _impacts++;
                Log.Info($"Ragdoll impact: {hit.ImpulseOnA.Length():F1} N·s.");
            };
            _mannequins.Add(new(model, rig, data.Animations[walk ? 1 : 0], walk, phase));
        }
    }

    private void BuildCloth()
    {
        var o = ClothOrigin;
        var dark = Paint(new(0.10f, 0.15f, 0.2f, 1), 0.5f, 0.44f);
        var pole = Own(Mesh.Create(Device, MeshData.Cylinder(radius: 0.065f, height: 4.0f)));
        Add("Flagpole", pole, dark, o + new Vector3(-3.9f, 2, -0.75f));
        Add("Flagpole base", Shared.Cube, dark, o + new Vector3(-3.9f, 0.15f, -0.75f), new(0.66f, 0.3f, 0.66f));
        var flag = Cloth.Create(new ClothOptions
        {
            Center = o + new Vector3(-2.7f, 3.15f, -0.75f), Width = 2.4f, Length = 1.25f, Columns = 19, Rows = 12,
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2),
        });
        for (var row = 0; row < flag.Rows; row++) flag.Pin(flag.ParticleAt(0, row));
        Display("Wind flag", flag, Paint(new(0.93f, 0.28f, 0.12f, 1), roughness: 0.86f));

        var globe = o + new Vector3(-0.1f, 1.1f, 0.55f);
        _world!.CreateStatic(new ColliderShape.Sphere(1.1f), globe);
        Add("Drape sphere", Shared.Sphere, dark, globe, new(2.2f));
        var drape = Cloth.Create(new ClothOptions
        {
            Center = globe + new Vector3(0, 1.40f, 0), Width = 3.2f, Length = 3.0f, Columns = 23, Rows = 23,
            Drag = 0.035f, Lift = 0,
        });
        // Hold the center against the crown so the wind moves the folds without blowing the cloth off the display.
        drape.Pin(drape.ParticleAt(11, 11), globe + new Vector3(0, 1.12f, 0));
        drape.Pin(drape.ParticleAt(10, 11), globe + new Vector3(-0.15f, 1.11f, 0));
        drape.Pin(drape.ParticleAt(12, 11), globe + new Vector3(0.15f, 1.11f, 0));
        Display("Blue drape", drape, Paint(new(0.12f, 0.54f, 0.9f, 1), roughness: 0.74f));

        var stand = Paint(new(0.46f, 0.42f, 0.38f, 1), roughness: 0.78f);
        for (var i = 0; i < 2; i++)
        {
            var position = o + new Vector3(2.6f + i * 1.8f, 0.37f + i * 0.22f, -0.2f - i * 2f);
            var size = new Vector3(1.7f, position.Y * 2, 1.65f);
            _world.CreateStatic(new ColliderShape.Box(size), position);
            Add("Jelly platform", Shared.Cube, stand, position, size);
            var cube = SoftBody.Create(TetMesh.Box(new(1.06f), cells: 3), new SoftBodyOptions
            {
                Position = position + new Vector3(0, 2.6f, 0),
                Rotation = Quaternion.CreateFromYawPitchRoll(i * 0.5f, 0.15f, 0.1f),
                EdgeCompliance = i == 0 ? 8e-6f : 2e-5f,
                VolumeCompliance = 1e-8f,
            });
            Display("Jelly", cube, Paint(i == 0 ? new(0.28f, 0.83f, 0.4f, 1) : new(0.74f, 0.33f, 0.85f, 1), roughness: 0.24f));
        }
    }

    private void Display(string name, SoftObject body, Material material)
    {
        _soft.Add(body);
        var mesh = Own(new SoftMesh(Device, body));
        _softMeshes.Add(mesh);
        Add(name, mesh.Mesh, material, Vector3.Zero);
    }

    private void BuildCourse()
    {
        var o = CourseOrigin;
        var teal = Paint(new(0.07f, 0.56f, 0.58f, 1), 0.25f);
        var yellow = Paint(new(0.94f, 0.63f, 0.1f, 1), 0.18f);
        var concrete = Paint(new(0.37f, 0.43f, 0.49f, 1), roughness: 0.82f);

        _lift = MovingBox("Lift", o + new Vector3(-2.8f, 0.16f, -1.6f), new(2.1f, 0.32f, 2.0f), teal, kinematic: true);
        _turntable = MovingBox("Turntable", o + new Vector3(2.8f, 0.15f, -4.1f), new(2.6f, 0.28f, 2.3f), teal, kinematic: true);
        MovingBox("Light crate", o + new Vector3(1.2f, 0.48f, 0), new(0.9f), yellow, density: 35);
        MovingBox("Heavy crate", o + new Vector3(2.8f, 0.53f, -0.6f), new(1), concrete, density: 400);

        StaticBox("Low beam", o + new Vector3(0.25f, 1.35f, -3.4f), new(2.3f, 0.36f, 0.9f), yellow);
        StaticBox("Left post", o + new Vector3(-0.88f, 0.64f, -3.4f), new(0.22f, 1.28f, 0.85f), concrete);
        StaticBox("Right post", o + new Vector3(1.38f, 0.64f, -3.4f), new(0.22f, 1.28f, 0.85f), concrete);
        StaticBox("Ramp", o + new Vector3(-2.8f, 0.46f, -5.3f), new(2.0f, 0.24f, 3.4f), concrete,
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.31f));
        StaticBox("Landing", o + new Vector3(-2.8f, 0.49f, -7.7f), new(2.4f, 1.0f, 1.7f), concrete);

        _character = _world!.CreateCharacter(new CharacterOptions { CrouchingHeight = 1.0f, StepOffset = 0.35f }, o + new Vector3(0, 0.05f, 3.8f));
        var capsule = Own(Mesh.Create(Device, MeshData.Capsule(radius: 0.35f, height: 1.8f)));
        _avatar = Add("Player", capsule, Paint(new(0.15f, 0.65f, 0.96f, 1), 0.28f, 0.32f), _character.FootPosition + Vector3.UnitY * 0.9f);
    }

    private PhysicsBody MovingBox(string name, Vector3 position, Vector3 size, Material material, bool kinematic = false, float density = 500)
    {
        var shape = new ColliderShape.Box(size);
        var body = kinematic ? _world!.CreateKinematic(shape, position) : _world!.CreateDynamic(shape, position, density: density);
        _moving.Add((body, Add(name, Shared.Cube, material, position, size)));
        return body;
    }

    private void StaticBox(string name, Vector3 position, Vector3 size, Material material, Quaternion? rotation = null)
    {
        var visual = Add(name, Shared.Cube, material, position, size);
        visual.Transform.Rotation = rotation ?? Quaternion.Identity;
        _world!.CreateStatic(new ColliderShape.Box(size), position, rotation);
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.H)
        {
            ShowYard();
            return;
        }
        if (_guard.Active) return;
        if (key == Key.T)
        {
            _play = false;
            _cameras.Active = !_cameras.Active;
            if (!_cameras.Active) Overview();
            return;
        }
        if (_world is null) return;
        switch (key)
        {
            case Key.C:
                _cameras.Active = false;
                _play = !_play;
                if (_play) _rig.Update(Scene.MainCamera, CameraTarget(), 0, _world);
                else Overview();
                break;
            case Key.F: Throw(); break;
            case Key.R when _mannequins.All(mannequin => mannequin.Rig.Mode == RagdollMode.Ragdoll): Recover(); break;
            case Key.R:
                foreach (var mannequin in _mannequins) mannequin.Rig.EnterRagdoll();
                Log.Info("Actors scene: all rigs released.");
                break;
            case Key.G: Recover(); break;
            case Key.P:
                foreach (var mannequin in _mannequins) mannequin.Rig.EnterPowered();
                Log.Info("Actors scene: D6 drives enabled.");
                break;
            case Key.V: _wind = !_wind; break;
        }
    }

    private void Recover()
    {
        var count = 0;
        foreach (var mannequin in _mannequins)
        {
            if (mannequin.Rig.Mode is RagdollMode.Animated or RagdollMode.Recovering) continue;
            mannequin.Rig.BeginRecovery(_recoverySeconds);
            var root = mannequin.Model.Root.Transform;
            var pelvis = mannequin.Rig.RootBody.Position;
            root.Position = new(pelvis.X, .018f, pelvis.Z);
            count++;
        }
        if (count > 0) Log.Info($"Actors scene: recovering {count} rig(s).");
    }

    private void Throw()
    {
        const float radius = .14f;
        const int maxProjectiles = 16;
        if (_projectiles.Count >= maxProjectiles)
        {
            var oldest = _projectiles.Dequeue();
            oldest.Body.Destroy();
            Scene.Root.Remove(oldest.Node);
        }
        var camera = Scene.MainCamera;
        var start = camera.Position + camera.Forward * .6f;
        var body = _world!.CreateDynamic(new ColliderShape.Sphere(radius), start);
        body.Mass = 1.4f;
        body.LinearVelocity = camera.Forward * 16;
        var node = Add("Impact sphere", Shared.Sphere, _projectileMaterial, start, new Vector3(radius * 2));
        _projectiles.Enqueue((body, node));
    }

    private Vector3 CameraTarget() => _character.FootPosition + Vector3.UnitY * (_character.Height * 0.73f);

    public override void Update(float deltaSeconds)
    {
        if (_guard.Active) UpdateGuardStation();
        else if (_cameras.Active)
        {
            _runtime.Update(Time);
            DrawHint($"T  back to the overview    B  next camera ({_cameras.Shot})    N  blast");
            DrawWorldLabel("CAMERA DIRECTOR", CameraOrigin + new Vector3(0, 2.6f, 0));
        }
        else DrawHint("C  " + (_play ? "free camera" : "play the character") +
            "    F  throw sphere    R  toggle ragdoll    G  get up    P  powered joints    V  wind " + (_wind ? "off" : "on") + "    T  camera director    H  guard\n" +
            (_play
                ? "WASD / left stick  move    Space / A  jump    Shift / L3  run    Ctrl / B  crouch    RMB / right stick  look"
                : "WASD + mouse  fly"));
        if (_world is null)
        {
            DrawWorldLabel("PhysX runtime unavailable", new(0, 1.55f, 0));
            return;
        }

        var t = (float)Time.Total;
        _lift.SetKinematicTarget(CourseOrigin + new Vector3(-2.8f, 0.18f + 0.75f * (1 - MathF.Cos(t * 1.35f)), -1.6f), Quaternion.Identity);
        _turntable.SetKinematicTarget(CourseOrigin + new Vector3(2.8f, 0.15f, -4.1f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, t * 0.8f));
        _soft.Wind = _wind ? new(7.5f, 0.4f * MathF.Sin(t * 2.1f), 2f * MathF.Cos(t * 2.6f)) : Vector3.Zero;
        var start = Stopwatch.GetTimestamp();
        AnimateMannequins(deltaSeconds);
        _world.Advance(deltaSeconds);
        foreach (var mannequin in _mannequins) mannequin.Rig.UpdateSkin();
        Renderer.Timings.Lap("Ragdoll update and physics", start);
        foreach (var mesh in _softMeshes) mesh.Update(_soft.Alpha);
        foreach (var (body, node) in _projectiles.Concat(_moving))
        {
            body.GetInterpolatedPose(_world.Alpha, out var position, out var rotation);
            node.Transform.Position = position;
            node.Transform.Rotation = rotation;
        }
        MoveCharacter(deltaSeconds);

        foreach (var mannequin in _mannequins)
        {
            var rig = mannequin.Rig;
            var root = rig.Mode == RagdollMode.Animated ? mannequin.Model.Root.WorldMatrix.Translation : rig.RootBody.Position;
            root.Y = MathF.Max(1.05f, root.Y) + 1.12f;
            DrawWorldLabel(rig.Mode == RagdollMode.Animated ? mannequin.Clip.Name : rig.Mode.ToString(), root);
        }
        DrawWorldLabel("RAGDOLLS", RagdollOrigin + new Vector3(0, 0.2f, 1.9f));
        DrawWorldLabel("CLOTH AND SOFT BODIES", ClothOrigin + new Vector3(0, 0.2f, 1.9f));
        DrawWorldLabel("CHARACTER COURSE", CourseOrigin + new Vector3(0, 0.2f, 4.9f));
    }

    private void AnimateMannequins(float deltaSeconds)
    {
        foreach (var mannequin in _mannequins)
        {
            mannequin.Time += deltaSeconds;
            var root = mannequin.Model.Root;
            if (mannequin.Walk && mannequin.Rig.Mode is RagdollMode.Animated or RagdollMode.Powered)
            {
                var oldTravel = MathF.Sin(mannequin.Travel + mannequin.Phase);
                mannequin.Travel += deltaSeconds * 1.3f;
                var travel = MathF.Sin(mannequin.Travel + mannequin.Phase);
                root.Transform.Position += new Vector3(0, 0, (travel - oldTravel) * .54f);
                var yaw = mannequin.Phase < .5f ? -.28f : .29f;
                root.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
            }
            mannequin.Rig.SetAnimation(mannequin.Clip, mannequin.Time + mannequin.Phase, root.WorldMatrix, deltaSeconds);
        }
    }

    /// <summary>Reads the player's input only while C has the camera on the character; otherwise the fly camera owns WASD.</summary>
    private void MoveCharacter(float dt)
    {
        var live = _play && !Options.Deterministic;
        var keyboard = !live || App.Ui.WantsKeyboard || App.Gui.WantsKeyboard ? null : App.Input.Keyboards.FirstOrDefault();
        var gamepad = !live || App.Ui.WantsGamepad ? null : GamepadActions.FirstConnected(App.Input);
        var action = gamepad is null ? default : GamepadActions.Read(gamepad);
        bool KeyHeld(Key key) => keyboard?.IsKeyPressed(key) == true;
        bool PadHeld(ButtonName name) => gamepad?.Buttons.Any(b => b.Name == name && b.Pressed) == true;
        var move = action.Move + new Vector2((KeyHeld(Key.D) ? 1 : 0) - (KeyHeld(Key.A) ? 1 : 0),
            (KeyHeld(Key.W) ? 1 : 0) - (KeyHeld(Key.S) ? 1 : 0));
        if (move.LengthSquared() > 1) move = Vector2.Normalize(move);
        var jump = KeyHeld(Key.Space) || PadHeld(ButtonName.A);
        if (jump && !_jumpHeld) _character.Jump();
        _jumpHeld = jump;
        if (KeyHeld(Key.ControlLeft) || PadHeld(ButtonName.B)) _character.Crouch();
        else if (_character.IsCrouching) _character.TryStand();

        var look = action.Look * dt * 2.5f;
        if (live && App.Input.Mice.FirstOrDefault() is { } mouse)
        {
            var drag = mouse.IsButtonPressed(MouseButton.Right) && !App.Ui.WantsMouse && !App.Gui.WantsPointer;
            if (drag && _drag) look += (mouse.Position - _mouse) * new Vector2(0.004f, -0.004f);
            _drag = drag;
            _mouse = mouse.Position;
        }
        _rig.Yaw += look.X;
        _rig.Pitch = Math.Clamp(_rig.Pitch + look.Y, -1.2f, 0.72f);
        var forward = new Vector3(MathF.Sin(_rig.Yaw), 0, -MathF.Cos(_rig.Yaw));
        var right = Vector3.Cross(forward, Vector3.UnitY);
        var speed = _character.IsCrouching ? 2f : KeyHeld(Key.ShiftLeft) || action.Fast ? 6.3f : 3.7f;
        _character.Move((forward * move.Y + right * move.X) * speed, dt);

        var feet = _character.FootPosition;
        _avatar.Transform.Position = feet + Vector3.UnitY * (_character.Height / 2);
        _avatar.Transform.Scale = new Vector3(1, _character.Height / 1.8f, 1);
        if (_play) _rig.Update(Scene.MainCamera, CameraTarget(), dt, _world);
    }

    public override void DrawStats()
    {
        if (_world is null || !ImGui.CollapsingHeader("Ragdoll")) return;
        ImGui.Text($"{_mannequins.Sum(mannequin => mannequin.Rig.Bodies.Count)} bones, " +
            $"{_mannequins.Sum(mannequin => mannequin.Rig.Joints.Count)} joints, {_impacts} impact releases");
        if (ImGui.SliderFloat("Impact (N·s)", ref _impactThreshold, 1, 30))
            foreach (var mannequin in _mannequins) mannequin.Rig.ImpactThreshold = _impactThreshold;
        ImGui.SliderFloat("Get-up time (s)", ref _recoverySeconds, .15f, 3f);
    }
}
