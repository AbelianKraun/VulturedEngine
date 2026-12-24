using System.Numerics;

namespace Vultured.Physics;

/// <summary>What one wheel did in the latest fixed step. Written by the backend, read by visuals, HUD and scripts.</summary>
public sealed class VehicleWheelState
{
    public bool IsGrounded { get; internal set; }

    /// <summary>Distance from the strut mount to the wheel centre, between RestLength − Travel and RestLength.</summary>
    public float SuspensionLength { get; internal set; }

    /// <summary>How far the spring is compressed from its rest length, in metres.</summary>
    public float Compression { get; internal set; }

    /// <summary>Force the tyre presses on the ground with (suspension plus anti-roll), in newtons.</summary>
    public float Load { get; internal set; }

    public Vector3 ContactPoint { get; internal set; }
    public Vector3 ContactNormal { get; internal set; }
    public PhysicsBody? ContactBody { get; internal set; }
    public TyreSurface? Surface { get; internal set; }

    /// <summary>Spin in rad/s, positive when rolling forward.</summary>
    public float AngularVelocity { get; internal set; }

    /// <summary>Accumulated spin angle in radians, for the wheel visual.</summary>
    public float SpinAngle { get; internal set; }

    /// <summary>Road-wheel angle in radians, positive to the left.</summary>
    public float SteerAngle { get; internal set; }

    public float SlipRatio { get; internal set; }

    /// <summary>Slip angle in radians.</summary>
    public float SlipAngle { get; internal set; }

    /// <summary>Tyre force along the wheel's heading in newtons.</summary>
    public float LongitudinalForce { get; internal set; }

    /// <summary>Tyre force towards the wheel's right in newtons.</summary>
    public float LateralForce { get; internal set; }

    /// <summary>Sliding speed of the contact patch in m/s; skid marks start around 2.</summary>
    public float SlideSpeed { get; internal set; }
}

/// <summary>
/// One simulation of a <see cref="Vehicle"/>. <see cref="Step"/> runs in <see cref="PhysicsWorld.Stepping"/>, before PhysX
/// integrates the chassis, reads the vehicle's inputs and description, moves the chassis with forces or impulses and
/// fills <see cref="Vehicle.WheelStates"/>.
/// </summary>
internal abstract class VehicleSimulation : IDisposable
{
    protected VehicleSimulation(Vehicle vehicle) => Vehicle = vehicle;

    protected Vehicle Vehicle { get; }

    public abstract float EngineRpm { get; }

    /// <summary>-1 reverse, 0 neutral, 1.. forward.</summary>
    public abstract int Gear { get; }

    public abstract bool IsShifting { get; }

    /// <summary>Starts a change to <paramref name="gear"/>, already clamped to the gearbox range.</summary>
    public abstract void RequestGear(int gear);

    public abstract void Step(float dt);

    /// <summary>After PhysX moved the chassis; default nothing.</summary>
    public virtual void AfterStep(float dt) { }

    /// <summary>Stops wheels and engine after a teleport.</summary>
    public abstract void Reset();

    public virtual void Dispose() { }

    /// <summary>What <see cref="Read"/> needs to go on from this step.</summary>
    public virtual void Write(RecordWriter state) { }

    /// <summary>Goes back to a recorded step. A simulation that cannot starts over from <see cref="Reset"/>.</summary>
    public virtual void Read(RecordReader state) => Reset();
}

/// <summary>
/// A drivable car: a dynamic PhysX chassis box plus wheels, suspension, tyres and drivetrain from a
/// <see cref="VehicleDescription"/>. It steps with its <see cref="PhysicsWorld"/> (subscribed to its fixed steps), so
/// set <see cref="Throttle"/>, <see cref="Brake"/>, <see cref="Steering"/> and <see cref="Handbrake"/> each frame and call
/// <see cref="PhysicsWorld.Advance"/> as usual. Dispose removes the car from the world.
/// </summary>
public sealed class Vehicle : IDisposable
{
    private readonly VehicleWheelState[] _wheels;
    private readonly WheelPose[] _previousPoses;
    private readonly WheelPose[] _poses;
    private readonly VehicleSimulation _simulation;
    private readonly PhysicsCollider _collider;
    private ChassisDescription _appliedChassis;
    private float _throttle, _brake, _steering, _handbrake, _clutchPedal;
    private bool _disposed;

