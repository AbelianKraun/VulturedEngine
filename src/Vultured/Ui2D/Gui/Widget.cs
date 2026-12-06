using System.Numerics;

namespace Vultured.Ui;

/// <summary>
/// A node of the retained widget tree. Each frame <see cref="Gui"/> lays the tree out in two passes,
/// <see cref="Measure"/> (how big each widget wants to be) and <see cref="Arrange"/> (where it goes),
/// then routes input events and draws it. Sizes are logical units.
/// </summary>
public abstract class Widget
{
    private static readonly Widget[] NoChildren = [];

    public Widget? Parent { get; internal set; }

    /// <summary>Where the widget was placed by the last layout, without its margin.</summary>
    public Rect Bounds { get; private set; }

    /// <summary>Size the widget asked for in the last measure, including its margin.</summary>
    public Vector2 DesiredSize { get; private set; }

    /// <summary>Space kept free around the widget. With alignment, it is the offset from an anchored edge.</summary>
    public Thickness Margin { get; set; }

    /// <summary>Fixed width; NaN (the default) sizes to content.</summary>
    public float Width { get; set; } = float.NaN;

    /// <summary>Fixed height; NaN (the default) sizes to content.</summary>
    public float Height { get; set; } = float.NaN;

    public Vector2 MinSize { get; set; }

    public Align HorizontalAlign { get; set; } = Align.Stretch;
    public Align VerticalAlign { get; set; } = Align.Stretch;

    /// <summary>Share of a <see cref="Stack"/>'s leftover length this widget takes; 0 keeps its measured length.</summary>
    public float Grow { get; set; }

    /// <summary>Hidden widgets take no space, draw nothing and get no input.</summary>
    public bool Visible { get; set; } = true;

    /// <summary>Disabled widgets draw faded and ignore input; so do all their descendants.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Text shown in a small box after the pointer rests on the widget.</summary>
    public string? Tooltip { get; set; }

    public bool IsEnabled => Enabled && (Parent?.IsEnabled ?? true);

    public virtual IReadOnlyList<Widget> Children => NoChildren;

    /// <summary>Can take keyboard and gamepad focus (when also visible and enabled).</summary>
    public virtual bool Focusable => false;

    /// <summary>Receives pointer events and hides what is under it from the pointer.</summary>
    protected internal virtual bool HitTestVisible => false;

    /// <summary>Children outside <see cref="Bounds"/> are neither drawn nor hit (scroll views).</summary>
    protected virtual bool ClipsChildren => false;

    /// <summary>Computes <see cref="DesiredSize"/> given the space the parent offers, margin included.</summary>
    public Vector2 Measure(Gui gui, Vector2 available)
    {
        if (!Visible) return DesiredSize = Vector2.Zero;
        var inner = Vector2.Max(available - Margin.Total, Vector2.Zero);
        if (!float.IsNaN(Width)) inner.X = Width;
        if (!float.IsNaN(Height)) inner.Y = Height;
        var size = MeasureCore(gui, inner);
        if (!float.IsNaN(Width)) size.X = Width;
        if (!float.IsNaN(Height)) size.Y = Height;
        return DesiredSize = Vector2.Max(size, MinSize) + Margin.Total;
    }

    /// <summary>The content size the widget wants, without margin, for the space it is offered.</summary>
    protected abstract Vector2 MeasureCore(Gui gui, Vector2 available);

    /// <summary>Places the widget inside <paramref name="slot"/> by its margin and alignment, then its children.</summary>
    public void Arrange(Rect slot)
    {
        if (!Visible) return;
        var area = slot.Deflate(Margin);
        var wanted = DesiredSize - Margin.Total;
        var (x, width) = Place(area.X, area.Width, wanted.X, HorizontalAlign, Width);
        var (y, height) = Place(area.Y, area.Height, wanted.Y, VerticalAlign, Height);
        Bounds = new Rect(x, y, width, height);
        ArrangeCore(Bounds);
    }

