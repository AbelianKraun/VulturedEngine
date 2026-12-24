using System.Numerics;

namespace Vultured.Ui;

/// <summary>
/// A single-line text field: caret, selection with Shift or by dragging, Home and End, clipboard through
/// <see cref="Gui.Clipboard"/>. Long text scrolls sideways to keep the caret in view. No IME.
/// </summary>
public class TextInput : Widget
{
    private readonly TextEditState _edit = new();
    private float _scroll;       // How far the text is scrolled left, in logical units.
    private float _blinkStart;   // Gui time of the last caret move, so the caret shows solid while typing.
    private bool _dragging;

    public TextInput() { }

    public TextInput(string text) => _edit.Text = text;

    /// <summary>Setting it from code moves the caret to the end and does not raise <see cref="ValueChanged"/>.</summary>
    public string Text
    {
        get => _edit.Text;
        set => _edit.Text = value;
    }

    public string Placeholder { get; set; } = "";

    public int MaxLength
    {
        get => _edit.MaxLength;
        set => _edit.MaxLength = value;
    }

    public int Caret => _edit.Caret;
    public int SelectionStart => _edit.SelectionStart;
    public int SelectionEnd => _edit.SelectionEnd;

    /// <summary>Fires after every edit by the user, with the new text.</summary>
    public event Action<string>? ValueChanged;

    /// <summary>Fires on Enter (or a gamepad's A) with the text.</summary>
    public event Action<string>? Submitted;

    public override bool Focusable => true;
    protected internal override bool HitTestVisible => true;

    protected override Vector2 MeasureCore(Gui gui, Vector2 available) =>
        new(200, MathF.Max(gui.ActiveTheme.ControlHeight, gui.LineHeight(gui.ActiveTheme.FontSize) + gui.ActiveTheme.ControlPadding.Vertical));

    private Rect TextBox(Theme theme) => Bounds.Deflate(new Thickness(theme.ControlPadding.Left, 0, theme.ControlPadding.Right, 0));

    /// <summary>The caret position nearest to a pointer at <paramref name="x"/>.</summary>
    private int IndexAt(Gui gui, float x)
    {
        var offsets = TextLayout.CaretOffsets(gui.Font, _edit.Text, gui.ActiveTheme.FontSize);
        var local = x - TextBox(gui.ActiveTheme).X + _scroll;
        var best = 0;
        for (var i = 1; i < offsets.Length; i++)
            if (MathF.Abs(offsets[i] - local) < MathF.Abs(offsets[best] - local)) best = i;
        return best;
    }

    private void Edit(Gui gui, Action<TextEditState> edit)
    {
        var before = _edit.Text;
        edit(_edit);
        _blinkStart = gui.Time;
        if (_edit.Text != before) ValueChanged?.Invoke(_edit.Text);
    }

    protected internal override void OnPointerDown(Gui gui, Vector2 position)
    {
        _dragging = true;
        Edit(gui, e => e.MoveTo(IndexAt(gui, position.X), extend: false));
    }

    protected internal override void OnPointerMove(Gui gui, Vector2 position)
    {
        if (_dragging) Edit(gui, e => e.MoveTo(IndexAt(gui, position.X), extend: true));
    }

    protected internal override void OnPointerUp(Gui gui, Vector2 position, bool inside) => _dragging = false;

    protected internal override void OnText(Gui gui, char character) => Edit(gui, e => e.Insert(character.ToString()));

    protected internal override bool OnKey(Gui gui, GuiKey key, bool shift)
    {
        Action<TextEditState>? edit = key switch
        {
            GuiKey.Left => e => e.MoveLeft(shift),
            GuiKey.Right => e => e.MoveRight(shift),
            GuiKey.Home => e => e.Home(shift),
            GuiKey.End => e => e.End(shift),
            GuiKey.Backspace => e => e.Backspace(),
            GuiKey.Delete => e => e.Delete(),
            GuiKey.SelectAll => e => e.SelectAll(),
            GuiKey.Copy => e => e.Copy(gui.Clipboard),
            GuiKey.Cut => e => e.Cut(gui.Clipboard),
            GuiKey.Paste => e => e.Paste(gui.Clipboard),
            _ => null,
        };
        if (edit is not null)
        {
            Edit(gui, edit);
            return true;
        }
        if (key != GuiKey.Accept) return false;
        Submitted?.Invoke(_edit.Text);
        return true;
    }

    protected internal override void OnFocusLost(Gui gui)
    {
        _dragging = false;
        _edit.MoveTo(_edit.Caret, extend: false);
    }

    protected internal override void Draw(Gui gui, IGuiCanvas canvas)
    {
        var theme = gui.ActiveTheme;
        var focused = gui.IsFocused(this);
        gui.DrawBox(canvas, Bounds, gui.Fade(theme.Field, this),
            gui.Fade(focused ? theme.Accent : gui.IsHovered(this) ? theme.TextMuted : theme.ControlBorder, this));

        var box = TextBox(theme);
        if (box.Width < 1 || box.Height <= 0) return;
        var size = theme.FontSize;
        var offsets = TextLayout.CaretOffsets(gui.Font, _edit.Text, size);
        var caretX = offsets[_edit.Caret];
        // Scroll just enough to keep the caret inside, and never past the end of the text.
        _scroll = Math.Clamp(_scroll, caretX - box.Width + 1, caretX);
        _scroll = Math.Clamp(_scroll, 0, MathF.Max(0, offsets.Max() - box.Width + 1));

        var lineHeight = gui.LineHeight(size);
        var top = box.Y + (box.Height - lineHeight) / 2;
        canvas.PushClip(box.Position - new Vector2(1, 0), box.Size + new Vector2(2, 0));
        if (_edit.HasSelection && focused)
            foreach (var (left, right) in TextLayout.SelectionSpans(gui.Font, _edit.Text, size, _edit.SelectionStart, _edit.SelectionEnd))
                canvas.DrawRect(new Vector2(box.X - _scroll + left, top), new Vector2(right - left, lineHeight), theme.Selection);
        if (_edit.Text.Length > 0)
            canvas.DrawText(_edit.Text, new Vector2(box.X - _scroll, top), size, gui.Fade(theme.Text, this));
        else if (!focused)
            canvas.DrawText(Placeholder, new Vector2(box.X, top), size, gui.Fade(theme.TextMuted, this));
        var blink = (gui.Time - _blinkStart) % 1f < 0.6f;
        if (focused && blink)
            canvas.DrawRect(new Vector2(MathF.Round(box.X - _scroll + caretX), top), new Vector2(1.5f, lineHeight), theme.Text);
        canvas.PopClip();
    }
}
