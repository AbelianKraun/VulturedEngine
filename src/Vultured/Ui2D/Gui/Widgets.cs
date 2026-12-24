using System.Numerics;

namespace Vultured.Ui;

/// <summary>Text. Wraps to the width it is given when <see cref="Wrap"/> is on.</summary>
public class Label : Widget
{
    public Label() { }

    public Label(string text) => Text = text;

    public string Text { get; set; } = "";

    public LabelStyle Style { get; set; }

    /// <summary>Overrides the size the style picks from the theme. <see cref="Gui.TextScale"/> still applies.</summary>
    public float? FontSize { get; set; }

    /// <summary>Overrides the colour the style picks from the theme.</summary>
    public Vector4? Color { get; set; }

    public bool Wrap { get; set; }
    public TextAlign TextAlign { get; set; } = TextAlign.Left;

    private float Size(Gui gui) => FontSize * gui.TextScale ?? (Style == LabelStyle.Title ? gui.ActiveTheme.TitleFontSize : gui.ActiveTheme.FontSize);

    protected override Vector2 MeasureCore(Gui gui, Vector2 available) =>
        gui.MeasureText(Text, Size(gui), Wrap ? available.X : float.PositiveInfinity);

    protected internal override void Draw(Gui gui, IGuiCanvas canvas)
    {
        var color = Color ?? (Style == LabelStyle.Muted ? gui.ActiveTheme.TextMuted : gui.ActiveTheme.Text);
        // Alignment inside the bounds needs a box as wide as them; wrapping needs it too.
        var box = Wrap || TextAlign != TextAlign.Left ? Bounds.Width : float.PositiveInfinity;
        var x = TextAlign switch
        {
            TextAlign.Center => Bounds.Center.X,
            TextAlign.Right => Bounds.Right,
            // A text written from right to left starts at the right.
            _ when !Wrap && TextDirection.IsRightToLeft(Text) => Bounds.Right - gui.MeasureText(Text, Size(gui)).X,
            _ => Bounds.X,
        };
        canvas.DrawText(Text, new Vector2(x, Bounds.Y), Size(gui), gui.Fade(color, this), TextAlign, box);
    }
}

/// <summary>A push button. <see cref="Clicked"/> fires on a click, Enter, Space or a gamepad's A.</summary>
public class Button : Widget
{
    public Button() { }

    public Button(string text, Action? clicked = null)
    {
        Text = text;
        if (clicked is not null) Clicked += clicked;
    }

    public string Text { get; set; } = "";

    /// <summary>Draws in the accent colour, for the main action of a dialog or screen.</summary>
    public bool Primary { get; set; }

    /// <summary>Overrides the theme's button skin.</summary>
    public NineSlice? Skin { get; set; }

    public event Action? Clicked;

    public override bool Focusable => true;
    protected internal override bool HitTestVisible => true;

    protected override Vector2 MeasureCore(Gui gui, Vector2 available)
    {
        var theme = gui.ActiveTheme;
        var size = gui.MeasureText(Text, theme.FontSize) + theme.ControlPadding.Total;
        return new Vector2(size.X, MathF.Max(size.Y, theme.ControlHeight));
    }

    /// <summary>Fires <see cref="Clicked"/> as if the user had pressed the button.</summary>
    public void Click() => Clicked?.Invoke();

    protected internal override void Draw(Gui gui, IGuiCanvas canvas)
    {
        var theme = gui.ActiveTheme;
        var pressed = gui.IsPressed(this);
        var hovered = gui.IsHovered(this);
        Vector4 fill = Primary
            ? (pressed ? theme.Accent * new Vector4(0.85f, 0.85f, 0.85f, 1) : hovered ? theme.AccentHover : theme.Accent)
            : (pressed ? theme.ControlPressed : hovered ? theme.ControlHover : theme.Control);
        if ((Skin ?? theme.ButtonSkin) is { } skin) skin.Draw(canvas, Bounds, gui.Fade(fill * skin.Tint, this));
        else gui.DrawBox(canvas, Bounds, gui.Fade(fill, this), gui.Fade(Primary ? fill : theme.ControlBorder, this));
        var offset = pressed ? new Vector2(0, 1) : Vector2.Zero;
        var box = new Rect(Bounds.X + offset.X, Bounds.Y + offset.Y, Bounds.Width, Bounds.Height);
        DrawCenteredText(gui, canvas, Text, box, theme.FontSize, gui.Fade(Primary ? theme.TextOnAccent : theme.Text, this), TextAlign.Center);
    }

