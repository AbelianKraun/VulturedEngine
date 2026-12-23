using System.Numerics;

namespace Vultured.Physics2D;

internal struct ManifoldPoint
{
    /// <summary>Middle of the two surfaces.</summary>
    public Vector2 Point;
    public float Separation;
    /// <summary>The two features that made the point, which carries its impulses to the next step.</summary>
    public int Id;
    public float NormalImpulse, TangentImpulse, TotalImpulse, MaxImpulse;
}

/// <summary>Up to two points where hull A meets hull B, with the unit normal from A to B.</summary>
internal struct Manifold2D
{
    public Vector2 Normal;
    public ManifoldPoint P0, P1;
    public int Count;

    public readonly float Separation => Count == 0 ? float.PositiveInfinity : Count == 1 ? P0.Separation : MathF.Min(P0.Separation, P1.Separation);

    public void Add(in ManifoldPoint point)
    {
        if (Count++ == 0) P0 = point;
        else P1 = point;
    }

    public void TransformBy(in Pose2 pose)
    {
        Normal = pose.Q.Apply(Normal);
        P0.Point = pose.Apply(P0.Point);
        P1.Point = pose.Apply(P1.Point);
    }

    /// <summary>Takes the impulses of the same points of the last step.</summary>
    public void KeepImpulses(in Manifold2D last)
    {
        if (Count > 0) Keep(ref P0, last);
        if (Count > 1) Keep(ref P1, last);

        static void Keep(ref ManifoldPoint point, in Manifold2D last)
        {
            if (last.Count > 0 && last.P0.Id == point.Id) (point.NormalImpulse, point.TangentImpulse) = (last.P0.NormalImpulse, last.P0.TangentImpulse);
            else if (last.Count > 1 && last.P1.Id == point.Id) (point.NormalImpulse, point.TangentImpulse) = (last.P1.NormalImpulse, last.P1.TangentImpulse);
        }
    }
}

/// <summary>One edge of a chain with the edges before and after it, which decide what its ends may push.</summary>
internal sealed class ChainLink(Vector2? before, Vector2? after, bool twoSided)
{
    /// <summary>The point before the first one and after the last one; null at the end of an open chain.</summary>
    public Vector2? Before { get; } = before;
    public Vector2? After { get; } = after;
    /// <summary>Whether both sides stop things. Otherwise only the right-hand one does, which is outside for a counterclockwise outline.</summary>
    public bool TwoSided { get; } = twoSided;
}

/// <summary>Contact points between two hulls, by separating axes and clipping.</summary>
internal static class Collide2D
{
    /// <summary>The contact of A and B in A's space, with points up to <paramref name="reach"/> apart.</summary>
    /// <param name="b">B's pose in A's space.</param>
    public static Manifold2D Hulls(Hull2D a, Hull2D b, in Pose2 pose, float reach)
    {
        if (a.Points.Length == 1 || b.Points.Length == 1)
        {
            if (b.Points.Length == 1) return Round(a, pose.Apply(b.Points[0]), b.Radius, reach);
            // The circle is A: solve it the other way round.
            var inverse = Pose2.Identity.In(pose);
            var flipped = Round(b, inverse.Apply(a.Points[0]), a.Radius, reach);
            flipped.TransformBy(pose);
            flipped.Normal = -flipped.Normal;
            return flipped;
        }

        var separationA = Deepest(a, b, pose, out var edgeA);
        var separationB = Deepest(b, a, Pose2.Identity.In(pose), out var edgeB);
        var radii = a.Radius + b.Radius;
        if (MathF.Max(separationA, separationB) > radii + reach) return default;
        var flip = separationB > separationA + 0.1f * Math2D.Slop;
        if (flip) edgeA = Incident(a, pose.Q.Apply(b.Normals[edgeB]));
        else edgeB = Incident(b, pose.Q.Unapply(a.Normals[edgeA]));

        if (MathF.Max(separationA, separationB) > 0.1f * Math2D.Slop)
        {
            // Apart: two corners may be the closest features, and then the normal joins them.
            var (a1, a2) = (a.Points[edgeA], a.Points[a.Next(edgeA)]);
            var (b1, b2) = (pose.Apply(b.Points[edgeB]), pose.Apply(b.Points[b.Next(edgeB)]));
            if (Corners(a1, a2, b1, b2, out var endA, out var endB))
            {
                var (cornerA, cornerB) = (endA == 0 ? a1 : a2, endB == 0 ? b1 : b2);
                var offset = cornerB - cornerA;
                var distance = offset.Length();
                if (distance - radii > reach || distance < 1e-9f) return default;
                var normal = offset / distance;
                var manifold = new Manifold2D { Normal = normal };
                manifold.Add(new()
                {
                    Point = (cornerA + normal * a.Radius + cornerB - normal * b.Radius) / 2, Separation = distance - radii,
                    Id = Id(endA == 0 ? edgeA : a.Next(edgeA), endB == 0 ? edgeB : b.Next(edgeB)),
                });
                return manifold;
            }
        }
        return Clip(a, b, pose, edgeA, edgeB, flip, reach);
    }

