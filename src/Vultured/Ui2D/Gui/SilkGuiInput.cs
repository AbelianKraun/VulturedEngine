using System.Numerics;
using Silk.NET.Input;

namespace Vultured.Ui;

/// <summary>
/// Turns Silk.NET keyboard, mouse and gamepad input into <see cref="GuiEvent"/>s, and is the system clipboard through
/// the first keyboard. Events queue up between frames; <see cref="Drain"/> hands them to the GUI.
/// </summary>
public sealed class SilkGuiInput : IClipboard
{
    private readonly GuiInput _queue = new();
    private readonly IKeyboard? _keyboard;
    private readonly IInputContext _input;
    private GuiGamepads _gamepads = new();

    public SilkGuiInput(IInputContext input)
    {
        _input = input;
        _keyboard = input.Keyboards.Count > 0 ? input.Keyboards[0] : null;
        foreach (var mouse in input.Mice)
        {
            // Window coordinates are the canvas's logical units.
            mouse.MouseMove += (_, p) => _queue.PointerMove(p);
            mouse.MouseDown += (m, button) => { if (button == MouseButton.Left) _queue.PointerDown(m.Position); };
            mouse.MouseUp += (m, button) => { if (button == MouseButton.Left) _queue.PointerUp(m.Position); };
            mouse.Scroll += (_, wheel) => _queue.Wheel(wheel.Y);
        }
        foreach (var keyboard in input.Keyboards)
        {
            keyboard.KeyChar += (_, c) => { if (!char.IsControl(c)) _queue.Add(new GuiEvent(GuiEventKind.Text, Character: c)); };
            keyboard.KeyDown += (board, key, _) => { if (Map(board, key) is { } k) _queue.Key(k, Shift(board)); };
        }
    }

    /// <summary>Drops the events nobody drained and what the gamepads held.</summary>
    internal void Restart()
    {
        _queue.Clear();
        _gamepads = new();
    }

    public string Text
    {
        get => _keyboard?.ClipboardText ?? "";
        set { if (_keyboard is not null) _keyboard.ClipboardText = value; }
    }

    private static bool Shift(IKeyboard k) => k.IsKeyPressed(Key.ShiftLeft) || k.IsKeyPressed(Key.ShiftRight);
    private static bool Ctrl(IKeyboard k) => k.IsKeyPressed(Key.ControlLeft) || k.IsKeyPressed(Key.ControlRight);

    private static GuiKey? Map(IKeyboard board, Key key)
    {
        if (Ctrl(board))
            return key switch
            {
                Key.A => GuiKey.SelectAll,
                Key.C => GuiKey.Copy,
                Key.X => GuiKey.Cut,
                Key.V => GuiKey.Paste,
                _ => null,
            };
        return key switch
        {
            Key.Up => GuiKey.Up,
            Key.Down => GuiKey.Down,
            Key.Left => GuiKey.Left,
            Key.Right => GuiKey.Right,
            Key.Enter or Key.KeypadEnter => GuiKey.Accept,
            Key.Escape => GuiKey.Cancel,
            Key.Tab => Shift(board) ? GuiKey.Prev : GuiKey.Next,
            Key.Space => GuiKey.Space,
            Key.Backspace => GuiKey.Backspace,
            Key.Delete => GuiKey.Delete,
            Key.Home => GuiKey.Home,
            Key.End => GuiKey.End,
            _ => null,
        };
    }

    /// <summary>
    /// Reads the gamepads for a frame: the D-pad and the left stick move the focus and repeat while held, A accepts, B
    /// cancels and the shoulder buttons step through the widgets.
    /// </summary>
    /// <param name="wanted">Whether the presses are for the GUI (<see cref="Gui.WantsGamepad"/>). Otherwise they are only followed.</param>
    /// <param name="seconds">Real time since the last call.</param>
    public void PollGamepads(bool wanted, float seconds) => _gamepads.Poll(_input, wanted ? _queue : null, seconds);

    /// <summary>
    /// Moves the queued events into <paramref name="target"/>. While something drawn above the GUI (the debug UI)
    /// owns the pointer, presses and the wheel are dropped and the pointer counts as gone; releases still pass so a
    /// drag on the GUI ends. While it owns the keyboard, keys and characters are dropped.
    /// </summary>
    public void Drain(GuiInput target, bool pointerBlocked, bool keyboardBlocked)
        => Drain(target, pointerBlocked, keyboardBlocked, Vector2.Zero);

    internal void Drain(GuiInput target, bool pointerBlocked, bool keyboardBlocked, Vector2 origin)
    {
        if (pointerBlocked) target.PointerLeave();
        foreach (var e in _queue.Events)
        {
            if (pointerBlocked && e.Kind is GuiEventKind.PointerMove or GuiEventKind.PointerDown or GuiEventKind.Wheel) continue;
            if (keyboardBlocked && e.Kind is GuiEventKind.Key or GuiEventKind.Text) continue;
            target.Add(e.Kind is GuiEventKind.PointerMove or GuiEventKind.PointerDown or GuiEventKind.PointerUp
                ? e with { Position = e.Position - origin } : e);
        }
        _queue.Clear();
    }
}
