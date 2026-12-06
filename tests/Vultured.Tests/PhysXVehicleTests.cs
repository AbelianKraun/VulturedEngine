using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Skips the test when libmagicphysx.dll is missing or was built without the PhysX Vehicle2 exports.</summary>
public sealed class PhysXVehicleFactAttribute : FactAttribute
{
    public PhysXVehicleFactAttribute()
    {
        if (!PhysicsWorld.IsNativeAvailable)
            Skip = "libmagicphysx.dll is not built: run tools/build-physx.ps1 (needs Rust and the Visual Studio C++ tools).";
        else if (!Vehicle.IsPhysXBackendAvailable)
            Skip = "libmagicphysx.dll lacks the PhysX Vehicle2 exports: rerun tools/build-physx.ps1.";
    }
}

[Collection("Physics")]
public class PhysXVehicleTests
{
    private const float Frame = 1f / 60f;

    private static (PhysicsWorld World, Vehicle Car) Create(VehicleDescription? description = null)
    {
        var world = new PhysicsWorld();
        // Ground top at y = 0.
        world.CreateStatic(new ColliderShape.Box(new Vector3(2000, 1, 2000)), new Vector3(0, -0.5f, 0));
        var car = new Vehicle(world, description ?? VehicleDescription.Sedan(), new Vector3(0, 0.8f, 0), Quaternion.Identity,
            VehicleBackend.PhysX);
        return (world, car);
    }

    private static void Run(PhysicsWorld world, float seconds)
    {
        for (var i = 0; i < (int)MathF.Round(seconds / Frame); i++) world.Advance(Frame);
    }

    [PhysXVehicleFact]
    public void Full_throttle_reaches_a_plausible_speed()
    {
        var (world, car) = Create();
        using var _ = world;
        using var __ = car;
        Run(world, 1);
        car.Throttle = 1;
        Run(world, 5);

        // A 1400 kg, 280 N·m sedan does 0-100 km/h in roughly 7-10 s.
        Assert.InRange(car.SpeedKmh, 40, 110);
        Assert.True(car.ForwardSpeed > 0);
        Assert.True(car.Gear >= 2, $"gear {car.Gear}");
        Assert.All(car.WheelStates, w => Assert.True(w.IsGrounded));
        Assert.True(MathF.Abs(car.Body.Position.X) < 0.5f, $"drifted sideways to x = {car.Body.Position.X}");
    }

    [PhysXVehicleFact]
    public void Full_brake_stops_the_car()
    {
        var (world, car) = Create();
        using var _ = world;
        using var __ = car;
        Run(world, 1);
        car.Throttle = 1;
        Run(world, 4);
        Assert.True(car.ForwardSpeed > 10);

        car.Throttle = 0;
        car.Brake = 1;
        Run(world, 4);

        Assert.True(car.Body.LinearVelocity.Length() < 0.05f, $"still at {car.Body.LinearVelocity.Length()} m/s");
    }

    [PhysXVehicleFact]
    public void Without_input_the_car_rests()
    {
        var (world, car) = Create();
        using var _ = world;
        using var __ = car;
        Run(world, 2);
        var start = car.Body.Position;

        Run(world, 3);

        Assert.True(Vector3.Distance(start, car.Body.Position) < 0.01f, $"drifted {Vector3.Distance(start, car.Body.Position)} m");
        Assert.True(car.Body.LinearVelocity.Length() < 0.02f, $"moving at {car.Body.LinearVelocity.Length()} m/s");
        Assert.All(car.WheelStates, w => Assert.InRange(w.Compression, 0.01f, car.Description.Wheels[0].Travel));
    }

    [PhysXVehicleFact]
    public void A_weaker_torque_curve_set_at_runtime_slows_the_launch()
    {
        float SpeedAfterLaunch(bool weaken)
        {
            var (world, car) = Create();
            using var _ = world;
            using var __ = car;
            Run(world, 1);
            if (weaken)
            {
                // Full torque spins the rear tyres in first gear, so the launch is grip-limited: cut deep enough to fall
                // below the grip.
                var curve = car.Description.Engine.TorqueCurve;
                for (var i = 0; i < curve.Count; i++) curve[i] = curve[i] with { Y = curve[i].Y * 0.3f };
            }
            car.Throttle = 1;
            Run(world, 3);
            return car.ForwardSpeed;
        }

        var full = SpeedAfterLaunch(weaken: false);
        var weak = SpeedAfterLaunch(weaken: true);
        Assert.True(weak < full * 0.8f, $"full torque {full} m/s, 30% torque {weak} m/s");
    }

    [PhysXVehicleFact]
    public void Weaker_brakes_set_at_runtime_stop_the_car_later()
    {
        float StoppingDistance(float maxTorque)
        {
            var (world, car) = Create();
            using var _ = world;
            using var __ = car;
            Run(world, 1);
            car.Throttle = 1;
            Run(world, 3);
            car.Throttle = 0;
            car.Brake = 1;
            car.Description.Brakes.MaxTorque = maxTorque;
            var start = car.Body.Position;
            Run(world, 6);
            return Vector3.Distance(start, car.Body.Position);
        }

        var strong = StoppingDistance(9000);
        var weak = StoppingDistance(2000);
        Assert.True(weak > strong * 1.5f, $"9000 N·m stops in {strong} m, 2000 N·m in {weak} m");
    }

    [PhysXVehicleFact]
    public void Identical_runs_end_in_identical_poses()
    {
        (Vector3, Quaternion) Drive()
        {
            var (world, car) = Create();
            using var _ = world;
            using var __ = car;
            Run(world, 1);
            car.Throttle = 1;
            car.Steering = 0.4f;
            Run(world, 3);
            car.Throttle = 0.3f;
            car.Brake = 0.2f;
            car.Steering = -0.6f;
            Run(world, 2);
            return (car.Body.Position, car.Body.Rotation);
        }

        Assert.Equal(Drive(), Drive());
    }
}