    /// <summary>The contact with the face <paramref name="edgeA"/> of A whatever other axis separates the two better.</summary>
    public static Manifold2D Face(Hull2D a, int edgeA, Hull2D b, in Pose2 pose, float reach)
    {
        var normal = a.Normals[edgeA];
        if (b.Points.Length > 1) return Clip(a, b, pose, edgeA, Incident(b, pose.Q.Unapply(normal)), flip: false, reach);
        var center = pose.Apply(b.Points[0]);
        var (start, end) = (a.Points[edgeA], a.Points[a.Next(edgeA)]);
        var along = Math2D.Dot(center - start, end - start);
        if (along < 0 || along > Math2D.Dot(end - start, end - start)) return default;
        return Single(normal, center, Math2D.Dot(center - start, normal), a.Radius, b.Radius, reach, Id(edgeA, 0));
    }

    private static Manifold2D Single(Vector2 normal, Vector2 center, float distance, float radiusA, float radiusB, float reach, int id)
    {
        var separation = distance - radiusA - radiusB;
        if (separation > reach) return default;
        var manifold = new Manifold2D { Normal = normal };
        manifold.Add(new() { Point = center - normal * (radiusB + separation / 2), Separation = separation, Id = id });
        return manifold;
    }

    private static Manifold2D Round(Hull2D a, Vector2 center, float radius, float reach)
    {
        if (a.Points.Length < 3)
        {
            var closest = a.Points.Length == 1 ? a.Points[0] : Hull2D.ClosestOnSegment(a.Points[0], a.Points[1], center);
            var offset = center - closest;
            var distance = offset.Length();
            var fallback = a.Points.Length == 1 ? Vector2.UnitY : a.Normals[0];
            return Single(distance > 1e-6f ? offset / distance : fallback, center, distance, a.Radius, radius, reach, 0);
        }
        var best = 0;
        var most = float.NegativeInfinity;
        for (var index = 0; index < a.Points.Length; index++)
        {
            var separation = Math2D.Dot(a.Normals[index], center - a.Points[index]);
            if (separation <= most) continue;
            (most, best) = (separation, index);
        }
        if (most > a.Radius + radius + reach) return default;
        var (start, end) = (a.Points[best], a.Points[a.Next(best)]);
        if (most > 1e-6f)
        {
            var corner = Math2D.Dot(center - start, end - start) < 0 ? start : Math2D.Dot(center - end, start - end) < 0 ? end : (Vector2?)null;
            if (corner is { } point && center != point)
            {
                var distance = Vector2.Distance(center, point);
                return Single((center - point) / distance, center, distance, a.Radius, radius, reach, 0);
            }
        }
        return Single(a.Normals[best], center, most, a.Radius, radius, reach, 0);
    }

    /// <summary>The edge of <paramref name="a"/> that keeps the other hull farthest away.</summary>
    private static float Deepest(Hull2D a, Hull2D b, in Pose2 pose, out int edge)
    {
        edge = 0;
        var most = float.NegativeInfinity;
        for (var index = 0; index < a.Normals.Length; index++)
        {
            var normal = pose.Q.Unapply(a.Normals[index]);
            var plane = Math2D.Dot(a.Normals[index], a.Points[index] - pose.P);
            var least = float.PositiveInfinity;
            foreach (var point in b.Points) least = MathF.Min(least, Math2D.Dot(normal, point));
            if (least - plane <= most) continue;
            (most, edge) = (least - plane, index);
        }
        return most;
    }

    /// <summary>The edge that faces most against <paramref name="normal"/>.</summary>
    private static int Incident(Hull2D hull, Vector2 normal) => hull.Facing(-normal);

    /// <summary>Whether the closest points of two segments are both ends.</summary>
    private static bool Corners(Vector2 a1, Vector2 a2, Vector2 b1, Vector2 b2, out int endA, out int endB)
    {
        var (d1, d2, r) = (a2 - a1, b2 - b1, a1 - b1);
        var (d11, d22, d12) = (Math2D.Dot(d1, d1), Math2D.Dot(d2, d2), Math2D.Dot(d1, d2));
        var (rd1, rd2) = (Math2D.Dot(r, d1), Math2D.Dot(r, d2));
        var denominator = d11 * d22 - d12 * d12;
        var f1 = denominator > 1e-9f * d11 * d22 ? Math.Clamp((d12 * rd2 - rd1 * d22) / denominator, 0, 1) : 0;
        var f2 = (d12 * f1 + rd2) / d22;
        if (f2 < 0) (f2, f1) = (0, Math.Clamp(-rd1 / d11, 0, 1));
        else if (f2 > 1) (f2, f1) = (1, Math.Clamp((d12 - rd1) / d11, 0, 1));
        (endA, endB) = (f1 == 0 ? 0 : 1, f2 == 0 ? 0 : 1);
        return f1 is 0 or 1 && f2 is 0 or 1;
    }

