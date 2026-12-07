using System.Numerics;
using Vultured;
using Vultured.Physics;
using Silk.NET.Input;

internal sealed class CharacterScene : DemoScene
{
    private readonly ThirdPersonCameraRig _rig = new() { Distance = 5.7f, Pitch = -0.24f, ShoulderOffset = 0.65f };
    private readonly List<(PhysicsBody Body, Node Mesh)> _moving = [];
    private PhysicsWorld _world = null!;
    private Vultured.Physics.CharacterController _character = null!;
    private PhysicsBody _lift = null!;
    private PhysicsBody _turntable = null!;
    private Node _avatar = null!;
    private bool _jumpHeld;
    private bool _drag;
    private Vector2 _mouse;

    public override string Name => "character";
    public override string Description => "Percorso con pedana, piattaforma rotante, casse, trave bassa e rampa.";
    public override bool FreeCamera => false;

    protected override void OnLoad()
    {
        _world = Own(new PhysicsWorld());
        AddGround(new(0.34f, 0.40f, 0.46f, 1));
        _world.CreateStatic(new ColliderShape.Box(new(20, 1, 20)), new(0, -0.5f, 0));
        var teal = Paint(new(0.07f, 0.56f, 0.58f, 1), 0.25f);
        var yellow = Paint(new(0.94f, 0.63f, 0.1f, 1), 0.18f);
        var concrete = Paint(new(0.37f, 0.43f, 0.49f, 1), roughness: 0.82f);

        _lift = MovingBox("Lift", new(-2.8f, 0.16f, -1.6f), new(2.1f, 0.32f, 2.0f), teal, kinematic: true);
        _turntable = MovingBox("Turntable", new(2.8f, 0.15f, -4.1f), new(2.6f, 0.28f, 2.3f), teal, kinematic: true);
        MovingBox("Light crate", new(1.2f, 0.48f, 0), new(0.9f), yellow, density: 35);
        MovingBox("Heavy crate", new(2.8f, 0.53f, -0.6f), new(1), concrete, density: 400);

        StaticBox("Low beam", new(0.25f, 1.35f, -3.4f), new(2.3f, 0.36f, 0.9f), yellow);
        StaticBox("Left post", new(-0.88f, 0.64f, -3.4f), new(0.22f, 1.28f, 0.85f), concrete);
        StaticBox("Right post", new(1.38f, 0.64f, -3.4f), new(0.22f, 1.28f, 0.85f), concrete);
        StaticBox("Ramp", new(-2.8f, 0.46f, -5.3f), new(2.0f, 0.24f, 3.4f), concrete,
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.31f));
        StaticBox("Landing", new(-2.8f, 0.49f, -7.7f), new(2.4f, 1.0f, 1.7f), concrete);

        _character = _world.CreateCharacter(new CharacterOptions { CrouchingHeight = 1.0f, StepOffset = 0.35f }, new(0, 0.05f, 3.8f));
        var capsule = Own(Mesh.Create(Device, MeshData.Capsule(radius: 0.35f, height: 1.8f)));
        _avatar = Add("Player", capsule, Paint(new(0.15f, 0.65f, 0.96f, 1), 0.28f, 0.32f), Vector3.Zero);
        _rig.Update(Scene.MainCamera, _character.FootPosition + Vector3.UnitY * 1.25f, 0, _world);
    }

    private PhysicsBody MovingBox(string name, Vector3 position, Vector3 size, Material material, bool kinematic = false, float density = 500)
    {
        var shape = new ColliderShape.Box(size);
        var body = kinematic ? _world.CreateKinematic(shape, position) : _world.CreateDynamic(shape, position, density: density);
        _moving.Add((body, Add(name, Shared.Cube, material, position, size)));
        return body;
    }

    private void StaticBox(string name, Vector3 position, Vector3 size, Material material, Quaternion? rotation = null)
    {
        var visual = Add(name, Shared.Cube, material, position, size);
        visual.Transform.Rotation = rotation ?? Quaternion.Identity;
        _world.CreateStatic(new ColliderShape.Box(size), position, rotation);
    }

    public override void Update(float dt)
    {
        var t = (float)Time.Total;
        _lift.SetKinematicTarget(new(-2.8f, 0.18f + 0.75f * (1 - MathF.Cos(t * 1.35f)), -1.6f), Quaternion.Identity);
        _turntable.SetKinematicTarget(new(2.8f, 0.15f, -4.1f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, t * 0.8f));
        _world.Advance(dt);

        var keyboard = Options.Deterministic || App.Ui.WantsKeyboard || App.Gui.WantsKeyboard ? null : App.Input.Keyboards.FirstOrDefault();
        var gamepad = Options.Deterministic || App.Ui.WantsGamepad ? null : GamepadActions.FirstConnected(App.Input);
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
        if (!Options.Deterministic && App.Input.Mice.FirstOrDefault() is { } mouse)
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

        foreach (var (body, node) in _moving)
        {
            body.GetInterpolatedPose(_world.Alpha, out var position, out var rotation);
            node.Transform.Position = position;
            node.Transform.Rotation = rotation;
        }
        var feet = _character.FootPosition;
        _avatar.Transform.Position = feet + Vector3.UnitY * (_character.Height / 2);
        _avatar.Transform.Scale = new Vector3(1, _character.Height / 1.8f, 1);
        _rig.Update(Scene.MainCamera, feet + Vector3.UnitY * (_character.Height * 0.73f), dt, _world);
        DrawHint("WASD / Stick sx  Muovi    Spazio / A  Salta    Shift / L3  Corri    Ctrl / B  Abbassati    RMB / Stick dx  Guarda");
    }
}
