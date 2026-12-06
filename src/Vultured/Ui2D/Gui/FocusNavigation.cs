using System.Numerics;

namespace Vultured.Ui;

/// <summary>Finds which widget gets the focus next, in tab order or by direction. Pure: works on laid-out bounds.</summary>
public static class FocusNavigation
{
    /// <summary>Visible, enabled, focusable widgets under <paramref name="scope"/> in tab order (depth first, children in order).</summary>
    public static List<Widget> Focusables(Widget scope)
    {
        var result = new List<Widget>();
        Collect(scope, result);
        return result;
    }

    private static void Collect(Widget widget, List<Widget> result)
    {
        if (!widget.Visible || !widget.Enabled) return;
        if (widget.Focusable) result.Add(widget);
        foreach (var child in widget.Children) Collect(child, result);
    }

    /// <summary>The next (or previous) widget in tab order, wrapping around. From no focus, the first (or last).</summary>
    public static Widget? Step(IReadOnlyList<Widget> order, Widget? current, bool forward)
    {
        if (order.Count == 0) return null;
        var index = current is null ? -1 : IndexOf(order, current);
        if (index < 0) return forward ? order[0] : order[^1];
        return order[(index + (forward ? 1 : -1) + order.Count) % order.Count];
    }

    private static int IndexOf(IReadOnlyList<Widget> order, Widget widget)
    {
        for (var i = 0; i < order.Count; i++)
            if (order[i] == widget) return i;
        return -1;
    }

    /// <summary>
    /// The nearest widget in a direction (Up, Down, Left or Right) from <paramref name="current"/>, or null when there
    /// is none. Candidates must lie beyond the current widget's centre in that direction. Distance along the direction
    /// counts once and the sideways gap between the two boxes twice, so a widget straight ahead beats a closer one
    /// off to the side; ties go to the smaller offset between centres.
    /// </summary>
    public static Widget? Spatial(IReadOnlyList<Widget> order, Widget current, GuiKey direction)
    {
        var axis = direction switch
        {
            GuiKey.Up => -Vector2.UnitY,
            GuiKey.Down => Vector2.UnitY,
            GuiKey.Left => -Vector2.UnitX,
            GuiKey.Right => Vector2.UnitX,
            _ => throw new ArgumentOutOfRangeException(nameof(direction), "Only Up, Down, Left and Right have a direction."),
        };
        var from = current.Bounds;
        Widget? best = null;
        var bestScore = float.PositiveInfinity;
        foreach (var candidate in order)
        {
            if (candidate == current) continue;
            var to = candidate.Bounds;
            var delta = to.Center - from.Center;
            var along = Vector2.Dot(delta, axis);
            if (along <= 0.5f) continue;
            var sidewaysGap = axis.X != 0
                ? Gap(from.Y, from.Bottom, to.Y, to.Bottom)
                : Gap(from.X, from.Right, to.X, to.Right);
            var centreOffset = MathF.Abs(axis.X != 0 ? delta.Y : delta.X);
            var score = along + 2 * sidewaysGap + 0.01f * centreOffset;
            if (score < bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }
        return best;
    }

    /// <summary>Distance between two ranges on a line, 0 when they overlap.</summary>
    private static float Gap(float aStart, float aEnd, float bStart, float bEnd) =>
        MathF.Max(0, MathF.Max(aStart - bEnd, bStart - aEnd));
}
