using System.Numerics;

namespace Vultured.Splines;

/// <summary>
/// A point on a spline with an orthonormal frame. <see cref="Tangent"/> is the direction of travel, <see cref="Up"/> the
/// frame's up (world +Y on a flat curve) and <see cref="Right"/> = Tangent x Up. With Vultured's conventions an object
/// travelling along the curve looks down its own -Z, so local (X, Y, -Z) maps to (Right, Up, Tangent).
/// </summary>
public readonly record struct SplineFrame(Vector3 Position, Vector3 Tangent, Vector3 Up, Vector3 Right, float Scale)
{
    /// <summary>Orientation that turns an object's local -Z onto <see cref="Tangent"/> and +Y onto <see cref="Up"/>.</summary>
    public Quaternion Rotation => Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(
        Right.X, Right.Y, Right.Z, 0,
        Up.X, Up.Y, Up.Z, 0,
        -Tangent.X, -Tangent.Y, -Tangent.Z, 0,
        0, 0, 0, 1)));

    /// <summary>Maps (right, up, along) coordinates in the frame, not scaled by <see cref="Scale"/>, to world space.</summary>
    public Vector3 ToWorld(Vector3 local) => Position + Right * local.X + Up * local.Y + Tangent * local.Z;
}

/// <summary>Where a point lands on a spline: the curve parameter, the distance along it, and how far the point was.</summary>
public readonly record struct SplineProjection(float Parameter, float DistanceAlong, Vector3 Point, float Distance);
