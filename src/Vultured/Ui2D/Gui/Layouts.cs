using System.Numerics;

namespace Vultured.Ui;

/// <summary>
/// Children laid over each other inside the padding, each placed by its own alignment and margin:
/// the way to anchor widgets to edges, corners or the centre. Draws a box unless <see cref="Background"/> is off.
/// </summary>
public class Panel : Container
{
    /// <summary>Draws the panel box (theme colours, or <see cref="Skin"/>) and blocks the pointer from what is under it.</summary>
    public bool Background { get; set; } = true;

    /// <summary>Uses the shared screen-space backdrop and a translucent theme tint.</summary>
    public bool BackgroundBlur { get; set; }

    /// <summary>Overrides the theme's panel skin, e.g. a nine-slice image.</summary>
    public NineSlice? Skin { get; set; }

    /// <summary>Null uses the theme's panel padding when the panel has a background, and none when it has not.</summary>
    public Thickness? Padding { get; set; }

    protected internal override bool HitTestVisible => Background;

    private Thickness _padding; // Resolved in measure, used in arrange.

    protected Thickness ContentPadding(Gui gui) => Padding ?? (Background ? gui.ActiveTheme.PanelPadding : default);

    protected override Vector2 MeasureCore(Gui gui, Vector2 available)
    {
        var padding = _padding = ContentPadding(gui);
        var inner = Vector2.Max(available - padding.Total, Vector2.Zero);
        var size = Vector2.Zero;
        foreach (var child in Children) size = Vector2.Max(size, child.Measure(gui, inner));
        return size + padding.Total;
    }

    protected override void ArrangeCore(Rect bounds)
    {
        foreach (var child in Children) child.Arrange(bounds.Deflate(_padding));
    }

    protected override void DrawBackground(Gui gui, IGuiCanvas canvas)
    {
        if (!Background) return;
        var theme = gui.ActiveTheme;
        if (BackgroundBlur)
        {
            var position = new Vector2(Bounds.X, Bounds.Y);
            var size = new Vector2(Bounds.Width, Bounds.Height);
            canvas.DrawBlurredBackground(position, size, gui.Fade(Vector4.One, this).W);
            var tint = theme.Panel;
            tint.W *= 0.6f;
            canvas.DrawRect(position, size, gui.Fade(tint, this));
            return;
        }
        if ((Skin ?? theme.PanelSkin) is { } skin) skin.Draw(canvas, Bounds, gui.Fade(skin.Tint, this));
        else gui.DrawBox(canvas, Bounds, gui.Fade(theme.Panel, this), gui.Fade(theme.PanelBorder, this));
    }
}

/// <summary>Children one after another, top to bottom or left to right, with spacing between them.</summary>
public class Stack : Container
{
    public Orientation Orientation { get; set; } = Orientation.Vertical;

    /// <summary>Null uses the theme's spacing.</summary>
    public float? Spacing { get; set; }

    public Thickness Padding { get; set; }

    private float _spacing;

    public Stack() { }

    public Stack(Orientation orientation) => Orientation = orientation;

    private bool Vertical => Orientation == Orientation.Vertical;
    private float Main(Vector2 v) => Vertical ? v.Y : v.X;
    private float Cross(Vector2 v) => Vertical ? v.X : v.Y;
    private Vector2 Compose(float main, float cross) => Vertical ? new Vector2(cross, main) : new Vector2(main, cross);

    protected override Vector2 MeasureCore(Gui gui, Vector2 available)
    {
        _spacing = Spacing ?? gui.ActiveTheme.Spacing;
        var inner = Vector2.Max(available - Padding.Total, Vector2.Zero);
        // Children get the full cross length and unlimited main length.
        var offer = Compose(float.PositiveInfinity, Cross(inner));
        float main = 0, cross = 0;
        var count = 0;
        foreach (var child in Children)
        {
            if (!child.Visible) continue;
            var size = child.Measure(gui, offer);
            main += Main(size);
            cross = MathF.Max(cross, Cross(size));
            count++;
        }
        if (count > 1) main += _spacing * (count - 1);
        return Compose(main, cross) + Padding.Total;
    }