    protected internal override void OnPointerUp(Gui gui, Vector2 position, bool inside)
    {
        if (inside) Click();
    }

    protected internal override bool OnKey(Gui gui, GuiKey key, bool shift)
    {
        if (key is not (GuiKey.Accept or GuiKey.Space)) return false;
        Click();
        return true;
    }
}

/// <summary>A box with a check mark and a label. Clicking the box or the label flips <see cref="Checked"/>.</summary>
public class Checkbox : Widget
{
    public Checkbox() { }

    public Checkbox(string text, bool isChecked = false)
    {
        Text = text;
        Checked = isChecked;
    }

    public string Text { get; set; } = "";

    /// <summary>Setting it from code does not raise <see cref="ValueChanged"/>.</summary>
    public bool Checked { get; set; }

    /// <summary>Fires when the user flips the box.</summary>
    public event Action<bool>? ValueChanged;

    public override bool Focusable => true;
    protected internal override bool HitTestVisible => true;

    /// <summary>Width and height of the indicator.</summary>
    protected virtual Vector2 IndicatorSize(Theme theme) => new(theme.FontSize + 4);

    protected override Vector2 MeasureCore(Gui gui, Vector2 available)
    {
        var theme = gui.ActiveTheme;
        var indicator = IndicatorSize(theme);
        var text = Text.Length > 0 ? gui.MeasureText(Text, theme.FontSize) : Vector2.Zero;
        var gap = Text.Length > 0 ? theme.Spacing : 0;
        return new Vector2(indicator.X + gap + text.X, MathF.Max(MathF.Max(indicator.Y, text.Y), theme.ControlHeight));
    }

    public void Toggle()
    {
        Checked = !Checked;
        ValueChanged?.Invoke(Checked);
    }

    protected internal override void Draw(Gui gui, IGuiCanvas canvas)
    {
        var theme = gui.ActiveTheme;
        var size = IndicatorSize(theme);
        var indicator = new Rect(Bounds.X, Bounds.Y + (Bounds.Height - size.Y) / 2, size.X, size.Y);
        DrawIndicator(gui, canvas, indicator);
        if (Text.Length == 0) return;
        var label = new Rect(indicator.Right + theme.Spacing, Bounds.Y, MathF.Max(0, Bounds.Right - indicator.Right - theme.Spacing), Bounds.Height);
        DrawCenteredText(gui, canvas, Text, label, theme.FontSize, gui.Fade(theme.Text, this));
    }

    protected virtual void DrawIndicator(Gui gui, IGuiCanvas canvas, Rect box)
    {
        var theme = gui.ActiveTheme;
        var hovered = gui.IsHovered(this);
        if (Checked)
        {
            gui.DrawBox(canvas, box, gui.Fade(hovered ? theme.AccentHover : theme.Accent, this), default, theme.CornerRadius / 2);
            // A check mark from two strokes of small squares, which needs no glyph.
            var color = gui.Fade(theme.TextOnAccent, this);
            var s = box.Width;
            var dot = MathF.Max(2, s * 0.13f);
            DrawStroke(canvas, box.Position + new Vector2(s * 0.24f, s * 0.50f), box.Position + new Vector2(s * 0.42f, s * 0.68f), dot, color);
            DrawStroke(canvas, box.Position + new Vector2(s * 0.42f, s * 0.68f), box.Position + new Vector2(s * 0.76f, s * 0.30f), dot, color);
        }
        else gui.DrawBox(canvas, box, gui.Fade(theme.Field, this), gui.Fade(hovered ? theme.Accent : theme.ControlBorder, this), theme.CornerRadius / 2);
    }

    /// <summary>A thick line drawn as overlapping squares along it.</summary>
    private static void DrawStroke(IGuiCanvas canvas, Vector2 from, Vector2 to, float width, Vector4 color)
    {
        var steps = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(from, to) / (width * 0.35f)));
        for (var i = 0; i <= steps; i++)
        {
            var p = Vector2.Lerp(from, to, i / (float)steps);
            canvas.DrawRect(p - new Vector2(width / 2), new Vector2(width), color);
        }
    }

    protected internal override void OnPointerUp(Gui gui, Vector2 position, bool inside)
    {
        if (inside) Toggle();
    }

    protected internal override bool OnKey(Gui gui, GuiKey key, bool shift)
    {
        if (key is not (GuiKey.Accept or GuiKey.Space)) return false;
        Toggle();
        return true;
    }
}