    public Vehicle(PhysicsWorld world, VehicleDescription description, Vector3 position, Quaternion rotation,
        VehicleBackend backend = VehicleBackend.Raycast, PhysicsMaterial? chassisMaterial = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(description);
        description.Validate();
        if (!Enum.IsDefined(backend)) throw new ArgumentOutOfRangeException(nameof(backend));
        World = world;
        Description = description;
        Backend = backend;
        _wheels = description.Wheels.Select(_ => new VehicleWheelState()).ToArray();
        _poses = new WheelPose[_wheels.Length];
        _previousPoses = new WheelPose[_wheels.Length];

        var chassis = description.Chassis;
        Body = world.CreateDynamic(new ColliderShape.Box(chassis.Size), position, rotation, chassisMaterial);
        _collider = Body.Colliders[0];
        _collider.Offset = chassis.ColliderOffset;
        _appliedChassis = chassis.Clone();
        ApplyMassProperties(chassis);
        Body.Tag = this;
        try
        {
            _simulation = backend == VehicleBackend.PhysX ? new PhysXVehicleSimulation(this) : new RaycastVehicleSimulation(this);
        }
        catch
        {
            Body.Destroy();
            throw;
        }
        for (var i = 0; i < _wheels.Length; i++)
        {
            var wheel = description.Wheels[i];
            _wheels[i].SuspensionLength = wheel.RestLength;
            _poses[i] = _previousPoses[i] = new WheelPose(wheel.RestLength, 0, 0);
        }
        world.Stepping += OnStepping;
        world.Stepped += OnStepped;
        world.Vehicles.Add(this);
    }

    /// <summary>Whether <see cref="VehicleBackend.PhysX"/> can be used: libmagicphysx was built with the Vehicle2 exports.</summary>
    public static bool IsPhysXBackendAvailable => PhysXVehicleSimulation.IsAvailable;

    public PhysicsWorld World { get; }
    public PhysicsBody Body { get; }
    public VehicleBackend Backend { get; }

    /// <summary>The live description: edits apply from the next fixed step. Wheel count and order cannot change.</summary>
    public VehicleDescription Description { get; }

    /// <summary>Tyre grip per ground material. Assign a shared table to several cars.</summary>
    public TyreSurfaceTable Surfaces { get; set; } = new();

    public IReadOnlyList<VehicleWheelState> WheelStates => _wheels;

    /// <summary>Accelerator pedal, 0 to 1.</summary>
    public float Throttle { get => _throttle; set => _throttle = Clamp01(value); }

    /// <summary>Brake pedal, 0 to 1.</summary>
    public float Brake { get => _brake; set => _brake = Clamp01(value); }

    /// <summary>Steering wheel, -1 (full left) to 1 (full right).</summary>
    public float Steering { get => _steering; set => _steering = float.IsFinite(value) ? Math.Clamp(value, -1, 1) : 0; }

    /// <summary>Handbrake lever on the rear wheels, 0 to 1.</summary>
    public float Handbrake { get => _handbrake; set => _handbrake = Clamp01(value); }

    /// <summary>Clutch pedal, 0 (released, the automatic clutch decides) to 1 (fully pressed, engine disconnected).</summary>
    public float ClutchPedal { get => _clutchPedal; set => _clutchPedal = Clamp01(value); }

    /// <summary>-1 reverse, 0 neutral, 1 and up forward.</summary>
    public int Gear => _simulation.Gear;

    public bool IsShifting => _simulation.IsShifting;
    public float EngineRpm => _simulation.EngineRpm;

    /// <summary>Chassis velocity along its forward axis in m/s; negative when reversing.</summary>
    public float ForwardSpeed => Vector3.Dot(Body.LinearVelocity, Forward);

    public float SpeedKmh => MathF.Abs(ForwardSpeed) * 3.6f;

    /// <summary>World direction of the chassis' -Z axis after the latest step.</summary>
    public Vector3 Forward => Vector3.Transform(-Vector3.UnitZ, Body.Rotation);

    /// <summary>Changes to <paramref name="gear"/> (clamped to reverse..top) through the clutch, taking the shift time.</summary>
    public void SetGear(int gear)
    {
        ThrowIfDisposed();
        _simulation.RequestGear(Math.Clamp(gear, -1, Description.Gearbox.Ratios.Count));
    }

    public void ShiftUp() => SetGear(Gear + 1);
    public void ShiftDown() => SetGear(Gear - 1);

    /// <summary>Teleports the car, standing still, and stops wheels and engine.</summary>
    public void Reset(Vector3 position, Quaternion rotation)
    {
        ThrowIfDisposed();
        Body.SetPose(position, rotation);
        Body.LinearVelocity = Vector3.Zero;
        Body.AngularVelocity = Vector3.Zero;
        _simulation.Reset();
    }

