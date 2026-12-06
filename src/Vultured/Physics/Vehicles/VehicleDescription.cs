using System.Numerics;

namespace Vultured.Physics;

/// <summary>Which simulation moves a <see cref="Vehicle"/>. Both read the same <see cref="VehicleDescription"/>.</summary>
public enum VehicleBackend
{
    /// <summary>Vultured code: sphere casts, spring-dampers, a Pacejka tyre and an impulse drivetrain, on a PhysX rigid body.</summary>
    Raycast,

    /// <summary>NVIDIA PhysX Vehicle2 (engine drive), compiled into libmagicphysx by tools/build-physx.ps1.</summary>
    PhysX,
}

public enum DriveLayout { FrontWheelDrive, RearWheelDrive, AllWheelDrive }

public enum DifferentialType { Open, LimitedSlip }

public enum VehicleAxle { Front, Rear }

/// <summary>
/// Everything that defines a car, in SI units (metres, kilograms, newtons, newton metres, seconds) and in chassis space:
/// origin on the ground under the middle of the car, +Y up, forward is -Z (like the camera), right is +X.
/// Every value is read again at each fixed step, so a script can change any of them while the car drives.
/// </summary>
public sealed class VehicleDescription
{
    public ChassisDescription Chassis { get; set; } = new();
    public List<WheelDescription> Wheels { get; set; } = [];
    public EngineDescription Engine { get; set; } = new();
    public GearboxDescription Gearbox { get; set; } = new();
    public ClutchDescription Clutch { get; set; } = new();
    public DifferentialDescription Differential { get; set; } = new();
    public SteeringDescription Steering { get; set; } = new();
    public BrakeDescription Brakes { get; set; } = new();

    /// <summary>Anti-roll bar stiffness of the front axle in N/m of compression difference between its two wheels.</summary>
    public float FrontAntiRoll { get; set; } = 9000;

    /// <summary>Anti-roll bar stiffness of the rear axle in N/m.</summary>
    public float RearAntiRoll { get; set; } = 6000;

    /// <summary>
    /// A 1350 kg rear-drive sedan with four wheels of radius 0.33 m on a 2.6 m wheelbase and a 1.52 m track,
    /// a 330 N·m engine and a six-speed automatic gearbox.
    /// </summary>
    public static VehicleDescription Sedan(DriveLayout layout = DriveLayout.RearWheelDrive)
    {
        var description = new VehicleDescription { Differential = new() { Layout = layout } };
        foreach (var (x, z, axle) in new[]
                 {
                     (-0.76f, -1.3f, VehicleAxle.Front), (0.76f, -1.3f, VehicleAxle.Front),
                     (-0.76f, 1.3f, VehicleAxle.Rear), (0.76f, 1.3f, VehicleAxle.Rear),
                 })
            description.Wheels.Add(new WheelDescription { Position = new(x, 0.55f, z), Axle = axle });
        return description;
    }

    /// <summary>A copy that shares nothing with this one.</summary>
    public VehicleDescription Clone() => new()
    {
        Chassis = Chassis.Clone(),
        Wheels = Wheels.Select(wheel => wheel.Clone()).ToList(),
        Engine = Engine.Clone(),
        Gearbox = Gearbox.Clone(),
        Clutch = Clutch.Clone(),
        Differential = Differential.Clone(),
        Steering = Steering.Clone(),
        Brakes = Brakes.Clone(),
        FrontAntiRoll = FrontAntiRoll,
        RearAntiRoll = RearAntiRoll,
    };

    /// <summary>Throws <see cref="ArgumentException"/> naming the first value outside its range.</summary>
    public void Validate()
    {
        Chassis.Validate();
        if (Wheels.Count is < 2 or > 16) throw new ArgumentException("A vehicle needs 2 to 16 wheels.");
        foreach (var wheel in Wheels) wheel.Validate();
        Engine.Validate();
        Gearbox.Validate();
        Clutch.Validate();
        Differential.Validate();
        Steering.Validate();
        Brakes.Validate();
        VehicleMath.RequireRange(FrontAntiRoll, nameof(FrontAntiRoll), 0);
        VehicleMath.RequireRange(RearAntiRoll, nameof(RearAntiRoll), 0);
        if (!Wheels.Any(wheel => Differential.Drives(wheel.Axle)))
            throw new ArgumentException($"The {Differential.Layout} layout drives no wheel of this vehicle.");
    }
}