/// <summary>A checkbox drawn as an on/off switch.</summary>
public class Toggle : Checkbox
{
    public Toggle() { }

    public Toggle(string text, bool isOn = false) : base(text, isOn) { }

    protected override Vector2 IndicatorSize(Theme theme) => new(theme.FontSize * 2.4f, theme.FontSize + 4);

    protected override void DrawIndicator(Gui gui, IGuiCanvas canvas, Rect box)
    {
        var theme = gui.ActiveTheme;
        var radius = box.Height / 2;
        var track = Checked ? (gui.IsHovered(this) ? theme.AccentHover : theme.Accent) : theme.Track;
        gui.DrawBox(canvas, box, gui.Fade(track, this), default, radius);
        var knob = box.Height - 6;
        var x = Checked ? box.Right - 3 - knob : box.X + 3;
        gui.DrawBox(canvas, new Rect(x, box.Y + 3, knob, knob), gui.Fade(new Vector4(1, 1, 1, 1), this), default, knob / 2);
    }
}

/// <summary>
/// Picks a number between <see cref="Min"/> and <see cref="Max"/> by dragging or with Left and Right.
/// A <see cref="Step"/> of 1 makes it an integer slider.
/// </summary>
public class Slider : Widget
{
    private float _value;

    public Slider() { }

    public Slider(float min, float max, float value, float step = 0)
    {
        Min = min;
        Max = max;
        Step = step;
        _value = Snap(value);
    }

    public float Min { get; set; }
    public float Max { get; set; } = 1;

    /// <summary>Values snap to multiples of this above <see cref="Min"/>; 0 is continuous.</summary>
    public float Step { get; set; }

    /// <summary>Change per Left or Right key; 0 uses <see cref="Step"/>, or a twentieth of the range when continuous.</summary>
    public float KeyStep { get; set; }

    /// <summary>Setting it from code clamps and snaps, and does not raise <see cref="ValueChanged"/>.</summary>
    public float Value
    {
        get => _value;
        set => _value = Snap(value);
    }

    public event Action<float>? ValueChanged;

    public override bool Focusable => true;
    protected internal override bool HitTestVisible => true;

    private float KnobSize(Theme theme) => theme.FontSize + 2;

    /// <summary>The horizontal span the knob centre moves along.</summary>
    private (float Start, float Length) Travel(Theme theme)
    {
        var knob = KnobSize(theme);
        return (Bounds.X + knob / 2, MathF.Max(0, Bounds.Width - knob));
    }

    /// <summary>The value clamped to the range and snapped to the step.</summary>
    public float Snap(float value)
    {
        var (lo, hi) = Min <= Max ? (Min, Max) : (Max, Min);
        value = Math.Clamp(value, lo, hi);
        if (Step > 0) value = MathF.Min(hi, lo + MathF.Round((value - lo) / Step) * Step);
        return value;
    }

    /// <summary>The value a pointer at <paramref name="x"/> selects, for the current bounds and theme.</summary>
    public float ValueAt(float x, Theme theme)
    {
        var (start, length) = Travel(theme);
        var t = length > 0 ? Math.Clamp((x - start) / length, 0, 1) : 0;
        return Snap(Min + t * (Max - Min));
    }

    /// <summary>Where the knob centre sits for the current value.</summary>
    public float PositionOf(float value, Theme theme)
    {
        var (start, length) = Travel(theme);
        var t = Max != Min ? (value - Min) / (Max - Min) : 0;
        return start + Math.Clamp(t, 0, 1) * length;
    }

    private void SetFromUser(float value)
    {
        value = Snap(value);
        if (value == _value) return;
        _value = value;
        ValueChanged?.Invoke(value);
    }

    protected override Vector2 MeasureCore(Gui gui, Vector2 available) => new(160, gui.ActiveTheme.ControlHeight);

    protected internal override void Draw(Gui gui, IGuiCanvas canvas)
    {
        var theme = gui.ActiveTheme;
        var knob = KnobSize(theme);
        var trackHeight = MathF.Max(4, knob / 4);
        var y = Bounds.Center.Y;
        var track = new Rect(Bounds.X, y - trackHeight / 2, Bounds.Width, trackHeight);
        var x = PositionOf(_value, theme);
        gui.DrawBox(canvas, track, gui.Fade(theme.Track, this), default, trackHeight / 2);
        gui.DrawBox(canvas, track with { Width = x - Bounds.X }, gui.Fade(theme.Accent, this), default, trackHeight / 2);
        var knobColor = gui.IsPressed(this) || gui.IsHovered(this) ? theme.AccentHover : theme.Accent;
        gui.DrawBox(canvas, new Rect(x - knob / 2, y - knob / 2, knob, knob), gui.Fade(new Vector4(1, 1, 1, 1), this),
            gui.Fade(knobColor, this), knob / 2);
    }

