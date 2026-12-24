using System.Numerics;
using Silk.NET.Input;

namespace Vultured.Ui;

/// <summary>Turns gamepad presses into the navigation keys of the GUI. Every connected pad works, as one.</summary>
internal sealed class GuiGamepads
{
    private const float StickPoint = 0.6f, FirstRepeat = 0.4f, NextRepeat = 0.12f;
    private static readonly (ButtonName Button, GuiKey Key)[] Buttons =
        [(ButtonName.A, GuiKey.Accept), (ButtonName.B, GuiKey.Cancel), (ButtonName.RightBumper, GuiKey.Next), (ButtonName.LeftBumper, GuiKey.Prev)];

    private readonly bool[] _down = new bool[Buttons.Length];
    private GuiKey? _direction;
    private float _repeat;

    /// <param name="queue">Takes the keys; null only follows what is held, so it does not count as pressed later.</param>
    public void Poll(IInputContext input, GuiInput? queue, float seconds)
    {
        GuiKey? direction = null;
        Span<bool> down = stackalloc bool[Buttons.Length];
        for (var index = 0; index < input.Gamepads.Count; index++)
        {
            var pad = input.Gamepads[index];
            if (!pad.IsConnected) continue;
            for (var button = 0; button < Buttons.Length; button++) down[button] |= GamepadActions.Pressed(pad, Buttons[button].Button);
            direction ??= Direction(pad, stick: queue?.SticksTaken != true);
        }
        for (var button = 0; button < Buttons.Length; button++)
        {
            if (down[button] && !_down[button]) queue?.Key(Buttons[button].Key);
            _down[button] = down[button];
        }

        if (direction != _direction) _repeat = FirstRepeat;
        else if (direction is null || (_repeat -= seconds) > 0) return;
        else _repeat = NextRepeat;
        _direction = direction;
        if (direction is { } key) queue?.Key(key);
    }

    private static GuiKey? Direction(IGamepad pad, bool stick)
    {
        if (GamepadActions.Pressed(pad, ButtonName.DPadUp)) return GuiKey.Up;
        if (GamepadActions.Pressed(pad, ButtonName.DPadDown)) return GuiKey.Down;
        if (GamepadActions.Pressed(pad, ButtonName.DPadLeft)) return GuiKey.Left;
        if (GamepadActions.Pressed(pad, ButtonName.DPadRight)) return GuiKey.Right;
        if (!stick) return null;
        // Pads report stick Y growing downwards.
        var lean = GamepadActions.Stick(pad, 0);
        if (lean.Length() < StickPoint) return null;
        return MathF.Abs(lean.X) > MathF.Abs(lean.Y) ? lean.X > 0 ? GuiKey.Right : GuiKey.Left : lean.Y > 0 ? GuiKey.Down : GuiKey.Up;
    }
}
