using System.Numerics;
using Vultured.Physics;
using Xunit.Abstractions;

namespace Vultured.Tests;

public sealed class VehicleMathTests
{
    private static readonly TyreDescription Tyre = new();

    [Theory]
    [InlineData(1.3f, 0f)]
    [InlineData(1.5f, 0f)]
    [InlineData(1.65f, 0.3f)]
    [InlineData(1.2f, -1f)]
    public void Magic_formula_peaks_at_one_and_slides_at_sin_c_half_pi(float c, float e)
    {
        var b = TyreModel.PeakStiffness(c, e);
        Assert.Equal(1, TyreModel.MagicFormula(1, b, c, e), 4);
        Assert.True(TyreModel.MagicFormula(0.9f, b, c, e) < 1);
        Assert.True(TyreModel.MagicFormula(1.1f, b, c, e) < 1);
        Assert.Equal(0, TyreModel.MagicFormula(0, b, c, e), 6);
        Assert.Equal(-TyreModel.MagicFormula(0.4f, b, c, e), TyreModel.MagicFormula(-0.4f, b, c, e), 6);
        Assert.Equal(MathF.Sin(c * MathF.PI / 2), TyreModel.MagicFormula(1e5f, b, c, e), 2);
    }

    [Fact]
    public void Slip_ratio_and_angle_follow_the_wheel_and_floor_the_speed()
    {
        Assert.Equal(0.1f, TyreModel.SlipRatio(22, 20, 2), 5);
        Assert.Equal(-1f, TyreModel.SlipRatio(0, 20, 2), 5);
        Assert.Equal(0, TyreModel.SlipRatio(20, 20, 2), 5);
        // At a crawl the denominator is the low-speed floor, so a locked wheel gives a small ratio, not -1.
        Assert.Equal(-0.05f, TyreModel.SlipRatio(0, 0.1f, 2), 5);
        Assert.Equal(MathF.Atan(0.5f), TyreModel.SlipAngle(10, 5, 2), 5);
        Assert.Equal(MathF.Atan(0.5f), TyreModel.SlipAngle(-10, 5, 2), 5);
        Assert.Equal(MathF.Atan2(1, 2), TyreModel.SlipAngle(0, 1, 2), 5);
    }

    [Fact]
    public void Pure_slips_peak_at_their_grip_and_point_against_the_slide()
    {
        const float load = 4000;
        var traction = TyreModel.CombinedForce(Tyre.PeakSlipRatio, 0, load, Tyre);
        Assert.Equal(Tyre.LongitudinalGrip * load, traction.X, 1);
        Assert.Equal(0, traction.Y, 3);
        var braking = TyreModel.CombinedForce(-Tyre.PeakSlipRatio, 0, load, Tyre);
        Assert.Equal(-traction.X, braking.X, 1);
        var cornering = TyreModel.CombinedForce(0, float.DegreesToRadians(Tyre.PeakSlipAngleDegrees), load, Tyre);
        Assert.Equal(-Tyre.LateralGrip * load, cornering.Y, 1); // Sliding right, pushed left.
        Assert.Equal(0, cornering.X, 3);
        Assert.Equal(0.5f * traction.X, TyreModel.CombinedForce(Tyre.PeakSlipRatio, 0, load, Tyre, grip: 0.5f).X, 1);
        Assert.Equal(Vector2.Zero, TyreModel.CombinedForce(0.2f, 0.1f, 0, Tyre));
    }

    [Fact]
    public void Combined_slip_stays_inside_the_friction_ellipse()
    {
        const float load = 3000;
        for (var ratio = -1f; ratio <= 1f; ratio += 0.05f)
        for (var angle = -0.6f; angle <= 0.6f; angle += 0.05f)
        {
            var force = TyreModel.CombinedForce(ratio, angle, load, Tyre);
            var x = force.X / (Tyre.LongitudinalGrip * load);
            var y = force.Y / (Tyre.LateralGrip * load);
            Assert.True(x * x + y * y <= 1.0001f, $"slip {ratio}, {angle}: {x * x + y * y}");
        }
        // Braking while cornering takes grip from the corner.
        var pure = TyreModel.CombinedForce(0, 0.1f, load, Tyre);
        var combined = TyreModel.CombinedForce(-0.1f, 0.1f, load, Tyre);
        Assert.True(MathF.Abs(combined.Y) < MathF.Abs(pure.Y));
    }