public sealed class ChassisDescription
{
    public float Mass { get; set; } = 1350;

    /// <summary>Full size of the box collider in metres.</summary>
    public Vector3 Size { get; set; } = new(1.76f, 0.8f, 4.3f);

    /// <summary>Centre of the box collider in chassis space.</summary>
    public Vector3 ColliderOffset { get; set; } = new(0, 0.62f, 0);

    /// <summary>Centre of mass in chassis space. Lower is harder to roll over.</summary>
    public Vector3 CenterOfMass { get; set; } = new(0, 0.48f, -0.08f);

    /// <summary>Diagonal moment of inertia in kg·m² about the centre of mass; zero derives it from the box and the mass.</summary>
    public Vector3 Inertia { get; set; }

    /// <summary>Drag coefficient times frontal area (m²); the drag force is ½ ρ CdA v².</summary>
    public float DragArea { get; set; } = 0.68f;

    public float AirDensity { get; set; } = 1.225f;

    public ChassisDescription Clone() => (ChassisDescription)MemberwiseClone();

    internal void Validate()
    {
        VehicleMath.RequireRange(Mass, nameof(Mass), 1);
        VehicleMath.RequireRange(Size.X, "Size.X", 0.01f);
        VehicleMath.RequireRange(Size.Y, "Size.Y", 0.01f);
        VehicleMath.RequireRange(Size.Z, "Size.Z", 0.01f);
        VehicleMath.RequireFinite(ColliderOffset, nameof(ColliderOffset));
        VehicleMath.RequireFinite(CenterOfMass, nameof(CenterOfMass));
        VehicleMath.RequireRange(Inertia.X, "Inertia.X", 0);
        VehicleMath.RequireRange(Inertia.Y, "Inertia.Y", 0);
        VehicleMath.RequireRange(Inertia.Z, "Inertia.Z", 0);
        VehicleMath.RequireRange(DragArea, nameof(DragArea), 0);
        VehicleMath.RequireRange(AirDensity, nameof(AirDensity), 0);
    }
}

/// <summary>
/// One wheel and its suspension. The strut runs from <see cref="Position"/> straight down the chassis -Y axis; the
/// wheel centre sits <see cref="RestLength"/> below the mount with the spring unloaded and can rise by <see cref="Travel"/>.
/// Wheels whose X is negative are on the left. The front axle steers, the rear axle takes the handbrake.
/// </summary>
public sealed class WheelDescription
{
    /// <summary>Top of the suspension strut in chassis space.</summary>
    public Vector3 Position { get; set; }

    public VehicleAxle Axle { get; set; }
    public float Radius { get; set; } = 0.33f;
    public float Width { get; set; } = 0.22f;

    /// <summary>Wheel, tyre and brake disc in kg; with the radius it sets the spin inertia (0.6 m r²).</summary>
    public float Mass { get; set; } = 20;

    /// <summary>Spring length with no load, from the mount to the wheel centre.</summary>
    public float RestLength { get; set; } = 0.3f;

    /// <summary>How far the wheel can rise from <see cref="RestLength"/> before it hits the bump stop.</summary>
    public float Travel { get; set; } = 0.22f;

    /// <summary>Spring rate in N/m.</summary>
    public float Stiffness { get; set; } = 36000;

    /// <summary>Damping in N·s/m while the spring compresses.</summary>
    public float Damping { get; set; } = 2600;

    /// <summary>Damping in N·s/m while the spring extends.</summary>
    public float ReboundDamping { get; set; } = 3400;

    public TyreDescription Tyre { get; set; } = new();

    internal float SpinInertia => 0.6f * Mass * Radius * Radius;

    public WheelDescription Clone()
    {
        var copy = (WheelDescription)MemberwiseClone();
        copy.Tyre = Tyre.Clone();
        return copy;
    }

    internal void Validate()
    {
        VehicleMath.RequireFinite(Position, nameof(Position));
        if (!Enum.IsDefined(Axle)) throw new ArgumentException("Unknown wheel axle.");
        VehicleMath.RequireRange(Radius, nameof(Radius), 0.05f, 3);
        VehicleMath.RequireRange(Width, nameof(Width), 0.01f, 3);
        VehicleMath.RequireRange(Mass, nameof(Mass), 0.1f);
        VehicleMath.RequireRange(RestLength, nameof(RestLength), 0.01f, 5);
        VehicleMath.RequireRange(Travel, nameof(Travel), 0.001f, RestLength);
        VehicleMath.RequireRange(Stiffness, nameof(Stiffness), 1);
        VehicleMath.RequireRange(Damping, nameof(Damping), 0);
        VehicleMath.RequireRange(ReboundDamping, nameof(ReboundDamping), 0);
        ArgumentNullException.ThrowIfNull(Tyre);
        Tyre.Validate();
    }
}

