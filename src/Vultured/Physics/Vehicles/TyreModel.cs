using System.Numerics;

namespace Vultured.Physics;

/// <summary>How a road surface changes a tyre: grip multiplies both friction coefficients, rolling resistance replaces the tyre's.</summary>
public sealed record TyreSurface(string Name, float Grip, float RollingResistance)
{
    public static TyreSurface Asphalt { get; } = new("asphalt", 1.0f, 0.012f);
    public static TyreSurface Grass { get; } = new("grass", 0.55f, 0.06f);
    public static TyreSurface Gravel { get; } = new("gravel", 0.65f, 0.03f);
    public static TyreSurface Ice { get; } = new("ice", 0.12f, 0.01f);
}

/// <summary>
/// Maps <see cref="PhysicsMaterial"/>s to <see cref="TyreSurface"/>s. A collider whose material has no entry, or no
/// collider handle (heightfields), uses <see cref="Default"/>. Several vehicles can share one table.
/// </summary>
public sealed class TyreSurfaceTable
{
    private readonly Dictionary<PhysicsMaterial, TyreSurface> _surfaces = [];

    public TyreSurface Default { get; set; } = TyreSurface.Asphalt;

    /// <summary>Incremented on every change, so a backend that copies the table knows when to copy it again.</summary>
    public int Version { get; private set; }

    public IReadOnlyDictionary<PhysicsMaterial, TyreSurface> Entries => _surfaces;

    public void Set(PhysicsMaterial material, TyreSurface surface)
    {
        ArgumentNullException.ThrowIfNull(material);
        ArgumentNullException.ThrowIfNull(surface);
        VehicleMath.RequireRange(surface.Grip, nameof(surface.Grip), 0);
        VehicleMath.RequireRange(surface.RollingResistance, nameof(surface.RollingResistance), 0, 1);
        _surfaces[material] = surface;
        Version++;
    }

    public bool Remove(PhysicsMaterial material)
    {
        var removed = _surfaces.Remove(material);
        if (removed) Version++;
        return removed;
    }

    public TyreSurface Lookup(PhysicsMaterial? material) =>
        material is not null && _surfaces.TryGetValue(material, out var surface) ? surface : Default;
}

/// <summary>Tyre force math of the raycast backend, pure functions so they can be tested alone.</summary>
public static class TyreModel
{
    /// <summary>Pacejka's magic formula with D = 1: sin(C·atan(B·x − E·(B·x − atan(B·x)))).</summary>
    public static float MagicFormula(float x, float b, float c, float e)
    {
        var bx = b * x;
        return MathF.Sin(c * MathF.Atan(bx - e * (bx - MathF.Atan(bx))));
    }

    /// <summary>The stiffness B that puts the magic formula's peak at x = 1 for shape <paramref name="c"/> (1..2) and curvature <paramref name="e"/> (below 1).</summary>
    public static float PeakStiffness(float c, float e)
    {
        // The peak is where the atan argument reaches tan(π / 2C); B·1 − E·(B − atan B) rises monotonically for E < 1.
        var target = MathF.Tan(MathF.PI / (2 * c));
        float low = 0, high = 1;
        while (high - e * (high - MathF.Atan(high)) < target && high < 1e4f) high *= 2;
        for (var i = 0; i < 40; i++)
        {
            var mid = (low + high) / 2;
            if (mid - e * (mid - MathF.Atan(mid)) < target) low = mid; else high = mid;
        }
        return (low + high) / 2;
    }

    /// <summary>
    /// Longitudinal slip ratio: (wheel surface speed − ground speed) / ground speed, with the ground speed floored at
    /// <paramref name="lowSpeed"/> so a wheel near standstill does not produce huge ratios. Positive means traction.
    /// </summary>
    public static float SlipRatio(float wheelSurfaceSpeed, float groundSpeed, float lowSpeed) =>
        (wheelSurfaceSpeed - groundSpeed) / MathF.Max(MathF.Abs(groundSpeed), lowSpeed);

    /// <summary>Slip angle in radians between the wheel's heading and its travel; positive when it slides to its right.</summary>
    public static float SlipAngle(float forwardSpeed, float lateralSpeed, float lowSpeed) =>
        MathF.Atan2(lateralSpeed, MathF.Max(MathF.Abs(forwardSpeed), lowSpeed));

    /// <summary>
    /// Combined-slip force in newtons: X along the wheel's heading (positive pushes forward), Y towards its right.
    /// Both slips are normalised by their peaks and combined into one slip s; each axis then takes its own magic formula
    /// of s in proportion to its share of s. The forces always lie inside the friction ellipse with semi-axes
    /// grip × μ × load, and touch it at the peak.
    /// </summary>
    public static Vector2 CombinedForce(float slipRatio, float slipAngle, float load, TyreDescription tyre, float grip = 1)
    {
        if (load <= 0) return Vector2.Zero;
        var sx = slipRatio / tyre.PeakSlipRatio;
        var sy = MathF.Tan(Math.Clamp(slipAngle, -1.5f, 1.5f)) / MathF.Tan(float.DegreesToRadians(tyre.PeakSlipAngleDegrees));
        var s = MathF.Sqrt(sx * sx + sy * sy);
        if (s < 1e-7f) return Vector2.Zero;
        var fx = MagicFormula(s, PeakStiffness(tyre.LongitudinalShape, tyre.Curvature), tyre.LongitudinalShape, tyre.Curvature);
        var fy = MagicFormula(s, PeakStiffness(tyre.LateralShape, tyre.Curvature), tyre.LateralShape, tyre.Curvature);
        return new Vector2(
            grip * tyre.LongitudinalGrip * load * fx * sx / s,
            -grip * tyre.LateralGrip * load * fy * sy / s);
    }
}

/// <summary>Suspension and drivetrain formulas shared by the backends and the tests.</summary>