    protected override void ArrangeCore(Rect bounds)
    {
        var inner = bounds.Deflate(Padding);
        float used = 0, grow = 0;
        var count = 0;
        foreach (var child in Children)
        {
            if (!child.Visible) continue;
            used += Main(child.DesiredSize);
            grow += child.Grow;
            count++;
        }
        if (count > 1) used += _spacing * (count - 1);
        var leftover = MathF.Max(0, Main(inner.Size) - used);

        var position = Main(inner.Position);
        foreach (var child in Children)
        {
            if (!child.Visible) continue;
            var length = Main(child.DesiredSize) + (grow > 0 ? leftover * child.Grow / grow : 0);
            var slot = Vertical
                ? new Rect(inner.X, position, inner.Width, length)
                : new Rect(position, inner.Y, length, inner.Height);
            child.Arrange(slot);
            position += length + _spacing;
        }
    }
}

/// <summary>
/// Children in rows of <see cref="Columns"/> cells, filled left to right. Each column is as wide as its widest
/// cell and each row as tall as its tallest; extra width goes to <see cref="StretchColumn"/>, or to all columns equally.
/// </summary>
public class Grid : Container
{
    public int Columns { get; set; } = 2;

    /// <summary>Null uses the theme's spacing.</summary>
    public float? ColumnSpacing { get; set; }
    public float? RowSpacing { get; set; }

    /// <summary>Column that takes the extra width; null shares it among all columns.</summary>
    public int? StretchColumn { get; set; }

    private float[] _widths = [];
    private float[] _heights = [];
    private float _columnSpacing, _rowSpacing;

    public Grid() { }

    public Grid(int columns) => Columns = columns;

    protected override Vector2 MeasureCore(Gui gui, Vector2 available)
    {
        if (Columns < 1) throw new InvalidOperationException("A grid needs at least one column.");
        _columnSpacing = ColumnSpacing ?? gui.ActiveTheme.Spacing;
        _rowSpacing = RowSpacing ?? gui.ActiveTheme.Spacing;
        var visible = Children.Where(c => c.Visible).ToList();
        var rows = (visible.Count + Columns - 1) / Columns;
        _widths = new float[Columns];
        _heights = new float[rows];
        for (var i = 0; i < visible.Count; i++)
        {
            var size = visible[i].Measure(gui, new Vector2(float.PositiveInfinity, float.PositiveInfinity));
            _widths[i % Columns] = MathF.Max(_widths[i % Columns], size.X);
            _heights[i / Columns] = MathF.Max(_heights[i / Columns], size.Y);
        }
        return new Vector2(_widths.Sum() + _columnSpacing * (Columns - 1),
            _heights.Sum() + _rowSpacing * Math.Max(0, rows - 1));
    }

    protected override void ArrangeCore(Rect bounds)
    {
        var widths = (float[])_widths.Clone();
        var extra = bounds.Width - (widths.Sum() + _columnSpacing * (Columns - 1));
        if (extra > 0)
        {
            if (StretchColumn is { } stretch && stretch >= 0 && stretch < Columns) widths[stretch] += extra;
            else for (var c = 0; c < Columns; c++) widths[c] += extra / Columns;
        }

        var visible = Children.Where(c => c.Visible).ToList();
        var y = bounds.Y;
        for (var row = 0; row < _heights.Length; row++)
        {
            var x = bounds.X;
            for (var column = 0; column < Columns; column++)
            {
                var index = row * Columns + column;
                if (index >= visible.Count) break;
                visible[index].Arrange(new Rect(x, y, widths[column], _heights[row]));
                x += widths[column] + _columnSpacing;
            }
            y += _heights[row] + _rowSpacing;
        }
    }
}

/// <summary>
/// Shows a part of a taller child, clipped to its bounds, with a scroll bar. The wheel and dragging the bar scroll;
/// focusing a widget inside scrolls it into view. Give it a <see cref="Widget.Height"/> or let a parent stretch it.
/// </summary>
public class ScrollView : Container
{
    private float _offset;
    private float _contentHeight;
    private float _barWidth;
    private float? _dragStart; // Pointer Y minus thumb top, while dragging the thumb.