    protected internal override void OnPointerDown(Gui gui, Vector2 position) => SetFromUser(ValueAt(position.X, gui.ActiveTheme));

    protected internal override void OnPointerMove(Gui gui, Vector2 position) => SetFromUser(ValueAt(position.X, gui.ActiveTheme));

    protected internal override bool OnKey(Gui gui, GuiKey key, bool shift)
    {
        var step = KeyStep > 0 ? KeyStep : Step > 0 ? Step : (Max - Min) / 20;
        switch (key)
        {
            case GuiKey.Left: SetFromUser(_value - step); return true;
            case GuiKey.Right: SetFromUser(_value + step); return true;
            case GuiKey.Home: SetFromUser(Min); return true;
            case GuiKey.End: SetFromUser(Max); return true;
            default: return false;
        }
    }
}

/// <summary>A bar filled to <see cref="Value"/> (0..1), with optional text in the middle.</summary>
public class ProgressBar : Widget
{
    public float Value { get; set; }
    public string? Text { get; set; }

    protected override Vector2 MeasureCore(Gui gui, Vector2 available) => new(160, gui.ActiveTheme.FontSize + 8);

    protected internal override void Draw(Gui gui, IGuiCanvas canvas)
    {
        var theme = gui.ActiveTheme;
        var radius = MathF.Min(theme.CornerRadius, Bounds.Height / 2);
        gui.DrawBox(canvas, Bounds, gui.Fade(theme.Track, this), default, radius);
        var fill = Bounds.Width * Math.Clamp(Value, 0, 1);
        if (fill > 0)
        {
            canvas.PushClip(Bounds.Position, new Vector2(fill, Bounds.Height));
            gui.DrawBox(canvas, Bounds, gui.Fade(theme.Accent, this), default, radius);
            canvas.PopClip();
        }
        if (Text is { } text) DrawCenteredText(gui, canvas, text, Bounds, theme.SmallFontSize, gui.Fade(theme.Text, this), TextAlign.Center);
    }
}

/// <summary>A texture stretched over the widget. Sizes to the texture's pixels unless given a size.</summary>
public class Image : Widget
{
    public Image() { }

    public Image(Texture texture) => Texture = texture;

    public Texture? Texture { get; set; }
    public Vector4 Tint { get; set; } = Vector4.One;

    /// <summary>Part of the texture as (left, top, right, bottom) in 0..1.</summary>
    public Vector4 Uv { get; set; } = new(0, 0, 1, 1);

    protected override Vector2 MeasureCore(Gui gui, Vector2 available) =>
        Texture is { } t ? new Vector2(t.Width, t.Height) : Vector2.Zero;

    protected internal override void Draw(Gui gui, IGuiCanvas canvas)
    {
        if (Texture is { } texture) canvas.DrawImage(texture, Bounds.Position, Bounds.Size, gui.Fade(Tint, this), Uv);
    }
}

/// <summary>
/// A modal window: a title, a <see cref="Body"/> and a row of <see cref="Buttons"/>. Show it with
/// <see cref="Gui.ShowModal"/>; while it is up nothing under it gets input, and Cancel closes it.
/// </summary>
public class Dialog : Panel
{
    public Dialog(string title)
    {
        HorizontalAlign = Align.Center;
        VerticalAlign = Align.Center;
        var column = Add(new Stack { Spacing = 12 });
        Title = column.Add(new Label(title) { Style = LabelStyle.Title });
        Body = column.Add(new Stack());
        Buttons = column.Add(new Stack(Orientation.Horizontal) { HorizontalAlign = Align.End });
    }

    public Label Title { get; }
    public Stack Body { get; }
    public Stack Buttons { get; }

    /// <summary>Cancel (Escape, a gamepad's B) closes the dialog.</summary>
    public bool CloseOnCancel { get; set; } = true;

    /// <summary>Darkens what is behind the dialog with the theme's overlay colour.</summary>
    public bool DimsScreen { get; set; } = true;

    /// <summary>The dialog reads the sticks of the gamepads itself, so only the D-pad moves the focus.</summary>
    internal bool TakesSticks { get; init; }

    public event Action? Closed;

    internal Widget? ReturnFocus { get; set; }

    internal void RaiseClosed() => Closed?.Invoke();
}
