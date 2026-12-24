using System.Numerics;
using Silk.NET.Input;

namespace Vultured.Testing;

/// <summary>Which stick or trigger of a gamepad.</summary>
public enum GamepadSide { Left, Right }

/// <summary>
/// Presses the controls of the game for a <see cref="GameTest"/>. The game sees a change in the next frame. What is pressed stays
/// down until it is released; <c>Tap</c> does both, two frames apart. Positions are pixels from the top left corner of the picture.
/// </summary>
public sealed class TestInput
{
    private const int TapFrames = 2;

    private readonly IGameTestHost _host;
    private readonly GameTestLoop _loop;

    internal TestInput(IGameTestHost host, GameTestLoop loop) => (_host, _loop) = (host, loop);

    private ScriptedInput Devices => _host.Devices;

    /// <summary>Holds an input action down, whatever it is bound to.</summary>
    /// <exception cref="ArgumentException">The game has no such action.</exception>
    public void Press(string action) => Set(action, 1);
    public void Release(string action) => _host.App.Input.Drive(action, null);
    public Task Tap(string action) => Tap(() => Press(action), () => Release(action));
    /// <summary>Holds an axis action at a value from -1 to 1, until <see cref="Release(string)"/>.</summary>
    public void Set(string action, float value) => Set(action, new Vector2(value, 0));
    /// <summary>Holds a vector action, X to the right and Y up, until <see cref="Release(string)"/>.</summary>
    public void Set(string action, Vector2 value) => _host.App.Input.Drive(action, value);

    public void Press(Key key) => Devices.SetKey(key, true);
    public void Release(Key key) => Devices.SetKey(key, false);
    public Task Tap(Key key) => Tap(() => Press(key), () => Release(key));
    /// <summary>Types characters into the text field that has the focus.</summary>
    public void Type(string text) => Devices.TypeText(text);

    public void Press(MouseButton button) => Devices.SetMouseButton(button, true);
    public void Release(MouseButton button) => Devices.SetMouseButton(button, false);
    public void MoveMouse(Vector2 position) => Devices.MoveMouse(position);
    /// <param name="notches">Notches of the wheel; negative scrolls down.</param>
    public void Scroll(float notches) => Devices.ScrollMouse(notches);
    /// <summary>Moves the mouse to a position and clicks there.</summary>
    public async Task Click(Vector2 position, MouseButton button = MouseButton.Left)
    {
        MoveMouse(position);
        await _loop.Frames(1);
        await Tap(() => Press(button), () => Release(button));
    }

    /// <summary>Puts a finger on the screen, moves it or lifts it.</summary>
    public void Touch(int finger, TouchPhase phase, Vector2 position) => Devices.Touch(finger, phase, position);

    /// <param name="pad">The gamepad. Number 0 is connected from the start.</param>
    public void Press(ButtonName button, int pad = 0) => Devices.Apply(new InputStep.PadButtonChange(button, true, pad));
    public void Release(ButtonName button, int pad = 0) => Devices.Apply(new InputStep.PadButtonChange(button, false, pad));
    public Task Tap(ButtonName button, int pad = 0) => Tap(() => Press(button, pad), () => Release(button, pad));
    /// <summary>Holds a stick, X to the right and Y up, each from -1 to 1.</summary>
    public void Stick(GamepadSide side, Vector2 position, int pad = 0) =>
        Devices.Apply(new InputStep.StickMove((int)side, position with { Y = -position.Y }, pad));
    /// <param name="value">From 0, released, to 1.</param>
    public void Trigger(GamepadSide side, float value, int pad = 0) =>
        Devices.Apply(new InputStep.TriggerMove((int)side, Math.Clamp(value, 0, 1), pad));
    public void ConnectGamepad(int pad, string name = "Test gamepad") => Devices.ConnectGamepad(pad, name);
    public void DisconnectGamepad(int pad) => Devices.DisconnectGamepad(pad);

    private async Task Tap(Action press, Action release)
    {
        press();
        await _loop.Frames(TapFrames);
        release();
        await _loop.Frames(1);
    }
}
