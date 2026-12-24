using System.Numerics;

namespace Vultured.Editor;

/// <summary>
/// The Rect tool's rectangle: the selection's extent on the plane of the gizmo axes that faces the camera most. Points on
/// it are (a, b) coordinates along <see cref="AxisA"/> and <see cref="AxisB"/>; handles are named by the side of each
/// axis they sit on, −1, 0 (the middle) or +1.
/// </summary>
internal readonly record struct GizmoRect(Vector3 AxisA, Vector3 AxisB, Vector3 Normal, float Depth, Vector2 Min, Vector2 Max)
{
    /// <summary>The smallest side, so a flat or single-point selection still gets handles to grab.</summary>
    public const float MinimumSize = 0.1f;

    public Plane Plane => new(Normal, -Depth);

    public Vector3 Point(Vector2 coordinates) => Normal * Depth + AxisA * coordinates.X + AxisB * coordinates.Y;

    public Vector2 Coordinates(Vector3 point) => new(Vector3.Dot(point, AxisA), Vector3.Dot(point, AxisB));

    /// <summary>The handle on side <paramref name="a"/> of the first axis and <paramref name="b"/> of the second; (0, 0) is the centre.</summary>
    public Vector2 Handle(int a, int b) => new(Side(Min.X, Max.X, a), Side(Min.Y, Max.Y, b));

    private static float Side(float min, float max, int side) => side < 0 ? min : side > 0 ? max : (min + max) * 0.5f;

    /// <summary>Fits a rectangle around <paramref name="points"/> on the plane of <paramref name="frame"/>'s axes that faces <paramref name="viewForward"/>.</summary>
    public static GizmoRect Fit(IReadOnlyCollection<Vector3> points, Quaternion frame, Vector3 viewForward, float smallest = MinimumSize)
    {
        Vector3[] axes = [Vector3.Transform(Vector3.UnitX, frame), Vector3.Transform(Vector3.UnitY, frame), Vector3.Transform(Vector3.UnitZ, frame)];
        var normal = Enumerable.Range(0, 3).MaxBy(index => MathF.Abs(Vector3.Dot(axes[index], viewForward)));
        var a = axes[(normal + 1) % 3];
        var b = axes[(normal + 2) % 3];
        // The axis across the screen first, the one up the screen second.
        if (normal != 2) (a, b) = (b, a);
        var min = new Vector2(float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity);
        float near = float.PositiveInfinity, far = float.NegativeInfinity;
        foreach (var point in points)
        {
            var coordinates = new Vector2(Vector3.Dot(point, a), Vector3.Dot(point, b));
            min = Vector2.Min(min, coordinates);
            max = Vector2.Max(max, coordinates);
            var depth = Vector3.Dot(point, axes[normal]);
            near = MathF.Min(near, depth);
            far = MathF.Max(far, depth);
        }
        var grow = Vector2.Max(Vector2.Zero, new Vector2(smallest) - (max - min)) * 0.5f;
        return new(a, b, axes[normal], (near + far) * 0.5f, min - grow, max + grow);
    }

    /// <summary>
    /// Dragging handle (<paramref name="a"/>, <paramref name="b"/>) to <paramref name="to"/>: the opposite handle stays put
    /// (the anchor, in world space) and each side the handle touches stretches by the returned factor. Sides do not flip.
    /// </summary>
    public (Vector3 Anchor, float FactorA, float FactorB) Resize(int a, int b, Vector2 to)
    {
        var anchor = Handle(-a, -b);
        var handle = Handle(a, b);
        return (Point(anchor), Factor(a, anchor.X, handle.X, to.X), Factor(b, anchor.Y, handle.Y, to.Y));

        static float Factor(int side, float anchor, float start, float to) =>
            side == 0 || MathF.Abs(start - anchor) < 1e-6f ? 1 : MathF.Max(0.01f, (to - anchor) / (start - anchor));
    }
}
