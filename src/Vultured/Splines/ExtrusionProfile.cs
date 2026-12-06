using System.Numerics;

namespace Vultured.Splines;

/// <summary>
/// One vertex of a cross-section. <paramref name="Position"/> is in the spline frame (X to the right of the direction of
/// travel, Y up), <paramref name="Normal"/> is the unit surface normal there in the same plane, and
/// <paramref name="U"/> is the texture coordinate across the section.
/// </summary>
public readonly record struct ProfilePoint(Vector2 Position, Vector2 Normal, float U);

/// <summary>
/// A 2D cross-section to extrude along a spline. Consecutive points are joined by faces; the face between two points
/// is visible from the left of the walking direction (normal = direction rotated a quarter turn counter-clockwise), so an
/// open profile listed left to right faces up and a closed solid listed clockwise faces outward. Hard corners are two
/// points at one position with different normals; the face between them has no area and is skipped.
/// </summary>
public sealed class ExtrusionProfile
{
    public ExtrusionProfile(IEnumerable<ProfilePoint> points)
    {
        Points = points.ToArray();
        if (Points.Count < 2) throw new ArgumentException("A profile needs at least two points.", nameof(points));
    }

    public IReadOnlyList<ProfilePoint> Points { get; }

    /// <summary>
    /// Builds a profile from a polyline, working out normals and U (0..1 by length along the line). A corner sharper than
    /// <paramref name="smoothAngleDegrees"/> becomes a hard edge, anything gentler is shaded smooth. A
    /// <paramref name="closed"/> polyline repeats its first point at the end, U = 1, so a texture does not smear over the seam.
    /// </summary>
    public static ExtrusionProfile FromPolyline(IEnumerable<Vector2> polyline, bool closed = false, float smoothAngleDegrees = 30f)
    {
        var corners = new List<Vector2>();
        foreach (var p in polyline)
            if (corners.Count == 0 || Vector2.DistanceSquared(corners[^1], p) > 1e-12f) corners.Add(p);
        if (closed && corners.Count > 1 && Vector2.DistanceSquared(corners[0], corners[^1]) <= 1e-12f) corners.RemoveAt(corners.Count - 1);
        if (corners.Count < 2) throw new ArgumentException("A profile needs at least two distinct points.", nameof(polyline));

        var n = corners.Count;
        var edgeCount = closed ? n : n - 1;
        var edgeNormals = new Vector2[edgeCount];
        var distanceAt = new float[n + 1];
        for (var i = 0; i < edgeCount; i++)
        {
            var e = corners[(i + 1) % n] - corners[i];
            edgeNormals[i] = Vector2.Normalize(new Vector2(-e.Y, e.X));
            distanceAt[i + 1] = distanceAt[i] + e.Length();
        }
        var total = distanceAt[edgeCount];
        var minDot = MathF.Cos(float.DegreesToRadians(smoothAngleDegrees));

        var points = new List<ProfilePoint>();
        for (var i = 0; i < n; i++)
        {
            var u = distanceAt[i] / total;
            var hasBefore = closed || i > 0;
            var hasAfter = closed || i < n - 1;
            var before = hasBefore ? edgeNormals[(i + edgeCount - 1) % edgeCount] : edgeNormals[i];
            var after = hasAfter ? edgeNormals[i % edgeCount] : edgeNormals[i - 1];
            if (!hasBefore || !hasAfter) points.Add(new ProfilePoint(corners[i], hasBefore ? before : after, u));
            else if (Vector2.Dot(before, after) >= minDot) points.Add(new ProfilePoint(corners[i], Vector2.Normalize(before + after), u));
            else
            {
                // A hard edge. The first vertex of a closed loop starts on the face after it and the seam copy ends on the face before it.
                if (i > 0) points.Add(new ProfilePoint(corners[i], before, u));
                points.Add(new ProfilePoint(corners[i], after, u));
            }
        }
        if (closed)
        {
            var smooth = Vector2.Dot(edgeNormals[^1], edgeNormals[0]) >= minDot;
            points.Add(new ProfilePoint(corners[0], smooth ? points[0].Normal : edgeNormals[^1], 1));
        }
        return new ExtrusionProfile(points);
    }

    /// <summary>A flat strip of the given width, facing up, U 0 at the left edge and 1 at the right.</summary>
    public static ExtrusionProfile Flat(float width) =>
        new([new ProfilePoint(new Vector2(-width / 2, 0), Vector2.UnitY, 0), new ProfilePoint(new Vector2(width / 2, 0), Vector2.UnitY, 1)]);

    /// <summary>
    /// A solid road section: a flat lane <paramref name="width"/> wide with a raised curb on each side, vertical sides
    /// and a flat underside <paramref name="thickness"/> below. U is the planar position across the whole section, 0 at
    /// the outer left to 1 at the outer right.
    /// </summary>
    public static ExtrusionProfile Road(float width = 6f, float curbHeight = 0.15f, float curbWidth = 0.3f, float thickness = 0.3f)
    {
        var half = width / 2;
        var outer = half + curbWidth;
        // Clockwise: up the left side, along the top, down the right side, back along the underside.
        return FromPolyline(
        [
            new Vector2(-outer, -thickness), new Vector2(-outer, curbHeight), new Vector2(-half, curbHeight), new Vector2(-half, 0),
            new Vector2(half, 0), new Vector2(half, curbHeight), new Vector2(outer, curbHeight), new Vector2(outer, -thickness),
        ], closed: true, smoothAngleDegrees: 30).WithPlanarU(-outer, outer);
    }

    /// <summary>A circle of the given radius, listed clockwise so normals point outward; U runs once around.</summary>
    public static ExtrusionProfile Circle(float radius, int segments = 16)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(segments, 3);
        var points = new List<ProfilePoint>();
        for (var i = 0; i <= segments; i++)
        {
            var angle = MathF.PI / 2 - MathF.Tau * i / segments;
            var direction = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            points.Add(new ProfilePoint(direction * radius, direction, (float)i / segments));
        }
        return new ExtrusionProfile(points);
    }

    /// <summary>The same section with U taken from the X position, mapping <paramref name="minX"/>..<paramref name="maxX"/> to 0..1.</summary>
    public ExtrusionProfile WithPlanarU(float minX, float maxX) =>
        new(Points.Select(p => p with { U = (p.Position.X - minX) / (maxX - minX) }));
}
