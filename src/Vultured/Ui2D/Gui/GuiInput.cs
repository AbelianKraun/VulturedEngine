using System.Numerics;

namespace Vultured.Ui;

/// <summary>
/// Device-independent commands. The first eight are navigation actions that any device can produce
/// (keyboard arrows, Tab, Enter and Escape, or a gamepad's d-pad, A, B and shoulder buttons);
/// the rest are text-editing keys only a keyboard sends.
/// </summary>
public enum GuiKey
{
    Up, Down, Left, Right,
    /// <summary>Activates the focused widget: Enter, or a gamepad's A.</summary>
    Accept,
    /// <summary>Closes the open list or dialog: Escape, or a gamepad's B.</summary>
    Cancel,
    /// <summary>Next widget in tab order: Tab, or a gamepad's right shoulder.</summary>
    Next,
    /// <summary>Previous widget in tab order: Shift+Tab, or a gamepad's left shoulder.</summary>
    Prev,
    /// <summary>The space bar: presses buttons and checkboxes, while text fields take the space character instead.</summary>
    Space,
    Backspace, Delete, Home, End, SelectAll, Copy, Cut, Paste,
}

public enum GuiEventKind { PointerMove, PointerDown, PointerUp, PointerLeave, Wheel, Text, Key }

/// <summary>One input event. Which fields matter depends on <see cref="Kind"/>.</summary>
/// <param name="Position">Pointer position in logical units, for the pointer kinds.</param>
/// <param name="Wheel">Scroll amount for <see cref="GuiEventKind.Wheel"/>, positive away from the user (content moves down).</param>
/// <param name="Shift">For <see cref="GuiEventKind.Key"/>: extends the text selection instead of moving the caret.</param>
public readonly record struct GuiEvent(GuiEventKind Kind, Vector2 Position = default, float Wheel = 0,
    char Character = '\0', GuiKey Key = default, bool Shift = false);

/// <summary>
/// The input the GUI reads, as an ordered queue of events. An adapter fills it from a device
/// (<see cref="SilkGuiInput"/> for keyboard and mouse); tests and scripted runs fill it directly.
/// </summary>
public sealed class GuiInput
{
    public List<GuiEvent> Events { get; } = [];

    /// <summary>The open dialog reads the sticks itself, so they do not move the focus.</summary>
    internal bool SticksTaken { get; set; }

    public GuiInput PointerMove(Vector2 position) => Add(new GuiEvent(GuiEventKind.PointerMove, position));
    public GuiInput PointerDown(Vector2 position) => Add(new GuiEvent(GuiEventKind.PointerDown, position));
    public GuiInput PointerUp(Vector2 position) => Add(new GuiEvent(GuiEventKind.PointerUp, position));

    /// <summary>The pointer left the window, or something above the GUI took it.</summary>
    public GuiInput PointerLeave() => Add(new GuiEvent(GuiEventKind.PointerLeave));

    public GuiInput Wheel(float amount) => Add(new GuiEvent(GuiEventKind.Wheel, Wheel: amount));

    public GuiInput Text(string text)
    {
        foreach (var c in text) Add(new GuiEvent(GuiEventKind.Text, Character: c));
        return this;
    }

    public GuiInput Key(GuiKey key, bool shift = false) => Add(new GuiEvent(GuiEventKind.Key, Key: key, Shift: shift));

    /// <summary>A press and release at the same point.</summary>
    public GuiInput Click(Vector2 position) => PointerMove(position).PointerDown(position).PointerUp(position);

    public GuiInput Add(GuiEvent e)
    {
        Events.Add(e);
        return this;
    }

    public void Clear() => Events.Clear();
}

/// <summary>The system clipboard, behind an interface so tests can use a fake.</summary>
public interface IClipboard
{
    string Text { get; set; }
}

/// <summary>A clipboard local to the process, used when no system clipboard is given.</summary>
public sealed class MemoryClipboard : IClipboard
{
    public string Text { get; set; } = "";
}
