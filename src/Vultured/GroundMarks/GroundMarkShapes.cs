using System.Numerics;

namespace Vultured;

/// <summary>Something that presses into the ground, seen from above.</summary>
internal interface IGroundShape
{
    /// <summary>World X and Z of the area it can reach, without its rim.</summary>
    (Vector2 Min, Vector2 Max) Bounds { get; }

    /// <param name="point">World X and Z.</param>
    /// <param name="soft">How far the ground gives way there, in metres.</param>
    /// <param name="edge">Metres to the outline, negative inside; infinite where the shape has no rim.</param>
    /// <returns>The share of <paramref name="soft"/> it presses in, 0 to 1.</returns>
    float Press(Vector2 point, float soft, out float edge);
}

/// <summary>An ellipse, a box or the sole of a shoe.</summary>
internal readonly struct StampShape(Vector2 center, Vector2 size, float angle, GroundStampShape shape, float pressure) : IGroundShape
{
    private readonly Vector2 _half = size / 2;
    // The local X and Z axes of a node turned by the angle, in world X and Z.
    private readonly Vector2 _across = new(MathF.Cos(angle), -MathF.Sin(angle)), _along = new(MathF.Sin(angle), MathF.Cos(angle));

    public (Vector2 Min, Vector2 Max) Bounds
    {
        get
        {
            var reach = Vector2.Abs(_across) * _half.X + Vector2.Abs(_along) * _half.Y;
            return (center - reach, center + reach);
        }
    }

    public float Press(Vector2 point, float soft, out float edge)
    {
        var local = new Vector2(Vector2.Dot(point - center, _across), Vector2.Dot(point - center, _along));
        var share = pressure;
        switch (shape)
        {
            case GroundStampShape.Box:
                edge = Box(local, _half);
                break;
            case GroundStampShape.Foot:
                // The ball of the foot at -Z, the heel at +Z and the narrower arch between them.
                var ball = Ellipse(local - new Vector2(0, -0.36f * _half.Y), _half * new Vector2(1, 0.64f));
                var heel = Ellipse(local - new Vector2(0, 0.62f * _half.Y), _half * new Vector2(0.76f, 0.38f));
                var arch = Box(local - new Vector2(0, 0.25f * _half.Y), _half * new Vector2(0.52f, 0.4f));
                edge = MathF.Min(MathF.Min(ball, heel), arch);
                if (edge == arch) share *= 0.8f;
                break;
            default:
                edge = Ellipse(local, _half);
                break;
        }
        return share * Side(edge, MathF.Min(_half.X, _half.Y) * 0.7f);
    }

    /// <summary>1 inside, down to 0 at the outline over <paramref name="width"/> metres: the slope of the side of a mark.</summary>
    internal static float Side(float edge, float width)
    {
        var t = Math.Clamp(-edge / MathF.Max(width, 1e-4f), 0, 1);
        return t * t * (3 - 2 * t);
    }

    internal static float Box(Vector2 local, Vector2 half)
    {
        var d = Vector2.Abs(local) - half;
        return Vector2.Max(d, Vector2.Zero).Length() + MathF.Min(MathF.Max(d.X, d.Y), 0);
    }

    // Close enough to the distance for rims, and exact for a circle.
    internal static float Ellipse(Vector2 local, Vector2 half)
    {
        var scaled = (local / half).Length();
        return scaled < 1e-4f ? -MathF.Min(half.X, half.Y) : (scaled - 1) * local.Length() / scaled;
    }
}

/// <summary>A piece of a wheel track, which continues the piece before it.</summary>
/// <param name="tread">Metres between two lugs of the tyre; 0 for a smooth track.</param>
/// <param name="travelled">Metres the track is long at <paramref name="from"/>, so that the tread runs on.</param>
internal readonly struct TrackShape(Vector2 from, Vector2 to, float width, float tread, float travelled, float pressure, float overlap) : IGroundShape
{
    private readonly float _length = Vector2.Distance(from, to);
    private readonly Vector2 _along = Vector2.Distance(from, to) is > 1e-5f and var length ? (to - from) / length : Vector2.UnitY;

    public (Vector2 Min, Vector2 Max) Bounds => (Vector2.Min(from, to) - new Vector2(width / 2 + overlap), Vector2.Max(from, to) + new Vector2(width / 2 + overlap));

    public float Press(Vector2 point, float soft, out float edge)
    {
        var offset = point - from;
        var along = Vector2.Dot(offset, _along);
        var side = offset.X * _along.Y - offset.Y * _along.X;
        // Open at both ends: a rim across the track would only be pressed flat by the next piece.
        if (along < -overlap || along > _length + overlap)
        {
            edge = float.PositiveInfinity;
            return 0;
        }
        edge = MathF.Abs(side) - width / 2;
        // A side steeper than the map can hold would come out as a row of teeth.
        var share = pressure * StampShape.Side(edge, MathF.Min(MathF.Max(width * 0.18f, 3 * overlap), width / 2));
        if (tread > 0)
        {
            // Lugs in an arrow pattern; the ground stays a little higher between them.
            var phase = (travelled + along + MathF.Abs(side) * 0.8f) / tread;
            // Only on the floor of the track, so that its sides stay clean.
            share *= 1 - 0.14f * StampShape.Side(edge + width * 0.12f, width * 0.12f) * (1 - MathF.Cos(MathF.Tau * phase));
        }
        return share;
    }
}

