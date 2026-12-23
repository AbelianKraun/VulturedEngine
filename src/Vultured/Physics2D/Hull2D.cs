using System.Numerics;

namespace Vultured.Physics2D;

/// <summary>
/// A convex outline, counterclockwise, grown by a radius: one point is a circle, two are a capsule or a segment. Every
/// collider is made of these, so one set of routines covers all pairs.
/// </summary>
internal sealed class Hull2D
{
    public Vector2[] Points { get; }
    /// <summary>Outward normal of the edge that starts at the point with the same index.</summary>
    public Vector2[] Normals { get; }
    public float Radius { get; }
    public Vector2 Centroid { get; }

    public Hull2D(Vector2[] points, float radius = 0)
    {
        Points = points;
        Radius = radius;
        Normals = points.Length < 2 ? [] : new Vector2[points.Length];
        for (var index = 0; index < Normals.Length; index++)
            Normals[index] = Vector2.Normalize(Math2D.Right(points[Next(index)] - points[index]));
        Centroid = points.Length > 2 ? Integrate().Center : points.Length == 2 ? (points[0] + points[1]) / 2 : points[0];
    }

    public int Next(int index) => index + 1 < Points.Length ? index + 1 : 0;

    public Hull2D Transformed(in Pose2 pose)
    {
        var points = new Vector2[Points.Length];
        for (var index = 0; index < points.Length; index++) points[index] = pose.Apply(Points[index]);
        return new(points, Radius);
    }

    public Aabb2 Bounds(in Pose2 pose)
    {
        var min = pose.Apply(Points[0]);
        var max = min;
        for (var index = 1; index < Points.Length; index++)
        {
            var point = pose.Apply(Points[index]);
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }
        return new Aabb2(min, max).Grown(Radius);
    }

    /// <summary>The point farthest along <paramref name="direction"/>.</summary>
    public int Support(Vector2 direction)
    {
        var best = 0;
        var most = Math2D.Dot(Points[0], direction);
        for (var index = 1; index < Points.Length; index++)
        {
            var along = Math2D.Dot(Points[index], direction);
            if (along <= most) continue;
            (most, best) = (along, index);
        }
        return best;
    }

    /// <summary>The edge that faces <paramref name="direction"/> the most.</summary>
    public int Facing(Vector2 direction)
    {
        var best = 0;
        var most = float.NegativeInfinity;
        for (var index = 0; index < Normals.Length; index++)
        {
            var along = Math2D.Dot(Normals[index], direction);
            if (along <= most) continue;
            (most, best) = (along, index);
        }
        return best;
    }

    /// <summary>Area, centre and the second moment of area about that centre.</summary>
    public (float Area, Vector2 Center, float Moment) Mass()
    {
        if (Points.Length == 1)
        {
            var disc = MathF.PI * Radius * Radius;
            return (disc, Points[0], disc * Radius * Radius / 2);
        }
        if (Points.Length == 2)
        {
            // Two half discs and the rectangle between them.
            var length = Vector2.Distance(Points[0], Points[1]);
            var disc = MathF.PI * Radius * Radius;
            var box = 2 * Radius * length;
            // From the half disc's own centre, 4r/3π from its flat side, out to the end of the rectangle.
            var lever = 4 * Radius / (3 * MathF.PI);
            var moment = box * (length * length + 4 * Radius * Radius) / 12
                + disc * (Radius * Radius / 2 + length * length / 4 + length * lever);
            return (disc + box, Centroid, moment);
        }
        return Integrate();
    }

    private (float Area, Vector2 Center, float Moment) Integrate()
    {
        var origin = Points[0];
        float area = 0, moment = 0;
        var center = Vector2.Zero;
        for (var index = 1; index < Points.Length - 1; index++)
        {
            var (a, b) = (Points[index] - origin, Points[index + 1] - origin);
            var cross = Math2D.Cross(a, b);
            area += cross / 2;
            center += (a + b) * (cross / 6);
            moment += cross / 12 * (Math2D.Dot(a, a) + Math2D.Dot(a, b) + Math2D.Dot(b, b));
        }
        if (!(area > 0)) return (0, Points.Aggregate(Vector2.Zero, (sum, point) => sum + point) / Points.Length, 0);
        center /= area;
        return (area, origin + center, moment - area * Math2D.Dot(center, center));
    }

