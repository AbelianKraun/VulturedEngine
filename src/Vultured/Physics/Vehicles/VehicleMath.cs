using System.Numerics;

namespace Vultured.Physics;

public static class VehicleMath
{
    public const float RpmPerRadianPerSecond = 60 / MathF.Tau;

    /// <summary>
    /// Spring-damper force in newtons pushing the chassis up: stiffness × compression plus damping × compression speed
    /// (the bump or rebound rate by direction), plus a bump stop ten times stiffer beyond the travel. Never pulls.
    /// </summary>
    public static float SuspensionForce(WheelDescription wheel, float compression, float compressionSpeed)
    {
        if (compression <= 0) return 0;
        var damping = compressionSpeed >= 0 ? wheel.Damping : wheel.ReboundDamping;
        var force = wheel.Stiffness * compression + damping * compressionSpeed;
        if (compression > wheel.Travel) force += 10 * wheel.Stiffness * (compression - wheel.Travel);
        return MathF.Max(0, force);
    }

    /// <summary>Anti-roll bar force added to the left wheel's load and taken from the right one.</summary>
    public static float AntiRollForce(float leftCompression, float rightCompression, float stiffness) =>
        (leftCompression - rightCompression) * stiffness;

    /// <summary>Engine speed in rpm that a wheel spinning at <paramref name="wheelRadiansPerSecond"/> imposes through the gearing.</summary>
    public static float EngineRpm(float wheelRadiansPerSecond, float gearRatio, float finalDrive) =>
        wheelRadiansPerSecond * gearRatio * finalDrive * RpmPerRadianPerSecond;

    /// <summary>Road speed in m/s at <paramref name="engineRpm"/> in a gear, with no slip.</summary>
    public static float RoadSpeed(float engineRpm, float gearRatio, float finalDrive, float wheelRadius) =>
        gearRatio == 0 ? 0 : engineRpm / RpmPerRadianPerSecond / (gearRatio * finalDrive) * wheelRadius;

    /// <summary>Piecewise-linear sample of (x, y) points sorted by x, clamped at both ends.</summary>
    public static float SampleCurve(IReadOnlyList<Vector2> points, float x)
    {
        if (points.Count == 0) return 0;
        if (x <= points[0].X) return points[0].Y;
        for (var i = 1; i < points.Count; i++)
            if (x <= points[i].X)
            {
                var a = points[i - 1];
                var b = points[i];
                return float.Lerp(a.Y, b.Y, (x - a.X) / (b.X - a.X));
            }
        return points[^1].Y;
    }

    /// <summary>
    /// Locking torque of a limited-slip differential: the preload plus the share of the input torque that lets the
    /// slower wheel take <paramref name="biasRatio"/> times the faster wheel's torque.
    /// </summary>
    public static float LimitedSlipCapacity(float inputTorque, float biasRatio, float preload) =>
        preload + MathF.Abs(inputTorque) * (biasRatio - 1) / (biasRatio + 1);

    internal static void RequireRange(float value, string name, float minimum, float maximum = float.MaxValue)
    {
        if (!float.IsFinite(value) || value < minimum || value > maximum)
            throw new ArgumentException($"{name} is outside the supported range [{minimum}, {maximum}].");
    }

    internal static void RequireFinite(Vector3 value, string name)
    {
        if (!float.IsFinite(value.X + value.Y + value.Z)) throw new ArgumentException($"{name} must be finite.");
    }
}
