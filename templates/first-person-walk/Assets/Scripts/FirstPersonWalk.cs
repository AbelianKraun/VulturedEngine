using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

namespace Scripts;

/// <summary>
/// Walks the node's Character controller and puts the main camera at its eyes. WASD or the arrows move, the mouse looks;
/// Jump and Run are named keys of the project (Project settings, Input). A gamepad works too.
/// </summary>
public sealed class FirstPersonWalk : Behaviour
{
    private const float MaximumPitch = 1.4f;

    [Header("Movement"), Range(0.5, 10), Tooltip("Metres per second.")]
    public float WalkSpeed = 3.6f;
    [Range(0.5, 15), Tooltip("Metres per second with the Run key held.")]
    public float RunSpeed = 6.2f;

    [Header("View"), Range(0.5, 2), Tooltip("Height of the eyes over the feet, in metres.")]
    public float EyeHeight = 1.65f;
    [Range(0.0005, 0.01), Tooltip("Radians of turn for each pixel the mouse moves.")]
    public float MouseSensitivity = 0.0025f;

    private CharacterController _character = null!;
    private Vector2? _lastMouse;
    private float _yaw;
    private float _pitch;
    private bool _jumpWasDown;

    public override void Start()
    {
        _character = App.GetCharacter(Node) ?? throw new InvalidOperationException("Add a Character controller to the player.");
        _yaw = Scene.MainCamera.Yaw;
        _pitch = Scene.MainCamera.Pitch;
    }

    public override void Update(Time time)
    {
        // The first connected gamepad, with its dead zones applied and up as +Y.
        var pad = GamepadActions.FirstConnected(Input);
        var sticks = pad is null ? default : GamepadActions.Read(pad);
        Look(sticks.Look, time.Delta);

        // Input first as a direction on the ground, then turned to where the player looks.
        var move = Vector2.Zero;
        if (Input.Keyboards.FirstOrDefault() is { } keyboard)
        {
            if (keyboard.IsKeyPressed(Key.W) || keyboard.IsKeyPressed(Key.Up)) move.Y += 1;
            if (keyboard.IsKeyPressed(Key.S) || keyboard.IsKeyPressed(Key.Down)) move.Y -= 1;
            if (keyboard.IsKeyPressed(Key.D) || keyboard.IsKeyPressed(Key.Right)) move.X += 1;
            if (keyboard.IsKeyPressed(Key.A) || keyboard.IsKeyPressed(Key.Left)) move.X -= 1;
        }
        move += sticks.Move;
        if (move.LengthSquared() > 1) move = Vector2.Normalize(move);

        var forward = new Vector3(MathF.Sin(_yaw), 0, -MathF.Cos(_yaw));
        var right = new Vector3(-forward.Z, 0, forward.X);
        var speed = App.InputBindings.IsDown("Run") || sticks.Fast ? RunSpeed : WalkSpeed;

        // Jump() remembers the press for a moment, so one just before landing still counts.
        var jump = App.InputBindings.IsDown("Jump") || Held(pad, ButtonName.A);
        if (jump && !_jumpWasDown) _character.Jump();
        _jumpWasDown = jump;

        _character.Move((forward * move.Y + right * move.X) * speed, time.Delta);

        var camera = Scene.MainCamera;
        camera.Position = _character.FootPosition + Vector3.UnitY * EyeHeight;
        camera.Yaw = _yaw;
        camera.Pitch = _pitch;
    }

    private void Look(Vector2 stick, float seconds)
    {
        Turn(stick.X * 2.5f * seconds, stick.Y * 1.8f * seconds);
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
        _yaw += yaw;
        _pitch = Math.Clamp(_pitch + pitch, -MaximumPitch, MaximumPitch);
    }

    private static bool Held(IGamepad? pad, ButtonName name) => pad?.Buttons.Any(button => button.Name == name && button.Pressed) == true;
}
