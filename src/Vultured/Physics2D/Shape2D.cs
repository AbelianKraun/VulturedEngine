using System.Numerics;

namespace Vultured.Physics2D;

/// <summary>
/// The outline of a <see cref="Collider2D"/> or of a query, around its own origin. Lengths are metres in the XY plane.
/// </summary>
public abstract record Shape2D
{
    private Shape2D() { }

    public sealed record Box(Vector2 Size) : Shape2D;
    public sealed record Circle(float Radius) : Shape2D;

    /// <summary>An upright capsule. <paramref name="Height"/> includes both round ends.</summary>
    public sealed record Capsule(float Radius, float Height) : Shape2D;

    /// <summary>A filled outline of 3 or more corners in either order, which may bend inwards but not cross itself.</summary>
    public sealed record Polygon(Vector2[] Points) : Shape2D;

    /// <summary>
    /// A line through the points, without an inside: ground, walls and slopes. Things slide over its joints without
    /// catching. With <paramref name="Loop"/> the last point joins the first.
    /// </summary>
    public sealed record Edge(Vector2[] Points, bool Loop = false) : Shape2D;

    internal const int MaxPoints = 1024;

    /// <summary>What is wrong with the shape, or null.</summary>
    internal string? Problem => this switch
    {
        Box box => Positive(box.Size.X) && Positive(box.Size.Y) ? null : "A box needs a positive size.",
        Circle circle => Positive(circle.Radius) ? null : "A circle needs a positive radius.",
        Capsule capsule => !Positive(capsule.Radius) || !Positive(capsule.Height) ? "A capsule needs a positive radius and height."
            : capsule.Height < 2 * capsule.Radius - 1e-5f ? "A capsule is at least twice as high as its radius." : null,
        Polygon polygon => Outline2D.Problem(polygon.Points),
        Edge edge => edge.Points is not { Length: >= 2 and <= MaxPoints } ? $"An edge has 2 to {MaxPoints} points."
            : edge.Loop && edge.Points.Length < 3 ? "A closed edge needs 3 points."
            : !edge.Points.All(Math2D.IsFinite) ? "The points must be finite." : null,
        _ => "Unknown shape.",
    };

    private static bool Positive(float value) => value >= 1e-4f && float.IsFinite(value);

    internal void Validate()
    {
        if (Problem is { } problem) throw new ArgumentException(problem);
    }

    /// <summary>The convex pieces, and for the pieces of an edge how they join.</summary>
    internal IEnumerable<(Hull2D Hull, ChainLink? Link)> Pieces()
    {
        switch (this)
        {
            case Box { Size: var size }:
                var half = size / 2;
                yield return (new([-half, new(half.X, -half.Y), half, new(-half.X, half.Y)]), null);
                break;
            case Circle circle:
                yield return (new([Vector2.Zero], circle.Radius), null);
                break;
            case Capsule capsule:
                var reach = capsule.Height / 2 - capsule.Radius;
                yield return (reach < 1e-4f ? new([Vector2.Zero], capsule.Radius) : new([new(0, -reach), new(0, reach)], capsule.Radius), null);
                break;
            case Polygon polygon:
                foreach (var piece in Outline2D.Convex(polygon.Points)) yield return (new(piece), null);
                break;
            case Edge edge:
                foreach (var piece in Links(edge.Points, edge.Loop, twoSided: true)) yield return piece;
                break;
        }
    }

    internal static IEnumerable<(Hull2D Hull, ChainLink? Link)> Links(Vector2[] points, bool loop, bool twoSided)
    {
        var line = new List<Vector2>();
        foreach (var point in points)
            if (line.Count == 0 || Vector2.DistanceSquared(line[^1], point) > 1e-8f) line.Add(point);
        if (loop && line.Count > 1 && Vector2.DistanceSquared(line[^1], line[0]) <= 1e-8f) line.RemoveAt(line.Count - 1);
        var count = line.Count;
        loop &= count > 2;
        for (var index = 0; index < (loop ? count : count - 1); index++)
            yield return (new([line[index], line[(index + 1) % count]]),
                new(loop || index > 0 ? line[(index + count - 1) % count] : null, loop || index + 2 < count ? line[(index + 2) % count] : null, twoSided));
    }
}

/// <summary>Cuts filled outlines into convex pieces.</summary>
internal static class Outline2D
{
    public static string? Problem(Vector2[]? points)
    {
        if (points is not { Length: >= 3 and <= Shape2D.MaxPoints }) return $"A polygon has 3 to {Shape2D.MaxPoints} points.";
        if (!points.All(Math2D.IsFinite)) return "The points must be finite.";
        var outline = Clean(points);
        if (outline.Count < 3 || MathF.Abs(Area(outline)) < 1e-6f) return "The polygon has no area.";
        for (var i = 0; i < outline.Count; i++)
            for (var j = i + 2; j < outline.Count; j++)
                if ((i > 0 || j < outline.Count - 1)
                    && Crosses(outline[i], outline[(i + 1) % outline.Count], outline[j], outline[(j + 1) % outline.Count]))
                    return "The outline of the polygon crosses itself.";
        return null;
    }

