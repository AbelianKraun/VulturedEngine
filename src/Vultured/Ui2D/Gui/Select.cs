using System.Numerics;

namespace Vultured.Ui;

/// <summary>
/// A drop-down list. Clicking it, Enter, Space or a gamepad's A opens a list over everything else; Up and Down move
/// the highlight, Accept picks it, Cancel closes without changing. A press outside the open list closes it.
/// </summary>
public class Select : Widget, IPopup
{
    private int _selected = -1;
    private int _highlight;
    private int _first; // First option shown in the open list, when there are more than fit.
    private float _itemHeight = 32;
    private float _screenHeight = float.PositiveInfinity;
    private Gui? _openIn;

    public Select() { }

    public Select(params string[] options) => Options.AddRange(options);

    public List<string> Options { get; } = [];

    /// <summary>Index of the chosen option, or -1. Setting it from code does not raise <see cref="ValueChanged"/>.</summary>
    public int SelectedIndex
    {
        get => _selected;
        set => _selected = value >= -1 && value < Options.Count ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public string? SelectedText => _selected >= 0 && _selected < Options.Count ? Options[_selected] : null;

    /// <summary>Shown when nothing is chosen.</summary>
    public string Placeholder { get; set; } = "";

    /// <summary>Most options the open list shows at once; the wheel and the highlight scroll the rest.</summary>
    public int MaxVisibleItems { get; set; } = 8;

    /// <summary>Fires with the new index when the user picks a different option.</summary>
    public event Action<int>? ValueChanged;

    public override bool Focusable => true;
    protected internal override bool HitTestVisible => true;

    public bool IsOpen => _openIn?.IsPopupOpen(this) == true;

    /// <summary>The option highlighted in the open list.</summary>
    public int HighlightedIndex => _highlight;

    private const float ListPadding = 4;

    private int VisibleCount => Math.Min(Options.Count, Math.Max(1, MaxVisibleItems));

    public Rect PopupBounds
    {
        get
        {
            var height = VisibleCount * _itemHeight + ListPadding * 2;
            var y = Bounds.Bottom + 2;
            // Open upwards when the list would leave the screen below and fits above.
            if (y + height > _screenHeight && Bounds.Y - 2 - height >= 0) y = Bounds.Y - 2 - height;
            return new Rect(Bounds.X, y, Bounds.Width, height);
        }
    }

    protected override Vector2 MeasureCore(Gui gui, Vector2 available)
    {
        var theme = gui.ActiveTheme;
        _itemHeight = theme.ControlHeight;
        _screenHeight = gui.ScreenSize.Y;
        var widest = gui.MeasureText(Placeholder, theme.FontSize).X;
        foreach (var option in Options) widest = MathF.Max(widest, gui.MeasureText(option, theme.FontSize).X);
        return new Vector2(widest + theme.ControlPadding.Horizontal + ArrowWidth(theme), theme.ControlHeight);
    }

    private static float ArrowWidth(Theme theme) => theme.FontSize;

    public void Open(Gui gui)
    {
        if (Options.Count == 0) return;
        _openIn = gui;
        _highlight = Math.Max(0, _selected);
        _first = 0;
        KeepHighlightVisible();
        gui.OpenPopup(this);
    }

    public void Close(Gui gui)
    {
        if (gui.IsPopupOpen(this)) gui.ClosePopup();
    }

    private void Choose(Gui gui, int index)
    {
        Close(gui);
        if (index == _selected || index < 0 || index >= Options.Count) return;
        _selected = index;
        ValueChanged?.Invoke(index);
    }

    private void KeepHighlightVisible()
    {
        if (_highlight < _first) _first = _highlight;
        else if (_highlight >= _first + VisibleCount) _first = _highlight - VisibleCount + 1;
        _first = Math.Clamp(_first, 0, Math.Max(0, Options.Count - VisibleCount));
    }

    private int IndexAt(Vector2 position)
    {
        var row = (int)MathF.Floor((position.Y - PopupBounds.Y - ListPadding) / _itemHeight);
        return row >= 0 && row < VisibleCount ? _first + row : -1;
    }

    protected internal override void OnPointerUp(Gui gui, Vector2 position, bool inside)
    {
        if (inside) Open(gui);
    }

    protected internal override bool OnKey(Gui gui, GuiKey key, bool shift)
    {
        if (!IsOpen)
        {
            if (key is not (GuiKey.Accept or GuiKey.Space)) return false;
            Open(gui);
            return true;
        }
        switch (key)
        {
            case GuiKey.Up: _highlight = Math.Max(0, _highlight - 1); break;
            case GuiKey.Down: _highlight = Math.Min(Options.Count - 1, _highlight + 1); break;
            case GuiKey.Home: _highlight = 0; break;
            case GuiKey.End: _highlight = Options.Count - 1; break;
            case GuiKey.Accept or GuiKey.Space: Choose(gui, _highlight); return true;
            case GuiKey.Cancel: Close(gui); return true;
            case GuiKey.Next or GuiKey.Prev:
                Close(gui);
                return false; // Let the focus move on.
        }
        KeepHighlightVisible();
        return true;
    }

    protected internal override void OnFocusLost(Gui gui) => Close(gui);

    void IPopup.PopupPointerMove(Gui gui, Vector2 position)
    {
        if (IndexAt(position) is >= 0 and var index) _highlight = index;
    }

    void IPopup.PopupPointerUp(Gui gui, Vector2 position)
    {
        if (PopupBounds.Contains(position) && IndexAt(position) is >= 0 and var index) Choose(gui, index);
    }

    void IPopup.PopupWheel(Gui gui, float amount) =>
        _first = Math.Clamp(_first - Math.Sign(amount), 0, Math.Max(0, Options.Count - VisibleCount));

    void IPopup.PopupClosed(Gui gui) => _openIn = null;

    protected internal override void Draw(Gui gui, IGuiCanvas canvas)
    {
        var theme = gui.ActiveTheme;
        var open = IsOpen;
        var fill = gui.IsPressed(this) ? theme.ControlPressed : gui.IsHovered(this) || open ? theme.ControlHover : theme.Control;
        gui.DrawBox(canvas, Bounds, gui.Fade(fill, this), gui.Fade(open ? theme.Accent : theme.ControlBorder, this));
        var padding = theme.ControlPadding;
        var arrow = ArrowWidth(theme);
        var textBox = new Rect(Bounds.X + padding.Left, Bounds.Y, MathF.Max(0, Bounds.Width - padding.Horizontal - arrow), Bounds.Height);
        var text = SelectedText ?? Placeholder;
        canvas.PushClip(textBox.Position, textBox.Size);
        DrawCenteredText(gui, canvas, text, textBox, theme.FontSize, gui.Fade(SelectedText is null ? theme.TextMuted : theme.Text, this));
        canvas.PopClip();
        DrawChevron(canvas, new Vector2(Bounds.Right - padding.Right - arrow / 2, Bounds.Center.Y), arrow * 0.5f, open,
            gui.Fade(theme.TextMuted, this));
    }

    /// <summary>A small triangle pointing down (or up while open), built from one-unit rows.</summary>
    private static void DrawChevron(IGuiCanvas canvas, Vector2 centre, float width, bool up, Vector4 color)
    {
        var rows = (int)MathF.Ceiling(width / 2);
        for (var i = 0; i < rows; i++)
        {
            var w = width - i * 2;
            var y = up ? centre.Y + rows / 2f - 1 - i : centre.Y - rows / 2f + i;
            canvas.DrawRect(new Vector2(centre.X - w / 2, y), new Vector2(w, 1), color);
        }
    }

    void IPopup.DrawPopup(Gui gui, IGuiCanvas canvas)
    {
        var theme = gui.ActiveTheme;
        var box = PopupBounds;
        gui.DrawBox(canvas, box, theme.Panel with { W = 1 }, theme.ControlBorder);
        canvas.PushClip(box.Position, box.Size);
        for (var row = 0; row < VisibleCount; row++)
        {
            var index = _first + row;
            var item = new Rect(box.X + ListPadding, box.Y + ListPadding + row * _itemHeight, box.Width - ListPadding * 2, _itemHeight);
            var highlighted = index == _highlight;
            if (highlighted) gui.DrawBox(canvas, item, theme.Accent, default, theme.CornerRadius / 2);
            var color = highlighted ? theme.TextOnAccent : index == _selected ? theme.Accent : theme.Text;
            DrawCenteredText(gui, canvas, Options[index], item.Deflate(new Thickness(theme.ControlPadding.Left - ListPadding, 0)), theme.FontSize, color);
        }
        canvas.PopClip();
        if (Options.Count > VisibleCount)
        {
            // A thin bar showing which part of the list is in view.
            var track = box.Deflate(new Thickness(0, ListPadding, 2, ListPadding));
            var length = track.Height * VisibleCount / Options.Count;
            var top = track.Y + (track.Height - length) * _first / (Options.Count - VisibleCount);
            canvas.DrawRect(new Vector2(track.Right - 3, top), new Vector2(3, length), theme.ControlBorder);
        }
    }
}
