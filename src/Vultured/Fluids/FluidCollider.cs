using System.Numerics;

namespace Vultured;

internal enum FluidColliderShape { Box, Sphere, Capsule, Heightfield }

/// <summary>A dynamic rigid body the liquid pushes. <see cref="Physics.PhysicsBody"/> is one; the solver needs nothing else of PhysX.</summary>
internal interface IFluidBody
{
    bool IsDynamic { get; }
    bool IsKinematic { get; }
    bool IsDestroyed { get; }
    Vector3 LinearVelocity { get; }
    Vector3 AngularVelocity { get; }
    Vector3 CenterOfMass { get; }
    void ApplyImpulse(Vector3 impulse);
    void ApplyAngularImpulse(Vector3 impulse);
}

/// <summary>
/// One solid the liquid cannot enter, posed in world space for the current frame: an analytic box, sphere or capsule
/// (Y axis, <see cref="Size"/>.Y is the half-length of its segment), or the terrain height.
/// </summary>
internal readonly struct FluidCollider
{
    public FluidColliderShape Shape { get; init; }
    public Vector3 Position { get; init; }
    public Quaternion Rotation { get; init; }
    /// <summary>Box half-extents; for a sphere or capsule X is the radius and, for a capsule, Y the segment half-length.</summary>
    public Vector3 Size { get; init; }
    public Heightfield? Terrain { get; init; }
    public Vector3 LinearVelocity { get; init; }
    public Vector3 AngularVelocity { get; init; }
    public uint LayerBit { get; init; }
    /// <summary>The body the liquid pushes, or null when it is static or kinematic.</summary>
    public IFluidBody? Body { get; init; }
    public Aabb Bounds { get; init; }

    public Vector3 VelocityAt(Vector3 point) => LinearVelocity + Vector3.Cross(AngularVelocity, point - Position);

    /// <summary>Distance from <paramref name="point"/> to the surface, negative inside, with the outward normal there.</summary>
    public float SignedDistance(Vector3 point, out Vector3 normal)
    {
        if (Shape == FluidColliderShape.Heightfield)
        {
            normal = Terrain!.GetNormal(point.X, point.Z);
            return (point.Y - Terrain.GetHeight(point.X, point.Z)) * normal.Y;
        }
        var local = Vector3.Transform(point - Position, Quaternion.Conjugate(Rotation));
        float distance;
        Vector3 localNormal;
        switch (Shape)
        {
            case FluidColliderShape.Box:
                var q = Vector3.Abs(local) - Size;
                if (q.X > 0 || q.Y > 0 || q.Z > 0)
                {
                    var outside = Vector3.Max(q, Vector3.Zero);
                    distance = outside.Length();
                    localNormal = outside * Sign(local) / distance;
                }
                else if (q.X >= q.Y && q.X >= q.Z) (distance, localNormal) = (q.X, new(MathF.Sign(local.X) is 0 ? 1 : MathF.Sign(local.X), 0, 0));
                else if (q.Y >= q.Z) (distance, localNormal) = (q.Y, new(0, MathF.Sign(local.Y) is 0 ? 1 : MathF.Sign(local.Y), 0));
                else (distance, localNormal) = (q.Z, new(0, 0, MathF.Sign(local.Z) is 0 ? 1 : MathF.Sign(local.Z)));
                break;
            case FluidColliderShape.Sphere:
                (distance, localNormal) = Round(local, Size.X);
                break;
            default:
                (distance, localNormal) = Round(local - new Vector3(0, Math.Clamp(local.Y, -Size.Y, Size.Y), 0), Size.X);
                break;
        }
        normal = Vector3.Transform(localNormal, Rotation);
        return distance;
    }

    private static (float, Vector3) Round(Vector3 offset, float radius)
    {
        var length = offset.Length();
        return (length - radius, length > 1e-6f ? offset / length : Vector3.UnitY);
    }

    private static Vector3 Sign(Vector3 value) => new(value.X < 0 ? -1 : 1, value.Y < 0 ? -1 : 1, value.Z < 0 ? -1 : 1);
}