/// <summary>
/// Simplified Pacejka "magic formula" tyre: each axis follows sin(C·atan(B·s − E·(B·s − atan(B·s)))) of the combined
/// normalised slip s, with B solved so the force peaks at <see cref="PeakSlipRatio"/> and <see cref="PeakSlipAngleDegrees"/>.
/// </summary>
public sealed class TyreDescription
{
    /// <summary>Peak friction coefficient along the tyre (traction and braking).</summary>
    public float LongitudinalGrip { get; set; } = 1.1f;

    /// <summary>Peak friction coefficient across the tyre (cornering).</summary>
    public float LateralGrip { get; set; } = 1.0f;

    /// <summary>Slip ratio (wheel surface speed minus ground speed, over ground speed) where traction peaks.</summary>
    public float PeakSlipRatio { get; set; } = 0.1f;

    /// <summary>Slip angle where cornering force peaks.</summary>
    public float PeakSlipAngleDegrees { get; set; } = 8;

    /// <summary>Magic formula shape C along the tyre, in (1, 2); the sliding force is sin(C·π/2) of the peak.</summary>
    public float LongitudinalShape { get; set; } = 1.35f;

    /// <summary>Magic formula shape C across the tyre, in (1, 2).</summary>
    public float LateralShape { get; set; } = 1.3f;

    /// <summary>Magic formula curvature E (below 1); positive values make the peak broader.</summary>
    public float Curvature { get; set; }

    /// <summary>Rolling resistance coefficient: a torque of Crr times load times radius opposes the spin.</summary>
    public float RollingResistance { get; set; } = 0.012f;

    /// <summary>
    /// Below this ground speed (m/s) slip uses this speed as the denominator, and at a fraction of it a static hold
    /// takes over, so a parked car does not jitter or creep.
    /// </summary>
    public float LowSpeed { get; set; } = 2;

    public TyreDescription Clone() => (TyreDescription)MemberwiseClone();

    internal void Validate()
    {
        VehicleMath.RequireRange(LongitudinalGrip, nameof(LongitudinalGrip), 0);
        VehicleMath.RequireRange(LateralGrip, nameof(LateralGrip), 0);
        VehicleMath.RequireRange(PeakSlipRatio, nameof(PeakSlipRatio), 0.005f, 2);
        VehicleMath.RequireRange(PeakSlipAngleDegrees, nameof(PeakSlipAngleDegrees), 0.5f, 45);
        VehicleMath.RequireRange(LongitudinalShape, nameof(LongitudinalShape), 1.001f, 1.999f);
        VehicleMath.RequireRange(LateralShape, nameof(LateralShape), 1.001f, 1.999f);
        VehicleMath.RequireRange(Curvature, nameof(Curvature), -10, 0.99f);
        VehicleMath.RequireRange(RollingResistance, nameof(RollingResistance), 0, 1);
        VehicleMath.RequireRange(LowSpeed, nameof(LowSpeed), 0.1f, 20);
    }
}

public sealed class EngineDescription
{
    /// <summary>Full-throttle torque in N·m at engine speeds in rpm, as (rpm, torque) points sorted by rpm; linear in between.</summary>
    public List<Vector2> TorqueCurve { get; set; } =
        [new(0, 180), new(1000, 220), new(2500, 290), new(4200, 330), new(5600, 315), new(6800, 260), new(7400, 0)];

    public float IdleRpm { get; set; } = 900;

    /// <summary>Fuel is cut above this speed.</summary>
    public float RedlineRpm { get; set; } = 6800;

    /// <summary>Crankshaft and flywheel in kg·m².</summary>
    public float Inertia { get; set; } = 0.2f;

    /// <summary>Drag torque at the redline with the throttle closed, falling linearly to zero at standstill.</summary>
    public float EngineBraking { get; set; } = 70;

