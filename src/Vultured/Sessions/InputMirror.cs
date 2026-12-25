using System.Numerics;
using Silk.NET.Input;

namespace Vultured;

/// <summary>
/// Hands what the real devices do to the <see cref="ScriptedInput"/> that a recorded game reads, once per frame, so that the
/// game sees nothing that the recording does not have. What the game does to the devices goes the other way.
/// </summary>
internal sealed class InputMirror : IDisposable
{
    private readonly IInputContext _live;
    private readonly ScriptedInput _game;
    private readonly List<InputStep> _steps = [];
    private readonly IKeyboard[] _keyboards;
    private readonly IMouse? _mouse;
    private readonly Dictionary<IGamepad, int> _pads = [];
    private CursorMode _cursor;
    /// <summary>Events were missed, so the held keys have to be compared.</summary>
    private bool _missed = true;

    public InputMirror(IInputContext live, ScriptedInput game)
    {
        (_live, _game) = (live, game);
        _keyboards = [.. live.Keyboards];
        _mouse = live.Mice.Count > 0 ? live.Mice[0] : null;
        foreach (var keyboard in _keyboards)
        {
            keyboard.KeyDown += KeyDown;
            keyboard.KeyUp += KeyUp;
            keyboard.KeyChar += Typed;
        }
        if (_mouse is not null)
        {
            _mouse.MouseDown += MouseDown;
            _mouse.MouseUp += MouseUp;
            _mouse.Scroll += Scrolled;
        }
        if (live is ITouchInput touch) touch.Touched += Touched;
        game.CursorChanged = ChangeCursor;
        game.ClipboardChanged = text => { if (_keyboards.Length > 0) _keyboards[0].ClipboardText = text; };
        // The game may have captured the cursor during a replay, which left the real one alone.
        _cursor = game.Mice[0].Cursor.CursorMode;
        foreach (var mouse in live.Mice)
            if (mouse.Cursor.CursorMode != _cursor) mouse.Cursor.CursorMode = _cursor;
    }

    private void KeyDown(IKeyboard keyboard, Key key, int scancode)
    {
        if (key == Key.V && (keyboard.IsKeyPressed(Key.ControlLeft) || keyboard.IsKeyPressed(Key.ControlRight)))
            _steps.Add(new InputStep.Clipboard(keyboard.ClipboardText ?? ""));
        _steps.Add(new InputStep.KeyChange(key, true));
    }

    private void KeyUp(IKeyboard keyboard, Key key, int scancode) => _steps.Add(new InputStep.KeyChange(key, false));
    private void Typed(IKeyboard keyboard, char character) => _steps.Add(new InputStep.Text(character.ToString()));
    private void MouseDown(IMouse mouse, MouseButton button) => Press(button, true);
    private void MouseUp(IMouse mouse, MouseButton button) => Press(button, false);
    private void Scrolled(IMouse mouse, ScrollWheel wheel) => _steps.Add(new InputStep.Scroll(wheel.Y));
    private void Touched(int finger, TouchPhase phase, Vector2 position) => _steps.Add(new InputStep.Finger(finger, phase, position));

    private void Press(MouseButton button, bool down)
    {
        _steps.Add(new InputStep.MouseMove(_mouse!.Position, Relative: false));
        _steps.Add(new InputStep.ButtonChange(button, down));
    }

    private void ChangeCursor(ICursor cursor)
    {
        _cursor = cursor.CursorMode;
        foreach (var mouse in _live.Mice)
        {
            if (mouse.Cursor.CursorMode != cursor.CursorMode) mouse.Cursor.CursorMode = cursor.CursorMode;
            if (mouse.Cursor.StandardCursor != cursor.StandardCursor) mouse.Cursor.StandardCursor = cursor.StandardCursor;
        }
    }

    /// <summary>Forgets what happened while the game was paused.</summary>
    public void Discard()
    {
        _steps.Clear();
        _missed = true;
    }

    /// <summary>Does everything since the last call.</summary>
    public void Flush()
    {
        if (_live is ITouchInput touch) _game.HasTouch = touch.HasTouch;
        if (_mouse is not null && _mouse.Cursor.CursorMode is var cursor && cursor != _cursor)
        {
            _cursor = cursor;
            _game.Apply(new InputStep.CursorChange(cursor));
        }
        var keyboard = _game.Keyboards[0];
        foreach (var step in _steps)
        {
            if (step is not InputStep.KeyChange { Key: var key, Down: var down }) _game.Apply(step);
            else if (keyboard.IsKeyPressed(key) != down) _game.Apply(step);
            else if (down) _game.Apply(new InputStep.KeyRepeat(key));
        }
        _steps.Clear();
        if (_missed) Compare();
        if (_mouse is not null && _mouse.Position != _game.Mice[0].Position) _game.MoveMouse(_mouse.Position);
        FlushPads();
    }

    private void Compare()
    {
        _missed = false;
        foreach (var key in Enum.GetValues<Key>().Distinct())
        {
            if (key == Key.Unknown) continue;
            var down = Array.Exists(_keyboards, keyboard => keyboard.IsKeyPressed(key));
            if (down != _game.Keyboards[0].IsKeyPressed(key)) _game.SetKey(key, down);
        }
        foreach (var button in Enum.GetValues<MouseButton>().Distinct())
        {
            if (button == MouseButton.Unknown) continue;
            var down = _mouse?.IsButtonPressed(button) == true;
            if (down != _game.Mice[0].IsButtonPressed(button)) _game.SetMouseButton(button, down);
        }
    }

    private void FlushPads()
    {
        foreach (var (pad, slot) in _pads.ToArray())
        {
            if (pad.IsConnected && _live.Gamepads.Contains(pad)) continue;
            _pads.Remove(pad);
            _game.DisconnectGamepad(slot);
        }
        for (var index = 0; index < _live.Gamepads.Count; index++)
        {
            var pad = _live.Gamepads[index];
            if (!pad.IsConnected) continue;
            if (!_pads.TryGetValue(pad, out var slot))
            {
                for (slot = 0; _pads.ContainsValue(slot); slot++) { }
                _pads.Add(pad, slot);
                // The game applies its own to what it reads.
                if (pad.Deadzone.Value != 0) pad.Deadzone = new Deadzone(0, DeadzoneMethod.Traditional);
                _game.ConnectGamepad(slot, pad.Name, (low, high) =>
                {
                    if (pad.VibrationMotors.Count > 0) pad.VibrationMotors[0].Speed = low;
                    if (pad.VibrationMotors.Count > 1) pad.VibrationMotors[1].Speed = high;
                }, pad.VibrationMotors.Count > 0);
            }
            _game.SetGamepad(slot, [.. pad.Buttons.Where(button => button.Name != ButtonName.Unknown).Select(button => (button.Name, button.Pressed))],
                GamepadActions.Stick(pad, 0), GamepadActions.Stick(pad, 1), GamepadActions.Trigger(pad, 0), GamepadActions.Trigger(pad, 1));
        }
    }

    public void Dispose()
    {
        foreach (var keyboard in _keyboards)
        {
            keyboard.KeyDown -= KeyDown;
            keyboard.KeyUp -= KeyUp;
            keyboard.KeyChar -= Typed;
        }
        if (_mouse is not null)
        {
            _mouse.MouseDown -= MouseDown;
            _mouse.MouseUp -= MouseUp;
            _mouse.Scroll -= Scrolled;
        }
        if (_live is ITouchInput touch) touch.Touched -= Touched;
        (_game.CursorChanged, _game.ClipboardChanged) = (null, null);
    }
}