    /// <summary>How far the content is scrolled, in logical units from its top.</summary>
    public float Offset
    {
        get => _offset;
        set => _offset = Math.Clamp(value, 0, MaxOffset);
    }

    public float MaxOffset => MathF.Max(0, _contentHeight - Bounds.Height);

    /// <summary>The pointer holds the thumb of the scroll bar.</summary>
    internal bool BarHeld => _dragStart is not null;

    /// <summary>Logical units scrolled per wheel step.</summary>
    public float WheelStep { get; set; } = 48;

    public Widget? Content => Children.Count > 0 ? Children[0] : null;

    protected internal override bool HitTestVisible => true;
    protected override bool ClipsChildren => true;

    protected override Vector2 MeasureCore(Gui gui, Vector2 available)
    {
        _barWidth = gui.ActiveTheme.ScrollBarWidth;
        if (Content is not { } content) return Vector2.Zero;
        var size = content.Measure(gui, new Vector2(MathF.Max(0, available.X - _barWidth), float.PositiveInfinity));
        _contentHeight = size.Y;
        return new Vector2(size.X + _barWidth, MathF.Min(size.Y, available.Y));
    }

    protected override void ArrangeCore(Rect bounds)
    {
        _offset = Math.Clamp(_offset, 0, MaxOffset);
        Content?.Arrange(new Rect(bounds.X, bounds.Y - _offset, MathF.Max(0, bounds.Width - _barWidth), _contentHeight));
    }

    /// <summary>The scroll bar's thumb, or null when everything fits.</summary>
    private Rect? Thumb()
    {
        if (MaxOffset <= 0) return null;
        var length = MathF.Max(24, Bounds.Height * Bounds.Height / _contentHeight);
        var top = Bounds.Y + (Bounds.Height - length) * (_offset / MaxOffset);
        return new Rect(Bounds.Right - _barWidth, top, _barWidth, length);
    }

    protected internal override void Draw(Gui gui, IGuiCanvas canvas)
    {
        canvas.PushClip(Bounds.Position, Bounds.Size);
        base.Draw(gui, canvas);
        canvas.PopClip();
        if (Thumb() is not { } thumb) return;
        var theme = gui.ActiveTheme;
        canvas.DrawRect(new Vector2(thumb.X, Bounds.Y), new Vector2(thumb.Width, Bounds.Height), gui.Fade(theme.Track with { W = theme.Track.W * 0.5f }, this));
        gui.DrawBox(canvas, thumb.Deflate(new Thickness(1, 0)), gui.Fade(_dragStart is null ? theme.ControlBorder : theme.Accent, this), default, MathF.Min(theme.CornerRadius, thumb.Width / 2));
    }

    protected internal override bool OnWheel(Gui gui, float amount)
    {
        if (MaxOffset <= 0) return false;
        Offset -= amount * WheelStep;
        return true;
    }

    protected internal override void OnPointerDown(Gui gui, Vector2 position)
    {
        if (Thumb() is not { } thumb || position.X < thumb.X) return;
        if (!thumb.Contains(position))
        {
            // A click on the track jumps so the thumb is centred under the pointer.
            Offset = (position.Y - Bounds.Y - thumb.Height / 2) / (Bounds.Height - thumb.Height) * MaxOffset;
            thumb = Thumb()!.Value;
        }
        _dragStart = position.Y - thumb.Y;
    }

    protected internal override void OnPointerMove(Gui gui, Vector2 position)
    {
        if (_dragStart is not { } grab || Thumb() is not { } thumb) return;
        Offset = (position.Y - grab - Bounds.Y) / (Bounds.Height - thumb.Height) * MaxOffset;
    }

    protected internal override void OnPointerUp(Gui gui, Vector2 position, bool inside) => _dragStart = null;

    /// <summary>Scrolls the least distance that brings <paramref name="area"/> (screen coordinates) fully into view.</summary>
    public void ScrollIntoView(Rect area)
    {
        if (area.Y < Bounds.Y) Offset -= Bounds.Y - area.Y;
        else if (area.Bottom > Bounds.Bottom) Offset += MathF.Min(area.Bottom - Bounds.Bottom, area.Y - Bounds.Y);
    }
}
