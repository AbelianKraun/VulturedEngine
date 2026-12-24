using System.Numerics;

namespace Vultured;

/// <summary>
/// A box with round edges, which is every shape of a hitbox query: a ball is a point with a radius, a capsule a line with
/// one and a box has none. Distances are between two of them.
/// </summary>
internal readonly record struct RoundedBox(Vector3 Center, Quaternion Rotation, Vector3 Half, float Radius)
{
    private const float Touch = 1e-4f;

    public BoundingSphere Bounds => new(Center, Half.Length() + Radius);

    public static RoundedBox Capsule(Vector3 a, Vector3 b, float radius)
    {
        var line = b - a;
        var length = line.Length();
        return new((a + b) / 2, length > 1e-6f ? Towards(line / length) : Quaternion.Identity, new(0, length / 2, 0), radius);
    }

    private static Quaternion Towards(Vector3 axis) => Vector3.Dot(Vector3.UnitY, axis) < -0.9999f ? Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI)
        : Quaternion.Normalize(new Quaternion(Vector3.Cross(Vector3.UnitY, axis), 1 + Vector3.Dot(Vector3.UnitY, axis)));

    private Vector3 Support(Vector3 direction)
    {
        var local = Vector3.Transform(direction, Quaternion.Conjugate(Rotation));
        return Center + Vector3.Transform(new Vector3(MathF.CopySign(Half.X, local.X), MathF.CopySign(Half.Y, local.Y), MathF.CopySign(Half.Z, local.Z)), Rotation);
    }

    /// <summary>The metres between the surfaces, 0 where they meet, and the nearest point of this one with the way from it to <paramref name="other"/>.</summary>
    public float Distance(in RoundedBox other, out Vector3 point, out Vector3 normal)
    {
        // Gilbert, Johnson and Keerthi: walks the difference of the two shapes towards the origin.
        Span<Vector3> simplex = stackalloc Vector3[4];
        Span<Vector3> own = stackalloc Vector3[4];
        Span<float> share = stackalloc float[4];
        var count = 0;
        var nearest = other.Center - Center;
        if (nearest.LengthSquared() < 1e-12f) nearest = Vector3.UnitY;
        for (var step = 0; step < 32; step++)
        {
            var mine = Support(nearest);
            var added = other.Support(-nearest) - mine;
            // Nothing lies nearer along the way to the origin.
            if (count > 0 && nearest.LengthSquared() - Vector3.Dot(nearest, added) <= 1e-6f * nearest.LengthSquared()) break;
            (simplex[count], own[count]) = (added, mine);
            count++;
            nearest = Closest(simplex, own, share, ref count);
            if (count == 4 || nearest.LengthSquared() < 1e-12f)
            {
                (point, normal) = (Center, Vector3.Zero);
                return 0;
            }
        }
        point = Vector3.Zero;
        for (var index = 0; index < count; index++) point += own[index] * share[index];
        var apart = nearest.Length();
        normal = nearest / apart;
        point += normal * MathF.Min(Radius, apart);
        return MathF.Max(0, apart - Radius - other.Radius);
    }

    public bool Overlaps(in RoundedBox other) => Distance(other, out _, out _) <= Touch;

    /// <summary>Moves <paramref name="cast"/> along <paramref name="direction"/>, a unit vector, until it touches this one.</summary>
    public bool Meets(RoundedBox cast, Vector3 direction, float maxDistance, out float distance, out Vector3 point, out Vector3 normal)
    {
        (distance, point, normal) = (0, cast.Center, -direction);
        for (var step = 0; step < 64; step++)
        {
            var apart = Distance(cast with { Center = cast.Center + direction * distance }, out var near, out var way);
            if (way != default) (point, normal) = (near, way);
            if (apart <= Touch) return true;
            // It nears the surface no faster than this, so the step never passes through it.
            var speed = -Vector3.Dot(direction, way);
            if (speed <= 1e-6f) return false;
            distance += apart / speed;
            if (distance > maxDistance) return false;
        }
        return true;
    }

    /// <summary>Where a ray with a unit direction enters. One that starts inside hits at 0.</summary>
    public bool Hit(in Ray ray, float maxDistance, out float distance, out Vector3 normal)
    {
        var back = Quaternion.Conjugate(Rotation);
        var origin = Vector3.Transform(ray.Origin - Center, back);
        var direction = Vector3.Transform(ray.Direction, back);
        (distance, normal) = (0, Vector3.Zero);
        var found = Radius == 0 ? HitBox(origin, direction, Half, out distance, out normal) : HitCapsule(origin, direction, Half.Y, Radius, out distance, out normal);
        normal = Vector3.Transform(normal, Rotation);
        return found && distance <= maxDistance;
    }

    private static bool HitBox(Vector3 origin, Vector3 direction, Vector3 half, out float distance, out Vector3 normal)
    {
        var (enter, leave) = (float.NegativeInfinity, float.PositiveInfinity);
        (distance, normal) = (0, -direction);
        for (var axis = 0; axis < 3; axis++)
        {
            if (MathF.Abs(direction[axis]) < 1e-9f)
            {
                if (MathF.Abs(origin[axis]) > half[axis]) return false;
                continue;
            }
            var side = -MathF.Sign(direction[axis]);
            var near = (side * half[axis] - origin[axis]) / direction[axis];
            var far = (-side * half[axis] - origin[axis]) / direction[axis];
            if (near > enter)
            {
                enter = near;
                if (near >= 0)
                {
                    normal = Vector3.Zero;
                    normal[axis] = side;
                }
            }
            leave = MathF.Min(leave, far);
        }
        if (enter > leave || leave < 0) return false;
        distance = MathF.Max(0, enter);
        return true;
    }

    private static bool HitCapsule(Vector3 origin, Vector3 direction, float half, float radius, out float distance, out Vector3 normal)
    {
        (distance, normal) = (0, -direction);
        if (Vector3.DistanceSquared(origin, new(0, Math.Clamp(origin.Y, -half, half), 0)) <= radius * radius) return true;
        var best = float.PositiveInfinity;
        var (a, b, c) = (direction.X * direction.X + direction.Z * direction.Z, origin.X * direction.X + origin.Z * direction.Z, origin.X * origin.X + origin.Z * origin.Z - radius * radius);
        if (a > 1e-12f && b * b - a * c is >= 0 and var square)
        {
            var time = (-b - MathF.Sqrt(square)) / a;
            if (time >= 0 && MathF.Abs(origin.Y + direction.Y * time) <= half) best = time;
        }
        for (var end = -1; end <= 1; end += 2)
        {
            var from = origin - new Vector3(0, half * end, 0);
            var along = Vector3.Dot(from, direction);
            var inside = along * along - (from.LengthSquared() - radius * radius);
            if (inside >= 0 && -along - MathF.Sqrt(inside) is >= 0 and var time) best = MathF.Min(best, time);
        }
        if (float.IsPositiveInfinity(best)) return false;
        distance = best;
        var at = origin + direction * best;
        normal = Vector3.Normalize(at - new Vector3(0, Math.Clamp(at.Y, -half, half), 0));
        return true;
    }

    /// <summary>The point of the simplex nearest to the origin, with the simplex cut down to the corners it lies between. Four corners left mean the origin is inside.</summary>
    private static Vector3 Closest(Span<Vector3> p, Span<Vector3> own, Span<float> share, ref int count)
    {
        // At most fifteen faces, edges and corners: the smallest one whose nearest point lies inside it and is nearest of all.
        var best = float.PositiveInfinity;
        var (picked, result) = (0, Vector3.Zero);
        Span<float> weights = stackalloc float[4], kept = stackalloc float[4];
        for (var set = 1; set < 1 << count; set++)
        {
            if (!Solve(p, set, count, weights, out var at)) continue;
            var length = at.LengthSquared();
            if (length >= best) continue;
            (best, picked, result) = (length, set, at);
            weights.CopyTo(kept);
        }
        var left = 0;
        for (var index = 0; index < count; index++)
        {
            if ((picked & 1 << index) == 0) continue;
            (p[left], own[left], share[left]) = (p[index], own[index], kept[index]);
            left++;
        }
        count = left;
        return result;
    }

    /// <summary>The point nearest to the origin on the flat through some corners, when it lies between them.</summary>
    private static bool Solve(ReadOnlySpan<Vector3> p, int set, int count, Span<float> weights, out Vector3 at)
    {
        weights.Clear();
        at = default;
        Span<int> corner = stackalloc int[4];
        var size = 0;
        for (var index = 0; index < count; index++)
            if ((set & 1 << index) != 0) corner[size++] = index;
        var a = p[corner[0]];
        if (size == 1)
        {
            weights[corner[0]] = 1;
            at = a;
            return true;
        }
        var ab = p[corner[1]] - a;
        if (size == 2)
        {
            var length = ab.LengthSquared();
            if (length < 1e-14f) return false;
            var time = -Vector3.Dot(a, ab) / length;
            if (time is < 0 or > 1) return false;
            (weights[corner[0]], weights[corner[1]]) = (1 - time, time);
            at = a + ab * time;
            return true;
        }
        var ac = p[corner[2]] - a;
        var normal = Vector3.Cross(ab, ac);
        var area = normal.LengthSquared();
        if (area < 1e-18f) return false;
        if (size == 3)
        {
            var foot = normal * (Vector3.Dot(a, normal) / area);
            var way = foot - a;
            var v = Vector3.Dot(Vector3.Cross(way, ac), normal) / area;
            var w = Vector3.Dot(Vector3.Cross(ab, way), normal) / area;
            if (v < 0 || w < 0 || v + w > 1) return false;
            (weights[corner[0]], weights[corner[1]], weights[corner[2]]) = (1 - v - w, v, w);
            at = foot;
            return true;
        }
        var ad = p[corner[3]] - a;
        var volume = Vector3.Dot(normal, ad);
        if (MathF.Abs(volume) < 1e-15f) return false;
        var x = Vector3.Dot(-a, Vector3.Cross(ac, ad)) / volume;
        var y = Vector3.Dot(-a, Vector3.Cross(ad, ab)) / volume;
        var z = Vector3.Dot(-a, normal) / volume;
        if (x < 0 || y < 0 || z < 0 || x + y + z > 1) return false;
        (weights[corner[0]], weights[corner[1]], weights[corner[2]], weights[corner[3]]) = (1 - x - y - z, x, y, z);
        return true;
    }
}
