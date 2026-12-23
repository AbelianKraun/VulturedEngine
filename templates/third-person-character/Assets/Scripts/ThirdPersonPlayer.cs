using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

namespace Scripts;

/// <summary>
/// Moves the node's Character controller relative to an orbiting camera, turns the Model child to where it goes and gives
/// its Animator the speed, which the Locomotion blend space turns into idle, walk and run. Save and Load keep the
/// player's place: the node has a Saveable component, so its position and the fields below are saved without more code.
/// </summary>
public sealed class ThirdPersonPlayer : Behaviour
{
    private const string Slot = "checkpoint";

    [Header("Movement"), Range(0.5, 10), Tooltip("Metres per second.")]
    public float WalkSpeed = 1.8f;
    [Range(0.5, 15), Tooltip("Metres per second with the Run key held.")]
    public float RunSpeed = 5;
    [Range(1, 30), Tooltip("How fast the speed follows the input.")]
    public float Acceleration = 9;

    [Header("Camera"), Range(1.5, 10)]
    public float CameraDistance = 4.2f;
    [Range(0.0005, 0.01), Tooltip("Radians of turn for each pixel the mouse moves.")]
    public float MouseSensitivity = 0.003f;

    // Not for the inspector, but public, so a save keeps where the camera and the character look.
    [HideInInspector] public float CameraYaw;
    [HideInInspector] public float CameraPitch = -0.22f;
    [HideInInspector] public float Heading = MathF.PI;

    private readonly ThirdPersonCameraRig _camera = new();
    private CharacterController _character = null!;
    private Node _model = null!;
    private Animator? _animator;
    private Vector3 _velocity;
    private Vector2? _lastMouse;
    private float _airborne;
    private bool _falling;
    private bool _jumpWasDown;
    private bool _saveWasDown;
    private bool _loadWasDown;
    private string _message = "";

    public override void Start()
    {
        _character = App.GetCharacter(Node) ?? throw new InvalidOperationException("Add a Character controller to the player.");
        _model = Node.Children[0];
        _animator = App.GetAnimator(_model);
    }

    public override void Update(Time time)
    {
        // The first connected gamepad, with its dead zones applied and up as +Y.
        var pad = GamepadActions.FirstConnected(Input);
        var sticks = pad is null ? default : GamepadActions.Read(pad);
        Look(sticks.Look, time.Delta);
        var target = Wish(sticks.Move) * (App.InputBindings.IsDown("Run") || sticks.Fast ? RunSpeed : WalkSpeed);
        _velocity = Vector3.Lerp(_velocity, target, 1 - MathF.Exp(-Acceleration * time.Delta));

        if (Pressed("Jump", ref _jumpWasDown, Held(pad, ButtonName.A))) _character.Jump();
        _character.Move(_velocity, time.Delta);

        // The model faces +Z, as glTF asks, so a heading of 0 looks along +Z.
        if (target.LengthSquared() > 0.01f)
        {
            var turn = MathF.IEEERemainder(MathF.Atan2(target.X, target.Z) - Heading, MathF.Tau);
            Heading += turn * (1 - MathF.Exp(-12 * time.Delta));
        }
        _model.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, Heading);
        Animate(time.Delta);

