using System.Numerics;

namespace Vultured.Ui;

/// <summary>An axis-aligned rectangle in logical units, origin top left, Y down.</summary>
public readonly record struct Rect(float X, float Y, float Width, float Height)
{
    public Vector2 Position => new(X, Y);
    public Vector2 Size => new(Width, Height);
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public Vector2 Center => new(X + Width / 2, Y + Height / 2);

    public static Rect FromMinMax(Vector2 min, Vector2 max) => new(min.X, min.Y, max.X - min.X, max.Y - min.Y);

    /// <summary>True for points on the left and top edges, false on the right and bottom ones, so adjacent rectangles never both contain a point.</summary>
    public bool Contains(Vector2 point) => point.X >= X && point.Y >= Y && point.X < Right && point.Y < Bottom;

    /// <summary>The rectangle shrunk by <paramref name="t"/> on each side, never below zero size.</summary>
    public Rect Deflate(Thickness t) =>
        new(X + t.Left, Y + t.Top, MathF.Max(0, Width - t.Horizontal), MathF.Max(0, Height - t.Vertical));

    public Rect Inflate(float amount) => new(X - amount, Y - amount, Width + amount * 2, Height + amount * 2);
}

/// <summary>Space around the four sides of a box: margins, paddings, and nine-slice borders.</summary>
public readonly record struct Thickness(float Left, float Top, float Right, float Bottom)
{
    public Thickness(float all) : this(all, all, all, all) { }
    public Thickness(float horizontal, float vertical) : this(horizontal, vertical, horizontal, vertical) { }

    public float Horizontal => Left + Right;
    public float Vertical => Top + Bottom;
    public Vector2 Total => new(Horizontal, Vertical);

    public static Thickness operator *(Thickness t, float s) => new(t.Left * s, t.Top * s, t.Right * s, t.Bottom * s);
}

/// <summary>
/// Where a widget sits inside the space its parent gives it. <see cref="Stretch"/> fills the space;
/// the others keep the widget's measured size and pin it to the start, middle or end. Inside a
/// <see cref="Panel"/> (the screen root included) this anchors a widget to an edge, a corner or the centre.
/// </summary>
public enum Align { Stretch, Start, Center, End }

public enum Orientation { Vertical, Horizontal }
