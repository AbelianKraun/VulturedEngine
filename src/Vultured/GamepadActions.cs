using System.Numerics;
using Silk.NET.Input;

namespace Vultured;

/// <summary>
/// What a gamepad asks of a fly camera this frame, after dead zones. Move and Look are in -1..1 with
/// +Y meaning forward and up; Vertical is in -1..1 with + going up.
/// </summary>
public readonly record struct GamepadActions(Vector2 Move, Vector2 Look, float Vertical, bool Fast)
{
    /// <summary>Stick deflection below this is ignored. Matches the usual drift of worn sticks.</summary>
    public const float StickDeadZone = 0.2f;
    public const float TriggerDeadZone = 0.1f;

    /// <summary>The first connected pad, or null. Checked per frame, so pads can come and go.</summary>
    public static IGamepad? FirstConnected(IInputContext input)
    {
        foreach (var pad in input.Gamepads)
        {
            if (!pad.IsConnected) continue;
            // Silk applies its dead zone per axis; turn it off so only the radial one below applies.
            if (pad.Deadzone.Value != 0) pad.Deadzone = new Deadzone(0, DeadzoneMethod.Traditional);
            return pad;
        }
        return null;
    }

    /// <summary>
    /// Left stick moves, right stick looks, right trigger or bumper goes up, left trigger or bumper down,
    /// and clicking the left stick moves fast.
    /// </summary>
    public static GamepadActions Read(IGamepad pad)
    {
        // Pads report stick Y growing downwards; flip it so pushing a stick away from you is +Y.
        var left = Stick(pad, 0);
        var right = Stick(pad, 1);
        var up = MathF.Max(Trigger(pad, 1), Pressed(pad, ButtonName.RightBumper) ? 1 : 0);
        var down = MathF.Max(Trigger(pad, 0), Pressed(pad, ButtonName.LeftBumper) ? 1 : 0);
        return new GamepadActions(
            RadialDeadZone(new Vector2(left.X, -left.Y), StickDeadZone),
            RadialDeadZone(new Vector2(right.X, -right.Y), StickDeadZone),
            ApplyDeadZone(up, TriggerDeadZone) - ApplyDeadZone(down, TriggerDeadZone),
            Pressed(pad, ButtonName.LeftStick));
    }

    /// <summary>
    /// Zeroes a stick inside a circle of radius <paramref name="deadZone"/> and rescales the rest so output
    /// grows smoothly from 0 at the edge of the dead zone to 1 at full deflection, keeping the direction.
    /// A radial zone, unlike one per axis, does not snap diagonal input to the axes.
    /// </summary>
    public static Vector2 RadialDeadZone(Vector2 stick, float deadZone)
    {
        var length = stick.Length();
        if (length <= deadZone) return Vector2.Zero;
        var scaled = MathF.Min((length - deadZone) / (1 - deadZone), 1);
        return stick / length * scaled;
    }

    /// <summary>The one-axis version of <see cref="RadialDeadZone"/>, for triggers in 0..1.</summary>
    public static float ApplyDeadZone(float value, float deadZone) =>
        value <= deadZone ? 0 : MathF.Min((value - deadZone) / (1 - deadZone), 1);

    internal static Vector2 Stick(IGamepad pad, int index) =>
        index < pad.Thumbsticks.Count ? new Vector2(pad.Thumbsticks[index].X, pad.Thumbsticks[index].Y) : Vector2.Zero;

    /// <summary>Triggers in 0..1. GLFW reports them in -1..1, resting at -1.</summary>
    internal static float Trigger(IGamepad pad, int index) =>
        index < pad.Triggers.Count ? Math.Clamp((pad.Triggers[index].Position + 1) / 2, 0, 1) : 0;

    internal static bool Pressed(IGamepad pad, ButtonName name)
    {
        for (var index = 0; index < pad.Buttons.Count; index++)
            if (pad.Buttons[index].Name == name) return pad.Buttons[index].Pressed;
        return false;
    }
}
