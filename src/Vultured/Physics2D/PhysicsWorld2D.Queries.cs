using System.Numerics;
using Vultured.Physics;

namespace Vultured.Physics2D;

/// <summary>What a query sees. Without one it sees every layer and no triggers.</summary>
public sealed record QueryFilter2D
{
    public static QueryFilter2D Default { get; } = new();

    /// <summary>One bit per layer the query accepts. See <see cref="PhysicsLayers.Mask"/>.</summary>
    public uint LayerMask { get; init; } = PhysicsLayers.All;

    public bool IncludeTriggers { get; init; }

    /// <summary>A body to look past, usually the one that asks.</summary>
    public PhysicsBody2D? Ignore { get; init; }
}

/// <summary>Where a ray or a moving shape met a collider.</summary>
/// <param name="Point">Where the two touch, in the world.</param>
/// <param name="Normal">Unit vector out of the collider.</param>
/// <param name="Distance">Metres travelled; 0 when the query began inside, and then the normal points back along the way.</param>
public readonly record struct RaycastHit2D(Collider2D Collider, Vector2 Point, Vector2 Normal, float Distance)
{
    public PhysicsBody2D Body => Collider.Body;
    /// <summary>The node of the body, for bodies that belong to one.</summary>
    public Node? Node => Body.Tag as Node;
    /// <summary>What the collider is made of, or null.</summary>
    public SurfaceType? Surface => Collider.Surface;
}

public sealed partial class PhysicsWorld2D
{
    private readonly List<Fixture2D> _queried = [];

    /// <summary>The first collider a ray meets within <paramref name="maxDistance"/>.</summary>
    public bool Raycast(Vector2 origin, Vector2 direction, float maxDistance, out RaycastHit2D hit, QueryFilter2D? filter = null) =>
        Cast(null, new(origin, Rot2.Identity), direction, maxDistance, filter, null, out hit);

    /// <summary>Every collider a ray meets, nearest first. The list is cleared; the result is its count.</summary>
    public int RaycastAll(Vector2 origin, Vector2 direction, float maxDistance, List<RaycastHit2D> results, QueryFilter2D? filter = null) =>
        CastAll(null, new(origin, Rot2.Identity), direction, maxDistance, filter, results);

    /// <summary>The first collider <paramref name="shape"/> meets when it moves from a place in a straight line.</summary>
    /// <param name="angle">Radians the shape is turned by.</param>
    public bool ShapeCast(Shape2D shape, Vector2 position, float angle, Vector2 direction, float maxDistance, out RaycastHit2D hit, QueryFilter2D? filter = null) =>
        Cast(Hulls(shape), new(position, Rot2.From(angle)), direction, maxDistance, filter, null, out hit);

    public int ShapeCastAll(Shape2D shape, Vector2 position, float angle, Vector2 direction, float maxDistance, List<RaycastHit2D> results, QueryFilter2D? filter = null) =>
        CastAll(Hulls(shape), new(position, Rot2.From(angle)), direction, maxDistance, filter, results);

    public bool CircleCast(Vector2 center, float radius, Vector2 direction, float maxDistance, out RaycastHit2D hit, QueryFilter2D? filter = null) =>
        ShapeCast(new Shape2D.Circle(radius), center, 0, direction, maxDistance, out hit, filter);

    public bool BoxCast(Vector2 center, Vector2 size, float angle, Vector2 direction, float maxDistance, out RaycastHit2D hit, QueryFilter2D? filter = null) =>
        ShapeCast(new Shape2D.Box(size), center, angle, direction, maxDistance, out hit, filter);

    /// <summary>Lists the colliders that hold a point. The list is cleared; the result is its count.</summary>
    public int OverlapPoint(Vector2 point, List<Collider2D> results, QueryFilter2D? filter = null)
    {
        results.Clear();
        if (!Math2D.IsFinite(point)) throw new ArgumentException("The point must be finite.");
        foreach (var fixture in Near(new(point, point)))
            if (Sees(filter, fixture) && !results.Contains(fixture.Collider) && fixture.Hull.Contains(fixture.Body.Pose.Unapply(point)))
                results.Add(fixture.Collider);
        return results.Count;
    }

    /// <summary>Lists the colliders that overlap <paramref name="shape"/>. The list is cleared; the result is its count.</summary>
    public int OverlapShape(Shape2D shape, Vector2 position, float angle, List<Collider2D> results, QueryFilter2D? filter = null)
    {
        results.Clear();
        var pose = new Pose2(position, Rot2.From(angle));
        foreach (var hull in Hulls(shape))
            foreach (var fixture in Near(hull.Bounds(pose)))
                if (Sees(filter, fixture) && !results.Contains(fixture.Collider) && Overlaps(fixture, hull, pose)) results.Add(fixture.Collider);
        return results.Count;
    }