    [Fact]
    public void Suspension_is_a_spring_damper_with_a_bump_stop_that_never_pulls()
    {
        var wheel = new WheelDescription { Stiffness = 30000, Damping = 2000, ReboundDamping = 3000, Travel = 0.2f, RestLength = 0.3f };
        Assert.Equal(3000, VehicleMath.SuspensionForce(wheel, 0.1f, 0), 2);
        Assert.Equal(3000 + 2000 * 0.5f, VehicleMath.SuspensionForce(wheel, 0.1f, 0.5f), 2);
        Assert.Equal(3000 - 3000 * 0.5f, VehicleMath.SuspensionForce(wheel, 0.1f, -0.5f), 2);
        Assert.Equal(0, VehicleMath.SuspensionForce(wheel, 0.1f, -5f));
        Assert.Equal(0, VehicleMath.SuspensionForce(wheel, 0, 1));
        Assert.Equal(30000 * 0.25f + 10 * 30000 * 0.05f, VehicleMath.SuspensionForce(wheel, 0.25f, 0), 1);
        Assert.Equal(1500, VehicleMath.AntiRollForce(0.15f, 0.05f, 15000), 2);
    }

    [Fact]
    public void Gearing_converts_between_wheel_speed_engine_rpm_and_road_speed()
    {
        var gearbox = new GearboxDescription();
        var wheelSpeed = 30f; // rad/s
        var rpm = VehicleMath.EngineRpm(wheelSpeed, gearbox.Ratio(2), gearbox.FinalDrive);
        Assert.Equal(30 * 2.19f * 3.6f * 60 / MathF.Tau, rpm, 1);
        Assert.Equal(wheelSpeed * 0.33f, VehicleMath.RoadSpeed(rpm, gearbox.Ratio(2), gearbox.FinalDrive, 0.33f), 3);
        Assert.Equal(-gearbox.ReverseRatio, gearbox.Ratio(-1));
        Assert.Equal(0, gearbox.Ratio(0));
        Assert.Equal(0, VehicleMath.RoadSpeed(3000, 0, 3.9f, 0.33f));
        // Top speed in first at the redline: about 65 km/h for the sedan.
        Assert.InRange(VehicleMath.RoadSpeed(6800, gearbox.Ratio(1), gearbox.FinalDrive, 0.33f) * 3.6f, 60, 66);
        Assert.Equal(330, new EngineDescription().TorqueAt(4200), 3);
        Assert.Equal(255, new EngineDescription().TorqueAt(1750), 3); // Halfway between 220 at 1000 and 290 at 2500.
        Assert.Equal(60 + 100 * 1.5f / 3.5f, VehicleMath.LimitedSlipCapacity(100, 2.5f, 60), 3);
    }

    [Fact]
    public void Vehicle_component_serialises_and_builds_its_description()
    {
        var scene = new Scene();
        var settings = new VehicleSettings
        {
            Backend = VehicleBackend.PhysX, Mass = 1100, Layout = DriveLayout.AllWheelDrive, Wheelbase = 2.4f, Track = 1.4f,
            WheelRadius = 0.3f, Grip = 0.8f, PeakTorque = 250, AutomaticGearbox = false, PlayerControlled = true,
        };
        scene.Root.Add(new Node("Car") { Components = new NodeComponents { Vehicle = settings } });
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(settings, loaded.Root.Children[0].Components!.Vehicle);

        var description = settings.ToDescription();
        Assert.Equal(1100, description.Chassis.Mass);
        Assert.Equal(DriveLayout.AllWheelDrive, description.Differential.Layout);
        Assert.False(description.Gearbox.Automatic);
        Assert.Equal(250, description.Engine.TorqueCurve.Max(point => point.Y), 3);
        Assert.All(description.Wheels, wheel =>
        {
            Assert.Equal(0.7f, MathF.Abs(wheel.Position.X), 4);
            Assert.Equal(1.2f, MathF.Abs(wheel.Position.Z), 4);
            Assert.Equal(0.3f, wheel.Radius);
            Assert.Equal(0.88f, wheel.Tyre.LongitudinalGrip, 4);
        });
        Assert.Throws<ArgumentException>(() => (settings with { Track = 0 }).ToDescription());
        Assert.Throws<ArgumentException>(() => (settings with { PeakTorqueRpm = 9000 }).ToDescription());
    }

