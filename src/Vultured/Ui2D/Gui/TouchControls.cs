using System.Numerics;

namespace Vultured.Ui;

/// <summary>
/// An on-screen control that input actions read by its name, as <c>Touch/Stick:Name</c> or <c>Touch/Button:Name</c>. Each
/// takes a finger of its own, so several work at once, and the left mouse button works them too.
/// </summary>
public abstract class TouchControl : Widget
{
    /// <summary>The name a binding uses.</summary>
    public string Control { get; set; } = "";

    /// <summary>Shows it only where there is a touch screen, so a game can keep its controls in every build.</summary>
    public bool TouchOnly { get; set; }

    /// <summary>Whether a finger is on it.</summary>
    public bool Held { get; private set; }

    /// <summary>The direction of a stick, X to the right and Y up, or 1 in X while a button is held.</summary>
    public Vector2 Value { get; private set; }

    internal bool Shown { get; set; } = true;
    protected internal override bool HitTestVisible => Shown;

    protected abstract Vector2 Read(Vector2 position);

    internal void Hold(Vector2 position) => (Held, Value) = (true, Read(position));
    internal void Release() => (Held, Value) = (false, Vector2.Zero);

    protected override Vector2 MeasureCore(Gui gui, Vector2 available) => new(DefaultSize);
    protected abstract float DefaultSize { get; }

    private protected static void DrawDisc(Gui gui, IGuiCanvas canvas, Vector2 center, float radius, Vector4 fill, Vector4 border) =>
        gui.DrawBox(canvas, new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2), fill, border, radius);
}

/// <summary>A round stick for a thumb. It stays centred where the layout puts it and reaches full deflection at its rim.</summary>
public sealed class TouchStick : TouchControl
{
    protected override float DefaultSize => 140;

    private float Radius => MathF.Min(Bounds.Width, Bounds.Height) / 2;

    protected override Vector2 Read(Vector2 position)
    {
        if (Radius <= 0) return Vector2.Zero;
        var offset = (position - Bounds.Center) / MathF.Max(Radius, Vector2.Distance(position, Bounds.Center));
        return new(offset.X, -offset.Y);
    }

    protected internal override void Draw(Gui gui, IGuiCanvas canvas)
    {
        if (!Shown) return;
        var theme = gui.ActiveTheme;
        DrawDisc(gui, canvas, Bounds.Center, Radius, gui.Fade(theme.Panel with { W = 0.45f }, this), gui.Fade(theme.ControlBorder, this));
        var knob = Radius * 0.42f;
        var center = Bounds.Center + new Vector2(Value.X, -Value.Y) * (Radius - knob);
        DrawDisc(gui, canvas, center, knob, gui.Fade(Held ? theme.Accent : theme.Control, this), gui.Fade(theme.ControlBorder, this));
    }
}

/// <summary>A round button for a thumb, held as long as its finger stays down.</summary>
public sealed class TouchButton : TouchControl
{
    public string Text { get; set; } = "";
    protected override float DefaultSize => 76;
    protected override Vector2 Read(Vector2 position) => Vector2.UnitX;

    protected internal override void Draw(Gui gui, IGuiCanvas canvas)
    {
        if (!Shown) return;
        var theme = gui.ActiveTheme;
        DrawDisc(gui, canvas, Bounds.Center, MathF.Min(Bounds.Width, Bounds.Height) / 2,
            gui.Fade(Held ? theme.Accent : theme.Control with { W = 0.75f }, this), gui.Fade(theme.ControlBorder, this));
        DrawCenteredText(gui, canvas, Text, Bounds, theme.FontSize, gui.Fade(Held ? theme.TextOnAccent : theme.Text, this), TextAlign.Center);
    }
}
