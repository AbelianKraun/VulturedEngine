using System.Numerics;
using Silk.NET.Input;

namespace Vultured;

/// <summary>
/// Free-fly camera: WASD moves, <see cref="UpKey"/> and <see cref="DownKey"/> (Space and Ctrl unless set) go up and down, Shift speeds up,
/// and holding the right mouse button looks around. With a gamepad (see <see cref="GamepadActions"/>),
/// the left stick moves, the right stick looks, triggers or bumpers go up/down and a left-stick click speeds up.
/// </summary>
public sealed class FlyCameraController
{
    private readonly Camera _camera;
    private readonly IInputContext _input;
    private readonly IKeyboard _keyboard;
    private readonly IMouse _mouse;
    private Vector2 _lastMouse;
    private bool _looking;
    private bool _wasHeld;

    public float MoveSpeed { get; set; } = 3f;
    public float FastMultiplier { get; set; } = 4f;
    public float LookSensitivity { get; set; } = 0.0025f;

    /// <summary>The keys that move straight up and down. The editor uses E and Q, as in Unity.</summary>
    public Key UpKey { get; set; } = Key.Space;
    public Key DownKey { get; set; } = Key.ControlLeft;

    /// <summary>Whether a right-button look that started over the view is in progress.</summary>
    public bool Looking => _looking;

    /// <summary>Turn rate in radians per second with a stick fully deflected.</summary>
    public float GamepadLookSpeed { get; set; } = 2.5f;

    /// <summary>Returns true while something else (a UI) owns the mouse. Checked when the right button goes down.</summary>
    public Func<bool>? MouseBlocked { get; set; }

    /// <summary>Returns true while something else (a UI text field) owns the keyboard.</summary>
    public Func<bool>? KeyboardBlocked { get; set; }

    /// <summary>Returns true while something else (UI navigation) owns the gamepad.</summary>
    public Func<bool>? GamepadBlocked { get; set; }

    public FlyCameraController(Camera camera, IInputContext input)
    {
        _camera = camera;
        _input = input;
        _keyboard = input.Keyboards.Count > 0 ? input.Keyboards[0] : throw new InvalidOperationException("No keyboard.");
        _mouse = input.Mice.Count > 0 ? input.Mice[0] : throw new InvalidOperationException("No mouse.");
    }

    public void Update(float deltaSeconds)
    {
        UpdateLook();

        var pad = GamepadBlocked?.Invoke() != true && GamepadActions.FirstConnected(_input) is { } gamepad
            ? GamepadActions.Read(gamepad)
            : default;
        _camera.Yaw += pad.Look.X * GamepadLookSpeed * deltaSeconds;
        _camera.Pitch += pad.Look.Y * GamepadLookSpeed * deltaSeconds;

        var direction = pad.Move.Y * _camera.Forward + pad.Move.X * _camera.Right + pad.Vertical * Vector3.UnitY;
        var fast = pad.Fast;
        if (KeyboardBlocked?.Invoke() != true)
        {
            if (_keyboard.IsKeyPressed(Key.W)) direction += _camera.Forward;
            if (_keyboard.IsKeyPressed(Key.S)) direction -= _camera.Forward;
            if (_keyboard.IsKeyPressed(Key.D)) direction += _camera.Right;
            if (_keyboard.IsKeyPressed(Key.A)) direction -= _camera.Right;
            if (_keyboard.IsKeyPressed(UpKey)) direction += Vector3.UnitY;
            if (_keyboard.IsKeyPressed(DownKey)) direction -= Vector3.UnitY;
            fast |= _keyboard.IsKeyPressed(Key.ShiftLeft);
        }
        if (direction == Vector3.Zero) return;

        // Keys move at full speed; a partly deflected stick moves proportionally slower.
        if (direction.LengthSquared() > 1) direction = Vector3.Normalize(direction);
        _camera.Position += direction * MoveSpeed * (fast ? FastMultiplier : 1f) * deltaSeconds;
    }

    private void UpdateLook()
    {
        var held = _mouse.IsButtonPressed(MouseButton.Right);
        // Only the press decides: a drag that started on the 3D view keeps turning over a UI window,
        // and a drag that started on a UI window never turns.
        var looking = held && (_wasHeld ? _looking : MouseBlocked?.Invoke() != true);
        _wasHeld = held;
        if (looking != _looking)
        {
            _looking = looking;
            _mouse.Cursor.CursorMode = looking ? CursorMode.Raw : CursorMode.Normal;
            _lastMouse = _mouse.Position; // Changing cursor mode moves the pointer: don't count it as a look.
            return;
        }
        if (!looking) return;

        var delta = _mouse.Position - _lastMouse;
        _lastMouse = _mouse.Position;
        _camera.Yaw += delta.X * LookSensitivity;
        _camera.Pitch -= delta.Y * LookSensitivity;
    }
}