/// <summary>The underside of a box, a sphere or a capsule that lies on the ground or slides over it.</summary>
/// <param name="ground">Height of the ground under it.</param>
internal readonly struct PressedBody : IGroundShape
{
    private readonly Vector3 _center, _half;
    private readonly Matrix4x4 _toLocal;
    private readonly float _ground, _radius;
    private readonly bool _round;
    private readonly Vector3 _end;
    // The outline of a box that lies flat: two half sides in world X and Z.
    private readonly Vector2 _first, _second;
    private readonly bool _flat;

    public (Vector2 Min, Vector2 Max) Bounds { get; }

    public PressedBody(Vector3 center, Quaternion rotation, Vector3 half, float ground)
    {
        (_center, _half, _ground) = (center, half, ground);
        var turn = Matrix4x4.CreateFromQuaternion(rotation);
        Matrix4x4.Invert(turn * Matrix4x4.CreateTranslation(center), out _toLocal);
        Vector3 x = new Vector3(turn.M11, turn.M12, turn.M13) * half.X, y = new Vector3(turn.M21, turn.M22, turn.M23) * half.Y, z = new Vector3(turn.M31, turn.M32, turn.M33) * half.Z;
        var reach = Vector3.Abs(x) + Vector3.Abs(y) + Vector3.Abs(z);
        Bounds = (new(center.X - reach.X, center.Z - reach.Z), new(center.X + reach.X, center.Z + reach.Z));
        const float level = 0.985f; // About ten degrees.
        var (a, b) = MathF.Abs(y.Y) > level * half.Y ? (x, z) : MathF.Abs(x.Y) > level * half.X ? (y, z) : (x, y);
        _flat = MathF.Max(MathF.Max(MathF.Abs(x.Y) / half.X, MathF.Abs(y.Y) / half.Y), MathF.Abs(z.Y) / half.Z) > level;
        (_first, _second) = (new(a.X, a.Z), new(b.X, b.Z));
    }

    /// <summary>A capsule between two points, or a sphere where they are the same.</summary>
    public PressedBody(Vector3 start, Vector3 end, float radius, float ground)
    {
        (_center, _end, _radius, _ground, _round) = (start, end, radius, ground, true);
        Bounds = (new Vector2(MathF.Min(start.X, end.X), MathF.Min(start.Z, end.Z)) - new Vector2(radius),
            new Vector2(MathF.Max(start.X, end.X), MathF.Max(start.Z, end.Z)) + new Vector2(radius));
    }

    public float Press(Vector2 point, float soft, out float edge)
    {
        float clearance;
        if (_round)
        {
            var line = _end - _center;
            var flat = new Vector2(line.X, line.Z);
            var t = flat.LengthSquared() > 1e-8f ? Math.Clamp(Vector2.Dot(point - new Vector2(_center.X, _center.Z), flat) / flat.LengthSquared(), 0, 1)
                : line.Y < 0 ? 1 : 0;
            var axis = _center + line * t;
            var away = Vector2.Distance(point, new(axis.X, axis.Z));
            clearance = away < _radius ? axis.Y - MathF.Sqrt(_radius * _radius - away * away) - _ground : float.PositiveInfinity;
            var sunk = _ground + soft - (axis.Y - _radius);
            edge = sunk > 0 ? away - MathF.Sqrt(MathF.Max(0, 2 * _radius * MathF.Min(sunk, _radius) - MathF.Min(sunk, _radius) * MathF.Min(sunk, _radius))) : float.PositiveInfinity;
        }
        else
        {
            clearance = Underside(point) - _ground;
            edge = float.PositiveInfinity;
            if (_flat && clearance <= soft || _flat && float.IsInfinity(clearance) && _center.Y - _half.Length() < _ground + soft)
            {
                var offset = point - new Vector2(_center.X, _center.Z);
                float a = MathF.Max(_first.Length(), 1e-5f), b = MathF.Max(_second.Length(), 1e-5f);
                edge = StampShape.Box(new(Vector2.Dot(offset, _first) / a, Vector2.Dot(offset, _second) / b), new(a, b));
            }
        }
        return clearance >= soft ? 0 : Math.Clamp(1 - MathF.Max(clearance, 0) / soft, 0, 1);
    }

    // Where a line straight up through the point meets the box first.
    private float Underside(Vector2 point)
    {
        const float below = 1000;
        var origin = Vector3.Transform(new Vector3(point.X, _center.Y - below, point.Y), _toLocal);
        var way = Vector3.TransformNormal(Vector3.UnitY, _toLocal);
        float near = float.NegativeInfinity, far = float.PositiveInfinity;
        for (var axis = 0; axis < 3; axis++)
        {
            if (MathF.Abs(way[axis]) < 1e-5f)
            {
                if (MathF.Abs(origin[axis]) > _half[axis]) return float.PositiveInfinity;
                continue;
            }
            float a = (-_half[axis] - origin[axis]) / way[axis], b = (_half[axis] - origin[axis]) / way[axis];
            near = MathF.Max(near, MathF.Min(a, b));
            far = MathF.Min(far, MathF.Max(a, b));
        }
        return near <= far ? _center.Y - below + near : float.PositiveInfinity;
    }
}