    [Fact]
    public void Descriptions_validate_and_clone_deeply()
    {
        var sedan = VehicleDescription.Sedan();
        sedan.Validate();
        var copy = sedan.Clone();
        copy.Wheels[0].Tyre.LateralGrip = 0.2f;
        copy.Gearbox.Ratios[0] = 9;
        Assert.Equal(1.0f, sedan.Wheels[0].Tyre.LateralGrip);
        Assert.Equal(3.6f, sedan.Gearbox.Ratios[0]);
        sedan.Wheels[0].Travel = 1;
        Assert.Throws<ArgumentException>(sedan.Validate);
        var front = VehicleDescription.Sedan(DriveLayout.FrontWheelDrive);
        front.Wheels.RemoveAll(wheel => wheel.Axle == VehicleAxle.Front);
        Assert.Throws<ArgumentException>(front.Validate);
    }
}

[Collection("Physics")]
public sealed class VehicleSimulationTests(ITestOutputHelper output)
{
    private const float Frame = 1f / 60f;

    public static TheoryData<VehicleBackend> Backends => [VehicleBackend.Raycast, VehicleBackend.PhysX];

    private static bool Skip(VehicleBackend backend) =>
        !PhysicsWorld.IsNativeAvailable || backend == VehicleBackend.PhysX && !Vehicle.IsPhysXBackendAvailable;

    private static (PhysicsWorld World, Vehicle Car) Track(VehicleBackend backend, VehicleDescription? description = null)
    {
        var world = new PhysicsWorld();
        world.CreateStatic(new ColliderShape.Box(new(400, 2, 400)), new(0, -1, 0));
        var car = new Vehicle(world, description ?? VehicleDescription.Sedan(), new(0, 0.05f, 150), Quaternion.Identity, backend);
        Run(world, 1.5f); // Settle on the springs.
        return (world, car);
    }