    /// <summary>
    /// Pose of wheel <paramref name="index"/> in chassis space, interpolated between the last two steps like
    /// <see cref="PhysicsBody.GetInterpolatedPose"/>: dropped by the suspension, steered and spun about its axle (X).
    /// </summary>
    public void GetWheelLocalPose(int index, float alpha, out Vector3 position, out Quaternion rotation)
    {
        var wheel = Description.Wheels[index];
        var a = _previousPoses[index];
        var b = _poses[index];
        var length = float.Lerp(a.Length, b.Length, alpha);
        var steer = float.Lerp(a.Steer, b.Steer, alpha);
        // Spin is cumulative; interpolate the short way so a wrap does not spin the visual backwards.
        var turn = b.Spin - a.Spin;
        var spin = a.Spin + alpha * (turn - MathF.Tau * MathF.Round(turn / MathF.Tau));
        position = wheel.Position - Vector3.UnitY * length;
        // Spin about the axle first, then steer about the strut. Rolling forward (-Z) turns the top towards -Z: -X rotation.
        rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, steer) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -spin));
    }

    /// <summary>World pose of wheel <paramref name="index"/>, interpolated with the chassis.</summary>
    public void GetWheelWorldPose(int index, float alpha, out Vector3 position, out Quaternion rotation)
    {
        Body.GetInterpolatedPose(alpha, out var chassisPosition, out var chassisRotation);
        GetWheelLocalPose(index, alpha, out var local, out var localRotation);
        position = chassisPosition + Vector3.Transform(local, chassisRotation);
        rotation = Quaternion.Normalize(chassisRotation * localRotation);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        World.Stepping -= OnStepping;
        World.Stepped -= OnStepped;
        World.Vehicles.Remove(this);
        _simulation.Dispose();
        if (!Body.IsDestroyed) Body.Destroy();
    }

    internal VehicleWheelState[] Wheels => _wheels;

    /// <summary>The pedals, the wheels and the drivetrain after a step. The chassis is a body like any other.</summary>
    internal void Write(RecordWriter state)
    {
        foreach (var pedal in (ReadOnlySpan<float>)[_throttle, _brake, _steering, _handbrake, _clutchPedal]) state.Write(pedal);
        foreach (var wheel in _wheels)
        {
            state.Write(wheel.SuspensionLength);
            state.Write(wheel.SteerAngle);
            state.Write(wheel.SpinAngle);
            state.Write(wheel.AngularVelocity);
            state.Write(wheel.IsGrounded);
        }
        _simulation.Write(state);
    }

    internal void Read(RecordReader state)
    {
        (_throttle, _brake, _steering, _handbrake, _clutchPedal) = (state.ReadFloat(), state.ReadFloat(), state.ReadFloat(), state.ReadFloat(), state.ReadFloat());
        var speeds = new float[_wheels.Length];
        for (var index = 0; index < _wheels.Length; index++)
        {
            var wheel = _wheels[index];
            (wheel.SuspensionLength, wheel.SteerAngle, wheel.SpinAngle) = (state.ReadFloat(), state.ReadFloat(), state.ReadFloat());
            (speeds[index], wheel.IsGrounded) = (state.ReadFloat(), state.ReadBool());
            _poses[index] = _previousPoses[index] = new WheelPose(wheel.SuspensionLength, wheel.SteerAngle, wheel.SpinAngle);
        }
        _simulation.Read(state);
        for (var index = 0; index < _wheels.Length; index++) _wheels[index].AngularVelocity = speeds[index];
    }

    private void OnStepping(float dt)
    {
        // A kinematic chassis, as while a replay moves it, takes no forces: its wheels stand as they are.
        if (Body.IsDestroyed || Body.IsKinematic) return;
        ApplyChassisChanges();
        _simulation.Step(dt);
    }

    private void OnStepped(float dt)
    {
        if (Body.IsDestroyed || Body.IsKinematic) return;
        _simulation.AfterStep(dt);
        for (var i = 0; i < _wheels.Length; i++)
        {
            _previousPoses[i] = _poses[i];
            var state = _wheels[i];
            _poses[i] = new WheelPose(state.SuspensionLength, state.SteerAngle, state.SpinAngle);
        }
    }

    private void ApplyChassisChanges()
    {
        var chassis = Description.Chassis;
        var applied = _appliedChassis;
        if (chassis.Size == applied.Size && chassis.ColliderOffset == applied.ColliderOffset && chassis.Mass == applied.Mass
            && chassis.CenterOfMass == applied.CenterOfMass && chassis.Inertia == applied.Inertia) return;
        if (chassis.Size != applied.Size) _collider.Shape = new ColliderShape.Box(chassis.Size);
        if (chassis.ColliderOffset != applied.ColliderOffset) _collider.Offset = chassis.ColliderOffset;
        if (chassis.Size != applied.Size || chassis.Mass != applied.Mass || chassis.CenterOfMass != applied.CenterOfMass
            || chassis.Inertia != applied.Inertia)
            ApplyMassProperties(chassis);
        _appliedChassis = chassis.Clone();
    }

    private void ApplyMassProperties(ChassisDescription chassis)
    {
        Body.Mass = chassis.Mass;
        Body.CenterOfMassOffset = chassis.CenterOfMass;
        var size = chassis.Size;
        // A solid box of the chassis' size, a fair stand-in for a car's mass spread when none is given.
        Body.InertiaTensor = chassis.Inertia == Vector3.Zero
            ? chassis.Mass / 12 * new Vector3(size.Y * size.Y + size.Z * size.Z, size.X * size.X + size.Z * size.Z, size.X * size.X + size.Y * size.Y)
            : chassis.Inertia;
        _appliedChassis = chassis.Clone();
    }

    private static float Clamp01(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private readonly record struct WheelPose(float Length, float Steer, float Spin);
}