    /// <summary>A curve with the same shape as the default one scaled to <paramref name="peakTorque"/> at <paramref name="peakRpm"/>.</summary>
    public static List<Vector2> ShapedCurve(float peakTorque, float peakRpm, float redlineRpm) =>
    [
        new(0, peakTorque * 0.55f), new(peakRpm * 0.24f, peakTorque * 0.67f), new(peakRpm * 0.6f, peakTorque * 0.88f),
        new(peakRpm, peakTorque), new(float.Lerp(peakRpm, redlineRpm, 0.55f), peakTorque * 0.95f),
        new(redlineRpm, peakTorque * 0.79f), new(redlineRpm * 1.09f, 0),
    ];

    public float TorqueAt(float rpm) => VehicleMath.SampleCurve(TorqueCurve, rpm);

    public EngineDescription Clone()
    {
        var copy = (EngineDescription)MemberwiseClone();
        copy.TorqueCurve = [.. TorqueCurve];
        return copy;
    }

    internal void Validate()
    {
        if (TorqueCurve is not { Count: >= 2 }) throw new ArgumentException("The torque curve needs at least two points.");
        for (var i = 0; i < TorqueCurve.Count; i++)
        {
            VehicleMath.RequireRange(TorqueCurve[i].X, "TorqueCurve rpm", 0, 100000);
            VehicleMath.RequireRange(TorqueCurve[i].Y, "TorqueCurve torque", 0, 100000);
            if (i > 0 && TorqueCurve[i].X <= TorqueCurve[i - 1].X) throw new ArgumentException("Torque curve rpm values must increase.");
        }
        VehicleMath.RequireRange(IdleRpm, nameof(IdleRpm), 100, 5000);
        VehicleMath.RequireRange(RedlineRpm, nameof(RedlineRpm), IdleRpm * 1.5f, 30000);
        VehicleMath.RequireRange(Inertia, nameof(Inertia), 0.01f);
        VehicleMath.RequireRange(EngineBraking, nameof(EngineBraking), 0);
    }
}

public sealed class GearboxDescription
{
    /// <summary>Forward gear ratios, first gear first.</summary>
    public List<float> Ratios { get; set; } = [3.6f, 2.19f, 1.5f, 1.15f, 0.92f, 0.76f];

    /// <summary>Reverse ratio as a positive number.</summary>
    public float ReverseRatio { get; set; } = 3.4f;

    public float FinalDrive { get; set; } = 3.6f;

    /// <summary>Fraction of the torque that reaches the wheels.</summary>
    public float Efficiency { get; set; } = 0.9f;

    /// <summary>Seconds with the clutch open while the gear changes.</summary>
    public float ShiftTime { get; set; } = 0.25f;

    /// <summary>Changes between forward gears on its own at <see cref="UpshiftRpm"/> and <see cref="DownshiftRpm"/>.</summary>
    public bool Automatic { get; set; } = true;

    public float UpshiftRpm { get; set; } = 6300;
    public float DownshiftRpm { get; set; } = 2600;

    /// <summary>Ratio of <paramref name="gear"/> without the final drive: negative in reverse (-1), zero in neutral (0).</summary>
    public float Ratio(int gear) => gear switch
    {
        < 0 => -ReverseRatio,
        0 => 0,
        _ => Ratios[Math.Min(gear, Ratios.Count) - 1],
    };

    public GearboxDescription Clone()
    {
        var copy = (GearboxDescription)MemberwiseClone();
        copy.Ratios = [.. Ratios];
        return copy;
    }

    internal void Validate()
    {
        if (Ratios is not { Count: >= 1 and <= 30 }) throw new ArgumentException("A gearbox needs 1 to 30 forward ratios.");
        foreach (var ratio in Ratios) VehicleMath.RequireRange(ratio, "gear ratio", 0.05f, 50);
        VehicleMath.RequireRange(ReverseRatio, nameof(ReverseRatio), 0.05f, 50);
        VehicleMath.RequireRange(FinalDrive, nameof(FinalDrive), 0.1f, 50);
        VehicleMath.RequireRange(Efficiency, nameof(Efficiency), 0.01f, 1);
        VehicleMath.RequireRange(ShiftTime, nameof(ShiftTime), 0, 5);
        VehicleMath.RequireRange(UpshiftRpm, nameof(UpshiftRpm), 1);
        VehicleMath.RequireRange(DownshiftRpm, nameof(DownshiftRpm), 0, UpshiftRpm);
    }
}