    private static void Run(PhysicsWorld world, float seconds, Action? perFrame = null)
    {
        for (var t = 0f; t < seconds; t += Frame)
        {
            perFrame?.Invoke();
            world.Advance(Frame);
        }
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public void Accelerates_brakes_and_rests_without_drifting(VehicleBackend backend)
    {
        if (Skip(backend)) return;
        var (world, car) = Track(backend);
        using var _ = world;
        Assert.All(car.WheelStates, wheel => Assert.True(wheel.IsGrounded));
        Assert.InRange(car.Body.Position.Y, -0.1f, 0.2f);

        var start = car.Body.Position;
        var time = 0f;
        var reached100 = float.NaN;
        car.Throttle = 1;
        while (time < 20 && float.IsNaN(reached100))
        {
            world.Advance(Frame);
            time += Frame;
            if (car.SpeedKmh >= 100) reached100 = time;
        }
        output.WriteLine($"{backend}: 0-100 km/h in {reached100:F2} s, gear {car.Gear}, {car.EngineRpm:F0} rpm");
        Assert.InRange(reached100, 5, 14);
        Assert.True(car.Gear >= 2);
        Assert.True(MathF.Abs(car.Body.Position.X - start.X) < 1.5f, $"drifted sideways {car.Body.Position.X - start.X:F2} m");

        car.Throttle = 0;
        car.Brake = 1;
        var brakeStart = car.Body.Position;
        var brakeTime = 0f;
        while (car.SpeedKmh > 0.2f && brakeTime < 10)
        {
            world.Advance(Frame);
            brakeTime += Frame;
        }
        var distance = Vector3.Distance(brakeStart, car.Body.Position);
        output.WriteLine($"{backend}: stopped from 100 km/h in {distance:F1} m and {brakeTime:F2} s");
        Assert.InRange(distance, 25, 70);

        car.Brake = 0;
        Run(world, 1);
        var rest = car.Body.Position;
        var maxSpeed = 0f;
        Run(world, 3, () => maxSpeed = MathF.Max(maxSpeed, car.Body.LinearVelocity.Length()));
        output.WriteLine($"{backend}: drift {Vector3.Distance(rest, car.Body.Position) * 1000:F2} mm, peak speed {maxSpeed:F4} m/s");
        Assert.True(Vector3.Distance(rest, car.Body.Position) < 0.01f);
        Assert.True(maxSpeed < 0.02f);
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public void Handbrake_holds_the_car_on_a_slope(VehicleBackend backend)
    {
        if (Skip(backend)) return;
        using var world = new PhysicsWorld();
        var slope = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.Atan(0.12f));
        world.CreateStatic(new ColliderShape.Box(new(60, 2, 60)), new(0, -1, 0), slope);
        using var car = new Vehicle(world, VehicleDescription.Sedan(), Vector3.Transform(new(0, 0.1f, 0), slope), slope, backend)
        {
            Handbrake = 1,
            Brake = 1,
        };
        Run(world, 2);
        car.Brake = 0;
        Run(world, 1);
        var parked = car.Body.Position;
        Run(world, 3);
        output.WriteLine($"{backend}: crept {Vector3.Distance(parked, car.Body.Position) * 1000:F2} mm on 12%");
        Assert.True(Vector3.Distance(parked, car.Body.Position) < 0.02f);
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public void Steering_turns_the_car_the_requested_way(VehicleBackend backend)
    {
        if (Skip(backend)) return;
        var (world, car) = Track(backend);
        using var _ = world;
        car.Throttle = 0.4f;
        Run(world, 3);
        car.Steering = 1; // Right.
        Run(world, 2);
        var heading = car.Forward;
        output.WriteLine($"{backend}: heading {heading}, speed {car.SpeedKmh:F0} km/h");
        Assert.True(heading.X > 0.3f, $"heading {heading}");
        Assert.All(car.WheelStates, wheel => Assert.True(wheel.IsGrounded));
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public void Ice_and_a_weaker_engine_changed_by_script_slow_the_launch(VehicleBackend backend)
    {
        if (Skip(backend)) return;
        float Launch(Action<Vehicle, PhysicsWorld> change)
        {
            var (world, car) = Track(backend);
            using var _ = world;
            change(car, world);
            car.Throttle = 1;
            Run(world, 3);
            return car.SpeedKmh;
        }
        var normal = Launch((_, _) => { });
        var weak = Launch((car, _) => car.Description.Engine.TorqueCurve = EngineDescription.ShapedCurve(90, 4200, 6800));
        var ice = Launch((car, _) => car.Surfaces.Default = TyreSurface.Ice);
        output.WriteLine($"{backend}: 3 s launch {normal:F1} km/h, weak engine {weak:F1}, on ice {ice:F1}");
        Assert.True(weak < normal * 0.8f);
        Assert.True(ice < normal * 0.5f);
    }

    [Fact]
    public void Controls_reverse_from_standstill_and_drive_forward_again()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        var (world, car) = Track(VehicleBackend.Raycast);
        using var _ = world;
        var back = new VehicleControls(0, 1, 0, 0, false, false);
        back.ApplyTo(car);
        Run(world, 2, () => back.ApplyTo(car));
        Assert.Equal(-1, car.Gear);
        Assert.True(car.ForwardSpeed < -1, $"speed {car.ForwardSpeed}");
        Assert.Equal(1, car.Throttle);
        // Forward pedal while reversing brakes first, then selects first gear near standstill.
        var drive = new VehicleControls(1, 0, 0, 0, false, false);
        Run(world, 3, () => drive.ApplyTo(car));
        Assert.True(car.Gear >= 1, $"gear {car.Gear}");
        Assert.True(car.ForwardSpeed > 1, $"speed {car.ForwardSpeed}");
        // A manual gearbox takes the shift flags.
        car.Description.Gearbox.Automatic = false;
        var before = car.Gear;
        new VehicleControls(0, 0, 0, 0, ShiftUp: true, ShiftDown: false).ApplyTo(car);
        Run(world, 0.5f);
        Assert.Equal(before + 1, car.Gear);
    }

    [Fact]
    public void Same_inputs_give_the_same_drive()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        Vector3 Drive()
        {
            var (world, car) = Track(VehicleBackend.Raycast);
            using var _ = world;
            car.Throttle = 0.8f;
            Run(world, 2);
            car.Steering = -0.6f;
            car.Handbrake = 0.5f;
            Run(world, 2);
            return car.Body.Position;
        }
        Assert.Equal(Drive(), Drive());
    }
}