    public int OverlapCircle(Vector2 center, float radius, List<Collider2D> results, QueryFilter2D? filter = null) =>
        OverlapShape(new Shape2D.Circle(radius), center, 0, results, filter);

    public int OverlapBox(Vector2 center, Vector2 size, float angle, List<Collider2D> results, QueryFilter2D? filter = null) =>
        OverlapShape(new Shape2D.Box(size), center, angle, results, filter);

    /// <summary>The solid colliders whose boxes meet <paramref name="box"/>. The list is valid until the next query.</summary>
    internal List<Fixture2D> Near(in Aabb2 box)
    {
        _queried.Clear();
        _tree.Query(box, _queried);
        for (var index = _queried.Count - 1; index >= 0; index--)
            if ((_queried[index].Collider.Use & ColliderUse.Queries) == 0) _queried.RemoveAt(index);
        return _queried;
    }

    private static Hull2D[] Hulls(Shape2D shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        shape.Validate();
        return [.. shape.Pieces().Select(piece => piece.Hull)];
    }

    private static bool Sees(QueryFilter2D? filter, Fixture2D fixture)
    {
        filter ??= QueryFilter2D.Default;
        return (filter.LayerMask & 1u << fixture.Body.Layer) != 0 && (filter.IncludeTriggers || !fixture.Collider.IsTrigger) && fixture.Body != filter.Ignore;
    }

    private static bool Overlaps(Fixture2D fixture, Hull2D hull, in Pose2 pose) =>
        Distance2D.Closest(fixture.Hull, hull, pose.In(fixture.Body.Pose), out _, out _, out _) <= fixture.Hull.Radius + hull.Radius;

    private int CastAll(Hull2D[]? hulls, in Pose2 pose, Vector2 direction, float maxDistance, QueryFilter2D? filter, List<RaycastHit2D> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        results.Clear();
        Cast(hulls, pose, direction, maxDistance, filter, results, out _);
        results.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        return results.Count;
    }

    private bool Cast(Hull2D[]? hulls, in Pose2 pose, Vector2 direction, float maxDistance, QueryFilter2D? filter,
        List<RaycastHit2D>? all, out RaycastHit2D nearest)
    {
        nearest = default;
        if (!Math2D.IsFinite(pose.P) || !Math2D.IsFinite(direction) || !(direction.LengthSquared() > 1e-18f)) throw new ArgumentException("A cast needs a finite origin and a direction.");
        if (!(maxDistance >= 0)) throw new ArgumentOutOfRangeException(nameof(maxDistance));
        direction = Vector2.Normalize(direction);
        maxDistance = MathF.Min(maxDistance, 1e6f);
        var delta = direction * maxDistance;
        var found = false;
        for (var piece = 0; piece < (hulls?.Length ?? 1); piece++)
        {
            var hull = hulls?[piece];
            var box = hull?.Bounds(pose) ?? new(pose.P, pose.P);
            foreach (var fixture in Near(box.Swept(delta)))
            {
                if (!Sees(filter, fixture) || !Hits(fixture, hull, pose, delta, maxDistance, out var hit)) continue;
                if (!found || hit.Distance < nearest.Distance) nearest = hit;
                found = true;
                if (all is null) continue;
                var known = all.Count - 1;
                while (known >= 0 && all[known].Collider != hit.Collider) known--;
                if (known < 0) all.Add(hit);
                else if (hit.Distance < all[known].Distance) all[known] = hit;
            }
        }
        return found;

        bool Hits(Fixture2D fixture, Hull2D? hull, in Pose2 pose, Vector2 delta, float length, out RaycastHit2D hit)
        {
            var frame = fixture.Body.Pose;
            var local = frame.Q.Unapply(delta);
            float fraction;
            Vector2 normal, point;
            if (hull is null)
            {
                var origin = frame.Unapply(pose.P);
                if (fixture.Hull.Contains(origin))
                {
                    hit = new(fixture.Collider, pose.P, -direction, 0);
                    return true;
                }
                if (!fixture.Hull.Raycast(origin, local, out fraction, out normal))
                {
                    hit = default;
                    return false;
                }
                point = origin + local * fraction;
            }
            else
            {
                if (Overlaps(fixture, hull, pose))
                {
                    hit = new(fixture.Collider, pose.P, -direction, 0);
                    return true;
                }
                if (!Distance2D.Cast(fixture.Hull, hull, pose.In(frame), local, 0, out fraction, out normal, out point))
                {
                    hit = default;
                    return false;
                }
            }
            hit = new(fixture.Collider, frame.Apply(point), frame.Q.Apply(normal), fraction * length);
            return true;
        }
    }
}