        if (Pressed("Save", ref _saveWasDown)) Run(App.Saves.Save(Slot), "Saved");
        if (Pressed("Load", ref _loadWasDown))
        {
            if (App.Saves.Exists(Slot)) Run(App.Saves.Load(Slot), "Loaded");
            else _message = "Nothing saved yet";
        }
        var center = new Vector2(App.Canvas.Size.X / 2, App.Canvas.Size.Y - 48);
        App.Canvas.DrawText("WASD to walk, Shift to run, Space to jump, F5 to save, F9 to load", center, 20, Vector4.One, TextAlign.Center);
        if (_message.Length > 0) App.Canvas.DrawText(_message, new(center.X, 28), 24, new(1, 0.8f, 0.35f, 1), TextAlign.Center);
    }

    // After every Update, so the camera follows where the character ended up in this frame.
    public override void LateUpdate(Time time)
    {
        _camera.Yaw = CameraYaw;
        _camera.Pitch = CameraPitch;
        _camera.Distance = CameraDistance;
        _camera.Update(Scene.MainCamera, _character.FootPosition + Vector3.UnitY * 1.5f, time.Delta, App.Physics);
    }

    private void Animate(float seconds)
    {
        if (_animator is null) return;
        _animator.SetFloat("speed", new Vector2(_velocity.X, _velocity.Z).Length());
        // Steps and slopes leave the ground for an instant, which is not a jump.
        _airborne = _character.IsGrounded ? 0 : _airborne + seconds;
        var falling = _airborne > 0.12f;
        if (falling == _falling) return;
        _falling = falling;
        _animator.Play(falling ? "Jump" : "Locomotion", fade: 0.15f);
    }

    /// <summary>Where the player wants to go on the ground, seen from the camera, at most one long.</summary>
    private Vector3 Wish(Vector2 stick)
    {
        var move = stick;
        if (Input.Keyboards.FirstOrDefault() is { } keyboard)
        {
            if (keyboard.IsKeyPressed(Key.W) || keyboard.IsKeyPressed(Key.Up)) move.Y += 1;
            if (keyboard.IsKeyPressed(Key.S) || keyboard.IsKeyPressed(Key.Down)) move.Y -= 1;
            if (keyboard.IsKeyPressed(Key.D) || keyboard.IsKeyPressed(Key.Right)) move.X += 1;
            if (keyboard.IsKeyPressed(Key.A) || keyboard.IsKeyPressed(Key.Left)) move.X -= 1;
        }
        if (move.LengthSquared() > 1) move = Vector2.Normalize(move);
        var forward = new Vector3(MathF.Sin(CameraYaw), 0, -MathF.Cos(CameraYaw));
        return forward * move.Y + new Vector3(-forward.Z, 0, forward.X) * move.X;
    }

    private void Look(Vector2 stick, float seconds)
    {
        Turn(stick.X * 2.7f * seconds, stick.Y * 1.8f * seconds);
        if (Input.Mice.FirstOrDefault() is not { } mouse) return;

        // A click captures the mouse and Escape gives it back. The way to the click does not turn the view.
        var captured = mouse.Cursor.CursorMode == CursorMode.Raw;
        if (mouse.IsButtonPressed(MouseButton.Left)) mouse.Cursor.CursorMode = CursorMode.Raw;
        if (Input.Keyboards.FirstOrDefault()?.IsKeyPressed(Key.Escape) == true) mouse.Cursor.CursorMode = CursorMode.Normal;
        var moved = _lastMouse is { } last ? mouse.Position - last : Vector2.Zero;
        _lastMouse = mouse.Position;
        if (captured) Turn(moved.X * MouseSensitivity, -moved.Y * MouseSensitivity);
    }

    private void Turn(float yaw, float pitch)
    {
        CameraYaw += yaw;
        CameraPitch = Math.Clamp(CameraPitch + pitch, -1.2f, 0.5f);
    }

    private static bool Held(IGamepad? pad, ButtonName name) => pad?.Buttons.Any(button => button.Name == name && button.Pressed) == true;

    /// <summary>True in the frame a named key goes down. The names are in Project settings, Input.</summary>
    private bool Pressed(string name, ref bool wasDown, bool also = false)
    {
        var down = App.InputBindings.IsDown(name) || also;
        var pressed = down && !wasDown;
        wasDown = down;
        return pressed;
    }

    private async void Run(Task work, string done)
    {
        try
        {
            await work;
            _message = done;
        }
        catch (Exception error) { _message = error.Message; }
        _camera.Reset();
        await App.Delay(2);
        _message = "";
    }
}