/// <summary>
/// An automatic (centrifugal) clutch: it starts to bite above idle and is fully closed at <see cref="EngageRpm"/>,
/// so the car pulls away without stalling. <see cref="Vehicle.ClutchPedal"/> opens it by hand.
/// </summary>
public sealed class ClutchDescription
{
    /// <summary>Most torque in N·m the closed clutch passes before it slips.</summary>
    public float MaxTorque { get; set; } = 650;

    public float EngageRpm { get; set; } = 2200;

    public ClutchDescription Clone() => (ClutchDescription)MemberwiseClone();

    internal void Validate()
    {
        VehicleMath.RequireRange(MaxTorque, nameof(MaxTorque), 1);
        VehicleMath.RequireRange(EngageRpm, nameof(EngageRpm), 1);
    }
}

public sealed class DifferentialDescription
{
    public DriveLayout Layout { get; set; } = DriveLayout.RearWheelDrive;
    public DifferentialType Type { get; set; } = DifferentialType.LimitedSlip;

    /// <summary>Share of the torque sent to the front axle with all-wheel drive.</summary>
    public float FrontShare { get; set; } = 0.4f;

    /// <summary>Limited slip: the slower wheel may take this many times the faster wheel's torque.</summary>
    public float BiasRatio { get; set; } = 2.5f;

    /// <summary>Limited slip: locking torque in N·m even without drive torque.</summary>
    public float Preload { get; set; } = 60;

    public bool Drives(VehicleAxle axle) => Layout switch
    {
        DriveLayout.FrontWheelDrive => axle == VehicleAxle.Front,
        DriveLayout.RearWheelDrive => axle == VehicleAxle.Rear,
        _ => true,
    };

    public DifferentialDescription Clone() => (DifferentialDescription)MemberwiseClone();

    internal void Validate()
    {
        if (!Enum.IsDefined(Layout) || !Enum.IsDefined(Type)) throw new ArgumentException("Unknown drive layout or differential type.");
        VehicleMath.RequireRange(FrontShare, nameof(FrontShare), 0, 1);
        VehicleMath.RequireRange(BiasRatio, nameof(BiasRatio), 1, 100);
        VehicleMath.RequireRange(Preload, nameof(Preload), 0);
    }
}

public sealed class SteeringDescription
{
    /// <summary>Road-wheel angle at full lock when standing still.</summary>
    public float MaxAngleDegrees { get; set; } = 34;

    /// <summary>Full lock shrinks as 1 / (1 + speed × this), speed in m/s: 0.05 halves it at 72 km/h.</summary>
    public float SpeedSensitivity { get; set; } = 0.05f;

    /// <summary>How fast the wheel turns, in full locks per second.</summary>
    public float Rate { get; set; } = 3.5f;

    /// <summary>0 keeps both front wheels parallel, 1 is full Ackermann (the inner wheel turns more).</summary>
    public float Ackermann { get; set; } = 1;

    /// <summary>Road-wheel angle in radians for a full-lock input at <paramref name="speed"/> m/s.</summary>
    public float MaxAngleAt(float speed) =>
        float.DegreesToRadians(MaxAngleDegrees) / (1 + MathF.Abs(speed) * SpeedSensitivity);

    public SteeringDescription Clone() => (SteeringDescription)MemberwiseClone();

    internal void Validate()
    {
        VehicleMath.RequireRange(MaxAngleDegrees, nameof(MaxAngleDegrees), 0, 80);
        VehicleMath.RequireRange(SpeedSensitivity, nameof(SpeedSensitivity), 0);
        VehicleMath.RequireRange(Rate, nameof(Rate), 0.01f);
        VehicleMath.RequireRange(Ackermann, nameof(Ackermann), 0, 1);
    }
}

public sealed class BrakeDescription
{
    /// <summary>Brake torque of all wheels together at full pedal, in N·m.</summary>
    public float MaxTorque { get; set; } = 9000;

    /// <summary>Share of <see cref="MaxTorque"/> on the front axle.</summary>
    public float FrontBias { get; set; } = 0.65f;

    /// <summary>Torque on each rear wheel with the handbrake fully on.</summary>
    public float HandbrakeTorque { get; set; } = 3000;

    public BrakeDescription Clone() => (BrakeDescription)MemberwiseClone();

    internal void Validate()
    {
        VehicleMath.RequireRange(MaxTorque, nameof(MaxTorque), 0);
        VehicleMath.RequireRange(FrontBias, nameof(FrontBias), 0, 1);
        VehicleMath.RequireRange(HandbrakeTorque, nameof(HandbrakeTorque), 0);
    }
}
