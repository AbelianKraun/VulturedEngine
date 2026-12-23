using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vultured.Physics2D;

/// <summary>A rotation in the plane as cosine and sine, so the solver needs no trigonometry.</summary>
internal readonly record struct Rot2(float C, float S)
{
    public static readonly Rot2 Identity = new(1, 0);

    public static Rot2 From(float radians) => new(MathF.Cos(radians), MathF.Sin(radians));
    public float Angle => MathF.Atan2(S, C);

    public Vector2 Apply(Vector2 v) => new(C * v.X - S * v.Y, S * v.X + C * v.Y);
    public Vector2 Unapply(Vector2 v) => new(C * v.X + S * v.Y, C * v.Y - S * v.X);
    public Rot2 Then(Rot2 next) => new(next.C * C - next.S * S, next.S * C + next.C * S);
    public Rot2 Inverse => new(C, -S);

    /// <summary>Turned by a small angle, and unit length again.</summary>
    public Rot2 Integrate(float angle)
    {
        var (c, s) = (C - angle * S, S + angle * C);
        var scale = 1 / MathF.Sqrt(c * c + s * s);
        return new(c * scale, s * scale);
    }
}

/// <summary>Position and rotation in the plane.</summary>
internal readonly record struct Pose2(Vector2 P, Rot2 Q)
{
    public static readonly Pose2 Identity = new(Vector2.Zero, Rot2.Identity);
    public Vector2 Apply(Vector2 local) => P + Q.Apply(local);
    public Vector2 Unapply(Vector2 world) => Q.Unapply(world - P);
    /// <summary>This pose seen from <paramref name="frame"/>.</summary>
    public Pose2 In(in Pose2 frame) => new(frame.Unapply(P), Q.Then(frame.Q.Inverse));
    public Pose2 Moved(Vector2 delta) => new(P + delta, Q);
}

internal readonly record struct Aabb2(Vector2 Min, Vector2 Max)
{
    public bool Overlaps(in Aabb2 other) =>
        Min.X <= other.Max.X && other.Min.X <= Max.X && Min.Y <= other.Max.Y && other.Min.Y <= Max.Y;
    public bool Contains(in Aabb2 other) =>
        Min.X <= other.Min.X && Min.Y <= other.Min.Y && Max.X >= other.Max.X && Max.Y >= other.Max.Y;
    public Aabb2 Union(in Aabb2 other) => new(Vector2.Min(Min, other.Min), Vector2.Max(Max, other.Max));
    public Aabb2 Grown(float margin) => new(Min - new Vector2(margin), Max + new Vector2(margin));
    /// <summary>The box this one covers while it moves by <paramref name="delta"/>.</summary>
    public Aabb2 Swept(Vector2 delta) => new(Vector2.Min(Min, Min + delta), Vector2.Max(Max, Max + delta));
    public float Perimeter => 2 * (Max.X - Min.X + Max.Y - Min.Y);
}

internal static class Math2D
{
    /// <summary>Overlap that contacts and joints keep, in metres. Lengths are assumed to be metres.</summary>
    public const float Slop = 0.005f;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Dot(Vector2 a, Vector2 b) => a.X * b.X + a.Y * b.Y;
    /// <summary>The velocity a spin gives to a point at <paramref name="r"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector2 Cross(float w, Vector2 r) => new(-w * r.Y, w * r.X);
    /// <summary>Turned a quarter left.</summary>
    public static Vector2 Left(Vector2 v) => new(-v.Y, v.X);
    /// <summary>Turned a quarter right: outwards, for an edge of a counterclockwise outline.</summary>
    public static Vector2 Right(Vector2 v) => new(v.Y, -v.X);

    public static bool IsFinite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);

    public static Vector2 Unit(Vector2 v, Vector2 fallback)
    {
        var length = v.Length();
        return length > 1e-9f ? v / length : fallback;
    }

    /// <summary>The angle between -π and π.</summary>
    public static float Wrap(float angle) => MathF.IEEERemainder(angle, MathF.Tau);
}