    /// <summary>How far the point can be from the middle before it leaves the shape: the depth a contact can recover from.</summary>
    public float InnerRadius
    {
        get
        {
            if (Points.Length < 3) return Radius;
            var least = float.PositiveInfinity;
            for (var index = 0; index < Points.Length; index++)
                least = MathF.Min(least, Math2D.Dot(Normals[index], Points[index] - Centroid));
            return least + Radius;
        }
    }

    public bool Contains(Vector2 point)
    {
        if (Points.Length < 3)
        {
            var closest = Points.Length == 1 ? Points[0] : ClosestOnSegment(Points[0], Points[1], point);
            return Radius > 0 && Vector2.DistanceSquared(point, closest) <= Radius * Radius;
        }
        for (var index = 0; index < Points.Length; index++)
            if (Math2D.Dot(Normals[index], point - Points[index]) > Radius) return false;
        return true;
    }

    public static Vector2 ClosestOnSegment(Vector2 a, Vector2 b, Vector2 point)
    {
        var edge = b - a;
        var length = Math2D.Dot(edge, edge);
        return length < 1e-12f ? a : a + edge * Math.Clamp(Math2D.Dot(point - a, edge) / length, 0, 1);
    }

    /// <summary>Where a ray from outside first meets the outline, as a fraction of <paramref name="delta"/>.</summary>
    public bool Raycast(Vector2 origin, Vector2 delta, out float fraction, out Vector2 normal)
    {
        (fraction, normal) = (float.PositiveInfinity, default);
        if (Points.Length < 3)
        {
            Circle(Points[0], ref fraction, ref normal);
            if (Points.Length == 2)
            {
                Circle(Points[1], ref fraction, ref normal);
                for (var side = 0; side < 2; side++)
                {
                    var n = Normals[side];
                    var approach = -Math2D.Dot(delta, n);
                    // A segment without radius is hit from both sides and has one of them at each normal.
                    if (approach <= 1e-12f) continue;
                    var at = (Math2D.Dot(origin - Points[side], n) - Radius) / approach;
                    if (at < 0 || at >= fraction) continue;
                    var edge = Points[1 - side] - Points[side];
                    var along = Math2D.Dot(origin + delta * at - Points[side], edge);
                    if (along >= 0 && along <= Math2D.Dot(edge, edge)) (fraction, normal) = (at, n);
                }
            }
            return fraction <= 1;
        }
        float lower = 0, upper = 1;
        var hit = -1;
        for (var index = 0; index < Points.Length; index++)
        {
            var distance = Math2D.Dot(Normals[index], Points[index] - origin);
            var speed = Math2D.Dot(Normals[index], delta);
            if (speed == 0)
            {
                if (distance < 0) return false;
            }
            else if (speed < 0 && distance < lower * speed) (lower, hit) = (distance / speed, index);
            else if (speed > 0 && distance < upper * speed) upper = distance / speed;
            if (upper < lower) return false;
        }
        if (hit < 0) return false;
        (fraction, normal) = (lower, Normals[hit]);
        return true;

        void Circle(Vector2 center, ref float fraction, ref Vector2 normal)
        {
            if (Radius <= 0) return;
            var from = origin - center;
            var a = Math2D.Dot(delta, delta);
            var b = Math2D.Dot(from, delta);
            var root = b * b - a * (Math2D.Dot(from, from) - Radius * Radius);
            if (a < 1e-18f || root < 0) return;
            var at = (-b - MathF.Sqrt(root)) / a;
            if (at >= 0 && at < fraction) (fraction, normal) = (at, (from + delta * at) / Radius);
        }
    }
}