    private static (float Start, float Length) Place(float start, float space, float wanted, Align align, float fixedLength)
    {
        var length = align == Align.Stretch && float.IsNaN(fixedLength) ? space : MathF.Min(wanted, space);
        return align switch
        {
            Align.Center => (start + (space - length) / 2, length),
            Align.End => (start + space - length, length),
            _ => (start, length),
        };
    }

    /// <summary>Arranges children inside the widget's final bounds.</summary>
    protected virtual void ArrangeCore(Rect bounds) { }

    /// <summary>Draws the widget and its children.</summary>
    protected internal virtual void Draw(Gui gui, IGuiCanvas canvas) { }

    /// <summary>The deepest visible widget at <paramref name="point"/> that takes pointer input, or null.</summary>
    internal Widget? HitTest(Vector2 point)
    {
        if (!Visible) return null;
        var inside = Bounds.Contains(point);
        if (ClipsChildren && !inside) return null;
        var children = Children;
        for (var i = children.Count - 1; i >= 0; i--)
            if (children[i].HitTest(point) is { } hit) return hit;
        return HitTestVisible && inside ? this : null;
    }

    /// <summary>The primary button went down on this widget, which now receives all pointer events until it goes up.</summary>
    protected internal virtual void OnPointerDown(Gui gui, Vector2 position) { }

    /// <summary>The pointer moved while this widget holds the capture.</summary>
    protected internal virtual void OnPointerMove(Gui gui, Vector2 position) { }

    /// <summary>The button went up. <paramref name="inside"/> is true when the pointer is still on this widget: a click.</summary>
    protected internal virtual void OnPointerUp(Gui gui, Vector2 position, bool inside) { }

    /// <summary>The wheel turned over this widget or a descendant. Returns true when it used the wheel.</summary>
    protected internal virtual bool OnWheel(Gui gui, float amount) => false;

    /// <summary>A key while focused. Returns true when handled; unhandled navigation keys move the focus.</summary>
    protected internal virtual bool OnKey(Gui gui, GuiKey key, bool shift) => false;

    /// <summary>A typed character while focused.</summary>
    protected internal virtual void OnText(Gui gui, char character) { }

    /// <summary>Focus moved away from this widget.</summary>
    protected internal virtual void OnFocusLost(Gui gui) { }

    /// <summary>Draws text vertically centred in <paramref name="box"/>.</summary>
    protected static void DrawCenteredText(Gui gui, IGuiCanvas canvas, string text, Rect box, float size, Vector4 color,
        TextAlign align = TextAlign.Left)
    {
        var y = box.Y + (box.Height - gui.LineHeight(size)) / 2;
        var x = align switch
        {
            TextAlign.Center => box.Center.X,
            TextAlign.Right => box.Right,
            _ => box.X,
        };
        canvas.DrawText(text, new Vector2(x, y), size, color, align);
    }
}

/// <summary>A widget with a list of children.</summary>
public abstract class Container : Widget
{
    private readonly List<Widget> _children = [];

    public override IReadOnlyList<Widget> Children => _children;

    /// <summary>Adds a child at the end and returns it.</summary>
    public T Add<T>(T child) where T : Widget
    {
        if (child.Parent is not null) throw new InvalidOperationException("The widget already has a parent.");
        child.Parent = this;
        _children.Add(child);
        return child;
    }

    public void Remove(Widget child)
    {
        if (_children.Remove(child)) child.Parent = null;
    }

    public void Clear()
    {
        foreach (var child in _children) child.Parent = null;
        _children.Clear();
    }

    protected internal override void Draw(Gui gui, IGuiCanvas canvas)
    {
        DrawBackground(gui, canvas);
        foreach (var child in _children)
            if (child.Visible) child.Draw(gui, canvas);
    }

    protected virtual void DrawBackground(Gui gui, IGuiCanvas canvas) { }
}