    private static Manifold2D Clip(Hull2D a, Hull2D b, in Pose2 pose, int edgeA, int edgeB, bool flip, float reach)
    {
        Vector2 v11, v12, v21, v22, normal;
        int i11, i12, i21, i22;
        float r1, r2;
        if (flip)
        {
            (i11, i12, i21, i22) = (edgeB, b.Next(edgeB), edgeA, a.Next(edgeA));
            (v11, v12, v21, v22) = (pose.Apply(b.Points[i11]), pose.Apply(b.Points[i12]), a.Points[i21], a.Points[i22]);
            (normal, r1, r2) = (pose.Q.Apply(b.Normals[edgeB]), b.Radius, a.Radius);
        }
        else
        {
            (i11, i12, i21, i22) = (edgeA, a.Next(edgeA), edgeB, b.Next(edgeB));
            (v11, v12, v21, v22) = (a.Points[i11], a.Points[i12], pose.Apply(b.Points[i21]), pose.Apply(b.Points[i22]));
            (normal, r1, r2) = (a.Normals[edgeA], a.Radius, b.Radius);
        }
        var tangent = Math2D.Left(normal);
        var upper1 = Math2D.Dot(v12 - v11, tangent);
        // The other edge runs the opposite way.
        var (upper2, lower2) = (Math2D.Dot(v21 - v11, tangent), Math2D.Dot(v22 - v11, tangent));
        if (upper2 < 0 || upper1 < lower2) return default;
        var span = upper2 - lower2;
        var low = lower2 < 0 && span > 1e-9f ? Vector2.Lerp(v22, v21, -lower2 / span) : v22;
        var high = upper2 > upper1 && span > 1e-9f ? Vector2.Lerp(v22, v21, (upper1 - lower2) / span) : v21;
        var (separationLow, separationHigh) = (Math2D.Dot(low - v11, normal), Math2D.Dot(high - v11, normal));
        low += normal * ((r1 - r2 - separationLow) / 2);
        high += normal * ((r1 - r2 - separationHigh) / 2);

        var manifold = new Manifold2D { Normal = flip ? -normal : normal };
        separationLow -= r1 + r2;
        separationHigh -= r1 + r2;
        if (separationLow <= reach)
            manifold.Add(new() { Point = low, Separation = separationLow, Id = flip ? Id(i22, i11) : Id(i11, i22) });
        if (separationHigh <= reach)
            manifold.Add(new() { Point = high, Separation = separationHigh, Id = flip ? Id(i21, i12) : Id(i12, i21) });
        return manifold;
    }

    private static int Id(int a, int b) => a << 16 | b;

    /// <summary>
    /// The contact of a chain's edge, as A, with a hull. Something that slides over the joint of two edges would catch on
    /// the end of the next one, so an end pushes only where the outline really has a corner that points outwards; elsewhere
    /// the push is along the edge's own normal.
    /// </summary>
    public static Manifold2D Chain(Hull2D edge, ChainLink link, Hull2D b, in Pose2 pose, float reach)
    {
        var (start, end) = (edge.Points[0], edge.Points[1]);
        var (before, after) = (link.Before, link.After);
        var face = 0;
        var normal = edge.Normals[0];
        if (Math2D.Dot(normal, pose.Apply(b.Centroid) - start) < 0)
        {
            if (!link.TwoSided) return default;
            (start, end, before, after, normal, face) = (end, start, after, before, -normal, 1);
        }
        var manifold = Hulls(edge, b, pose, reach);
        if (manifold.Count == 0) return default;
        var facing = Math2D.Dot(manifold.Normal, normal);
        if (facing > 0.9999f) return manifold;

        var along = end - start;
        var atEnd = Math2D.Dot(manifold.Normal, along) > 0;
        var beyond = atEnd ? after : before;
        // At the end of an open chain the corner turns all the way round.
        if (beyond is not { } point) return facing > 0 ? manifold : default;
        var next = atEnd ? point - end : start - point;
        var turn = atEnd ? Math2D.Cross(along, next) : Math2D.Cross(next, along);
        if (turn > 1e-5f * along.Length() * next.Length())
        {
            var neighbour = Vector2.Normalize(Math2D.Right(next));
            var inside = atEnd
                ? Math2D.Cross(normal, manifold.Normal) >= 0 && Math2D.Cross(manifold.Normal, neighbour) >= -1e-4f
                : Math2D.Cross(manifold.Normal, normal) >= 0 && Math2D.Cross(neighbour, manifold.Normal) >= -1e-4f;
            var theirs = Math2D.Dot(manifold.Normal, neighbour);
            // Both edges see the corner: the one that faces the contact more takes it.
            return inside && (atEnd ? facing >= theirs : facing > theirs) ? manifold : default;
        }
        return Face(edge, face, b, pose, reach);
    }
}
