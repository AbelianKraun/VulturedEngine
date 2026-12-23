using System.Numerics;

namespace Vultured.Physics;

/// <summary>
/// Floats a dynamic body on Water components. The box around its shapes is cut into 27 cells; each cell under the surface
/// pushes up by the weight of the water it moves aside, at its own place, so the body bobs, tilts and rights itself. The
/// surface is sampled in nine columns, waves and ripples included.
/// </summary>
internal static class Buoyancy
{
    private const int Side = 3;
    private const int Cells = Side * Side * Side;

    /// <returns>The change of the linear and angular velocity in one step, on top of the gravity PhysX applies.</returns>
    internal static (Vector3 Linear, Vector3 Angular) Lift(PhysicsBody body, BodySplashes.WaterLookup waterAt, Vector3 gravity, float seconds)
    {
        var (offset, half, volume) = body.Bulk;
        if (volume <= 0 || gravity.Y >= 0) return default;
        var rotation = body.Rotation;
        var center = body.Position + Vector3.Transform(offset, rotation);
        if (waterAt(center, out var surface) is not { Current.Buoyancy: true } water || center.Y - half.Length() * 2 > surface) return default;

        // The most upright axis stacks the cells; its three cells share one sample of the surface.
        var up = Vector3.Transform(Vector3.UnitX * half.X, rotation);
        var u = Vector3.Transform(Vector3.UnitY * half.Y, rotation);
        var v = Vector3.Transform(Vector3.UnitZ * half.Z, rotation);
        if (Upright(u) > Upright(up)) (u, up) = (up, u);
        if (Upright(v) > Upright(up)) (v, up) = (up, v);
        var reach = (MathF.Abs(up.Y) + MathF.Abs(u.Y) + MathF.Abs(v.Y)) / Side;
        if (reach <= 0) return default;

        var centerOfMass = body.CenterOfMass;
        var under = 0f;
        var crossing = 0;
        var arm = Vector3.Zero;
        for (var i = -1; i <= 1; i++)
        for (var j = -1; j <= 1; j++)
        {
            var column = center + (u * i + v * j) * (2f / Side);
            var height = water.GetHeight(column.X, column.Z);
            if (float.IsNaN(height)) continue;
            for (var k = -1; k <= 1; k++)
            {
                var cell = column + up * (k * 2f / Side);
                var share = Math.Clamp((height - cell.Y) / (2 * reach) + 0.5f, 0, 1);
                if (share <= 0) continue;
                if (share < 1) crossing++;
                under += share;
                arm += (cell - centerOfMass) * share;
            }
        }
        if (under == 0) return default;

        var settings = water.Current;
        var mass = body.Mass;
        var cellWeight = settings.Density * -gravity.Y * body.DisplacedVolume / Cells;
        var (rise, turn) = ((IFluidBody)body).VelocityChange(Vector3.UnitY * (cellWeight * under * seconds),
            Vector3.Cross(arm, Vector3.UnitY) * (cellWeight * seconds));

        // The lift grows with depth like a spring. A light body makes it stiffer than the step can follow, so the step is
        // solved implicitly: for ordinary weights the share is almost 1.
        var stiffness = cellWeight * crossing / (2 * reach) * seconds * seconds / mass;
        var implicitShare = 1 / (1 + stiffness);
        var velocity = body.LinearVelocity;
        var weight = gravity.Y * body.GravityScale * seconds;
        var linear = new Vector3(0, (velocity.Y + rise.Y + weight) * implicitShare - velocity.Y - weight, 0);
        var spin = body.AngularVelocity;
        var angular = (spin + turn) * implicitShare - spin;

        // Water slows a light body more than a heavy one. At rest a floating body moves its own weight of water aside, so it
        // feels the whole drag whatever its density.
        var wet = under / Cells * MathF.Max(1, settings.Density * body.DisplacedVolume / mass);
        linear += (water.CurrentAt(center) - velocity) * ForceZones.Slowed(settings.LinearDrag * wet, seconds);
        angular -= spin * ForceZones.Slowed(settings.AngularDrag * wet, seconds);
        return (linear, angular);
    }

    // How much of an axis of the box points up, whatever its length.
    private static float Upright(Vector3 axis) => axis.LengthSquared() > 0 ? MathF.Abs(axis.Y) / axis.Length() : 0;
}