    public static List<Vector2[]> Convex(Vector2[] points)
    {
        var outline = Clean(points);
        if (Area(outline) < 0) outline.Reverse();
        if (IsConvex(outline)) return [[.. outline]];
        var pieces = Triangles(outline);
        // Join pieces over a shared edge while the result stays convex.
        for (var joined = true; joined;)
        {
            joined = false;
            for (var i = 0; i < pieces.Count && !joined; i++)
                for (var j = i + 1; j < pieces.Count && !joined; j++)
                    if (Join(pieces[i], pieces[j]) is { } both)
                    {
                        pieces[i] = both;
                        pieces.RemoveAt(j);
                        joined = true;
                    }
        }
        return [.. pieces.Select(piece => Clean([.. piece])).Where(piece => piece.Count >= 3).Select(piece => piece.ToArray())];
    }

    /// <summary>Without repeated points and points in the middle of a straight side.</summary>
    private static List<Vector2> Clean(Vector2[] points)
    {
        var outline = new List<Vector2>(points);
        for (var removed = true; removed && outline.Count >= 3;)
        {
            removed = false;
            for (var index = 0; index < outline.Count && outline.Count >= 3; index++)
            {
                var (before, here, after) = (outline[(index + outline.Count - 1) % outline.Count], outline[index], outline[(index + 1) % outline.Count]);
                var (a, b) = (here - before, after - here);
                if (a.Length() > 1e-4f && MathF.Abs(Math2D.Cross(a, b)) > 1e-5f * a.Length() * b.Length()) continue;
                outline.RemoveAt(index--);
                removed = true;
            }
        }
        return outline;
    }

    private static float Area(List<Vector2> outline)
    {
        var area = 0f;
        for (var index = 0; index < outline.Count; index++)
            area += Math2D.Cross(outline[index] - outline[0], outline[(index + 1) % outline.Count] - outline[0]) / 2;
        return area;
    }

    private static bool IsConvex(List<Vector2> outline)
    {
        for (var index = 0; index < outline.Count; index++)
        {
            var (a, b, c) = (outline[index], outline[(index + 1) % outline.Count], outline[(index + 2) % outline.Count]);
            if (Math2D.Cross(b - a, c - b) < -1e-6f) return false;
        }
        return true;
    }

    private static List<List<Vector2>> Triangles(List<Vector2> outline)
    {
        var left = new List<Vector2>(outline);
        var triangles = new List<List<Vector2>>();
        while (left.Count > 3)
        {
            var ear = -1;
            for (var index = 0; index < left.Count && ear < 0; index++)
            {
                var (a, b, c) = (left[(index + left.Count - 1) % left.Count], left[index], left[(index + 1) % left.Count]);
                if (Math2D.Cross(b - a, c - b) <= 0) continue;
                var empty = true;
                foreach (var point in left)
                    empty &= point == a || point == b || point == c || Math2D.Cross(b - a, point - a) < 0
                        || Math2D.Cross(c - b, point - b) < 0 || Math2D.Cross(a - c, point - c) < 0;
                if (empty) ear = index;
            }
            // A valid outline always has an ear; rounding may hide it.
            if (ear < 0) ear = 0;
            triangles.Add([left[(ear + left.Count - 1) % left.Count], left[ear], left[(ear + 1) % left.Count]]);
            left.RemoveAt(ear);
        }
        triangles.Add(left);
        return triangles;
    }

    private static List<Vector2>? Join(List<Vector2> a, List<Vector2> b)
    {
        for (var i = 0; i < a.Count; i++)
        {
            var (start, end) = (a[i], a[(i + 1) % a.Count]);
            var j = b.IndexOf(end);
            if (j < 0 || b[(j + 1) % b.Count] != start) continue;
            var both = new List<Vector2>();
            for (var step = 1; step <= a.Count; step++) both.Add(a[(i + step) % a.Count]);
            for (var step = 2; step < b.Count; step++) both.Add(b[(j + step) % b.Count]);
            return IsConvex(both) ? both : null;
        }
        return null;
    }

    private static bool Crosses(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        var (first, second) = (Math2D.Cross(b - a, c - a), Math2D.Cross(b - a, d - a));
        var (third, fourth) = (Math2D.Cross(d - c, a - c), Math2D.Cross(d - c, b - c));
        return first * second < 0 && third * fourth < 0;
    }
}
