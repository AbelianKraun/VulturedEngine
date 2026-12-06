using System.Numerics;
using Vultured.Physics;

namespace Vultured;

/// <summary>
/// The serialised vehicle component: a four-wheel car built from a few numbers, editable in the editor. In Play the
/// runtime turns it into a <see cref="Vehicle"/> through <see cref="ToDescription"/>; scripts reach the live car with
/// <see cref="AppServices.GetVehicle"/> and can change every value of its <see cref="Vehicle.Description"/>.
/// </summary>
public sealed record VehicleSettings
{
    public VehicleBackend Backend { get; init; } = VehicleBackend.Raycast;
    public float Mass { get; init; } = 1350;
    public DriveLayout Layout { get; init; } = DriveLayout.RearWheelDrive;
    public DifferentialType Differential { get; init; } = DifferentialType.LimitedSlip;
    public float PeakTorque { get; init; } = 330;
    public float PeakTorqueRpm { get; init; } = 4200;
    public float RedlineRpm { get; init; } = 6800;
    public bool AutomaticGearbox { get; init; } = true;
    public float WheelRadius { get; init; } = 0.33f;
    public float Wheelbase { get; init; } = 2.6f;
    public float Track { get; init; } = 1.52f;
    public float SuspensionStiffness { get; init; } = 36000;
    public float SuspensionDamping { get; init; } = 2600;
    public float SuspensionTravel { get; init; } = 0.22f;
    public float FrontAntiRoll { get; init; } = 9000;
    public float RearAntiRoll { get; init; } = 6000;

    /// <summary>Multiplies both tyre friction coefficients.</summary>
    public float Grip { get; init; } = 1;

    public float MaxSteerDegrees { get; init; } = 34;
    public float BrakeTorque { get; init; } = 9000;
    public float BrakeFrontBias { get; init; } = 0.65f;
    public float HandbrakeTorque { get; init; } = 3000;

    /// <summary>Adds the procedural body, cabin and wheels under the node.</summary>
    public bool ProceduralBody { get; init; } = true;

    public Vector4 BodyColor { get; init; } = new(0.75f, 0.08f, 0.06f, 1);

    /// <summary>Keyboard and gamepad drive the car without a script (WASD, Space, Q/E or triggers and stick).</summary>
    public bool PlayerControlled { get; init; }

    /// <summary>The scene camera chases the car.</summary>
    public bool FollowCamera { get; init; }

    /// <summary>Plays the procedural engine sound.</summary>
    public bool EngineSound { get; init; }

    /// <summary>Parks the car with the handbrake on until something drives it.</summary>
    public bool Parked { get; init; }

    /// <summary>A full description with these values on the <see cref="VehicleDescription.Sedan"/> defaults.</summary>
    public VehicleDescription ToDescription()
    {
        VehicleMath.RequireRange(Track, "track", 0.3f, 5);
        VehicleMath.RequireRange(Wheelbase, "wheelbase", 0.5f, 10);
        VehicleMath.RequireRange(WheelRadius, "wheelRadius", 0.1f, 1.5f);
        VehicleMath.RequireRange(PeakTorque, "peakTorque", 1, 100000);
        VehicleMath.RequireRange(RedlineRpm, "redlineRpm", 2000, 30000);
        VehicleMath.RequireRange(PeakTorqueRpm, "peakTorqueRpm", 500, RedlineRpm);
        VehicleMath.RequireRange(Grip, "grip", 0, 10);
        var description = VehicleDescription.Sedan(Layout);
        var scale = Wheelbase / 2.6f;
        description.Chassis.Mass = Mass;
        description.Chassis.Size = description.Chassis.Size with { X = Track + 0.24f, Z = MathF.Max(1, Wheelbase + 1.7f) };
        description.Chassis.CenterOfMass *= new Vector3(1, 1, scale);
        foreach (var wheel in description.Wheels)
        {
            wheel.Position = new Vector3(MathF.Sign(wheel.Position.X) * Track / 2, wheel.Position.Y - 0.33f + WheelRadius,
                MathF.Sign(wheel.Position.Z) * Wheelbase / 2);
            wheel.Radius = WheelRadius;
            wheel.Stiffness = SuspensionStiffness;
            wheel.Damping = SuspensionDamping;
            wheel.ReboundDamping = SuspensionDamping * 1.3f;
            wheel.Travel = MathF.Min(SuspensionTravel, wheel.RestLength);
            wheel.Tyre.LongitudinalGrip *= Grip;
            wheel.Tyre.LateralGrip *= Grip;
        }
        description.Differential.Type = Differential;
        description.Engine.RedlineRpm = RedlineRpm;
        description.Engine.TorqueCurve = EngineDescription.ShapedCurve(PeakTorque, PeakTorqueRpm, RedlineRpm);
        description.Gearbox.Automatic = AutomaticGearbox;
        description.Gearbox.UpshiftRpm = RedlineRpm * 0.93f;
        description.Gearbox.DownshiftRpm = MathF.Min(description.Gearbox.DownshiftRpm, RedlineRpm * 0.45f);
        description.Steering.MaxAngleDegrees = MaxSteerDegrees;
        description.Brakes.MaxTorque = BrakeTorque;
        description.Brakes.FrontBias = BrakeFrontBias;
        description.Brakes.HandbrakeTorque = HandbrakeTorque;
        description.FrontAntiRoll = FrontAntiRoll;
        description.RearAntiRoll = RearAntiRoll;
        description.Validate();
        return description;
    }
}
