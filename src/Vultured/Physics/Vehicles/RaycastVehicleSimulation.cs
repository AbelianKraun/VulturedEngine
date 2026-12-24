using System.Numerics;

namespace Vultured.Physics;

/// <summary>
/// The <see cref="VehicleBackend.Raycast"/> backend. Each fixed step it sweeps a sphere of the wheel radius down every
/// strut, turns compression into spring-damper and anti-roll forces, and runs the tyres and drivetrain in substeps:
/// wheel spin integrates semi-implicitly against the linearised tyre force, the clutch and limited-slip differential
/// act as torque-capped impulses that lock the speeds they connect, and brakes are Coulomb torques that stop a wheel
/// without reversing it. The averaged tyre forces are capped so they cannot reverse a contact's slip in one step, and
/// below a fraction of <see cref="TyreDescription.LowSpeed"/> a static hold cancels the contact velocity and gravity's
/// pull along the ground, so a parked car neither jitters nor creeps.
/// </summary>
internal sealed class RaycastVehicleSimulation : VehicleSimulation
{
    private const int Substeps = 4;
    private const float StaticHoldFraction = 0.25f;

    private readonly WheelRuntime[] _runtime;
    private readonly QueryFilter _filter;
    private float _engineOmega;
    private int _gear = 1;
    private int _targetGear = 1;
    private float _shiftTimer;
    private float _steer;

    public RaycastVehicleSimulation(Vehicle vehicle) : base(vehicle)
    {
        _runtime = new WheelRuntime[vehicle.Description.Wheels.Count];
        _filter = new QueryFilter { Ignore = vehicle.Body };
        Reset();
    }

    public override float EngineRpm => _engineOmega * VehicleMath.RpmPerRadianPerSecond;
    public override int Gear => _gear;
    public override bool IsShifting => _shiftTimer > 0;

    public override void RequestGear(int gear)
    {
        if (IsShifting ? gear == _targetGear : gear == _gear) return;
        _targetGear = gear;
        _shiftTimer = MathF.Max(Vehicle.Description.Gearbox.ShiftTime, 1e-4f);
    }

    public override void Reset()
    {
        _engineOmega = Vehicle.Description.Engine.IdleRpm / VehicleMath.RpmPerRadianPerSecond;
        _shiftTimer = 0;
        _gear = _targetGear = 1;
        _steer = 0;
        foreach (var state in Vehicle.Wheels) state.AngularVelocity = 0;
    }

    public override void Write(RecordWriter state)
    {
        state.Write(_engineOmega);
        state.Write(_gear);
        state.Write(_targetGear);
        state.Write(_shiftTimer);
        state.Write(_steer);
    }

    public override void Read(RecordReader state) =>
        (_engineOmega, _gear, _targetGear, _shiftTimer, _steer) = (state.ReadFloat(), state.ReadInt(), state.ReadInt(), state.ReadFloat(), state.ReadFloat());

    public override void Step(float dt)
    {
        var vehicle = Vehicle;
        var description = vehicle.Description;
        var body = vehicle.Body;
        var wheels = vehicle.Wheels;
        var rotation = body.Rotation;
        var up = Vector3.Transform(Vector3.UnitY, rotation);
        var centerOfMass = body.CenterOfMass;
        var velocity = body.LinearVelocity;
        var angular = body.AngularVelocity;
        var forwardSpeed = Vector3.Dot(velocity, Vector3.Transform(-Vector3.UnitZ, rotation));

        UpdateGearbox(description.Gearbox, dt, wheels);
        var steerStep = description.Steering.Rate * dt;
        _steer += Math.Clamp(vehicle.Steering - _steer, -steerStep, steerStep);
        var steerAngle = -_steer * description.Steering.MaxAngleAt(forwardSpeed); // Positive input steers right, a negative angle about +Y.

        // ---- Suspension: cast, compress, spring-damper ----------------------------------------------------------
        for (var i = 0; i < wheels.Length; i++)
        {
            var wheel = description.Wheels[i];
            var state = wheels[i];
            ref var run = ref _runtime[i];
            var mount = body.Position + Vector3.Transform(wheel.Position, rotation);
            state.SteerAngle = wheel.Axle == VehicleAxle.Front ? AckermannAngle(description, wheel, steerAngle) : 0;
            run.Grounded = vehicle.World.SphereCast(mount, wheel.Radius, -up, wheel.RestLength, out var hit, _filter);
            if (!run.Grounded)
            {
                state.IsGrounded = false;
                state.SuspensionLength = wheel.RestLength;
                state.Compression = 0;
                state.Load = 0;
                state.ContactBody = null;
                state.Surface = null;
                run.Load = 0;
                continue;
            }
            var length = hit.Distance;
            var normal = hit.Normal.LengthSquared() > 0.5f ? hit.Normal : up;
            var point = hit.Distance > 0 ? hit.Point : mount - up * wheel.Radius;
            var compression = wheel.RestLength - length;
            var pointVelocity = velocity + Vector3.Cross(angular, point - centerOfMass);
            var ground = hit.Body is { IsDynamic: true, IsKinematic: false } other
                ? other.LinearVelocity + Vector3.Cross(other.AngularVelocity, point - other.CenterOfMass) : Vector3.Zero;
            run.RelativeVelocity = pointVelocity - ground;
            run.Normal = normal;
            run.Point = point;
            run.Ground = hit.Body;
            run.Load = VehicleMath.SuspensionForce(wheel, compression, -Vector3.Dot(run.RelativeVelocity, up));
            state.IsGrounded = true;
            state.SuspensionLength = MathF.Max(length, wheel.RestLength - wheel.Travel);
            state.Compression = compression;
            state.ContactPoint = point;
            state.ContactNormal = normal;
            state.ContactBody = hit.Body;
            state.Surface = vehicle.Surfaces.Lookup(hit.Collider?.Material);
        }
        ApplyAntiRoll(description, wheels);

        // The ground carries the spring load along its normal: a tilted strut does not push a free-rolling car along.
        var totalLoad = 0f;
        for (var i = 0; i < wheels.Length; i++)
        {
            wheels[i].Load = _runtime[i].Load;
            totalLoad += _runtime[i].Load;
            if (_runtime[i].Load > 0) Push(body, _runtime[i].Ground, _runtime[i].Normal * _runtime[i].Load * dt, _runtime[i].Point);
        }

        // ---- Tyre frames and slip velocities -------------------------------------------------------------------
        for (var i = 0; i < wheels.Length; i++)
        {
            ref var run = ref _runtime[i];
            run.ForceSumX = run.ForceSumY = 0;
            if (!run.Grounded) continue;
            var heading = Vector3.Transform(Vector3.Transform(-Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, wheels[i].SteerAngle)), rotation);
            var along = heading - run.Normal * Vector3.Dot(heading, run.Normal);
            run.Forward = along.LengthSquared() > 1e-8f ? Vector3.Normalize(along) : heading;
            run.Right = Vector3.Cross(run.Forward, run.Normal);
            run.Vx = Vector3.Dot(run.RelativeVelocity, run.Forward);
            run.Vy = Vector3.Dot(run.RelativeVelocity, run.Right);
            var surface = wheels[i].Surface!;
            run.Grip = surface.Grip;
            run.RollingResistance = surface == TyreSurface.Asphalt || surface.RollingResistance == 0
                ? description.Wheels[i].Tyre.RollingResistance : surface.RollingResistance;
        }

        // ---- Drivetrain and wheel spin in substeps -------------------------------------------------------------
        var h = dt / Substeps;
        for (var s = 0; s < Substeps; s++) Substep(description, wheels, h);

        // ---- Tyre forces on the chassis ------------------------------------------------------------------------
        var gravity = vehicle.World.Gravity * vehicle.Body.GravityScale;
        var heldWheels = 0;
        for (var i = 0; i < wheels.Length; i++)
            if (_runtime[i] is { Grounded: true, Held: true } && wheels[i].AngularVelocity == 0) heldWheels++;
        for (var i = 0; i < wheels.Length; i++)
        {
            var wheel = description.Wheels[i];
            var state = wheels[i];
            ref var run = ref _runtime[i];
            state.SpinAngle = WrapAngle(state.SpinAngle + run.SpinTravel);
            run.SpinTravel = 0;
            if (!run.Grounded || run.Load <= 0)
            {
                state.LongitudinalForce = state.LateralForce = state.SlipRatio = state.SlipAngle = state.SlideSpeed = 0;
                continue;
            }
            var fx = run.ForceSumX / Substeps;
            var fy = run.ForceSumY / Substeps;
            // The share of the car's mass resting on this wheel: the mass a tyre force accelerates.
            var mass = vehicle.Body.Mass * (totalLoad > 0 ? run.Load / totalLoad : 1f / wheels.Length);
            var slipX = state.AngularVelocity * wheel.Radius - run.Vx;
            fx = Math.Clamp(fx, -MathF.Abs(slipX) * mass / dt, MathF.Abs(slipX) * mass / dt);
            fy = Math.Clamp(fy, -MathF.Abs(run.Vy) * mass / dt, MathF.Abs(run.Vy) * mass / dt);

            // Static hold: near standstill cancel the sliding velocity and the pull of gravity along the ground, as far
            // as friction allows. Along the wheel only when the wheel is held (braked or locked), so free wheels roll.
            var planarSpeed = MathF.Sqrt(run.Vx * run.Vx + run.Vy * run.Vy);
            var holdSpeed = wheel.Tyre.LowSpeed * StaticHoldFraction;
            if (planarSpeed < holdSpeed)
            {
                var weight = 1 - planarSpeed / holdSpeed;
                var pull = gravity - run.Normal * Vector3.Dot(gravity, run.Normal);
                var limit = run.Grip * MathF.Max(wheel.Tyre.LongitudinalGrip, wheel.Tyre.LateralGrip) * run.Load;
                var holdY = Math.Clamp(-run.Vy * mass / dt - mass * Vector3.Dot(pull, run.Right), -limit, limit);
                fy = float.Lerp(fy, holdY, weight);
                if (state.AngularVelocity == 0 && run.Held)
                {
                    // The held wheels stop the whole car along its heading: the free ones roll.
                    var heldMass = vehicle.Body.Mass / heldWheels;
                    var holdX = Math.Clamp(-run.Vx * heldMass / dt - heldMass * Vector3.Dot(pull, run.Forward), -limit, limit);
                    fx = float.Lerp(fx, holdX, weight);
                }
            }
            state.LongitudinalForce = fx;
            state.LateralForce = fy;
            state.SlipRatio = TyreModel.SlipRatio(state.AngularVelocity * wheel.Radius, run.Vx, wheel.Tyre.LowSpeed);
            state.SlipAngle = TyreModel.SlipAngle(run.Vx, run.Vy, wheel.Tyre.LowSpeed);
            state.SlideSpeed = MathF.Sqrt(slipX * slipX + run.Vy * run.Vy);
            Push(body, run.Ground, (run.Forward * fx + run.Right * fy) * dt, run.Point);
        }

        // ---- Aerodynamic drag ----------------------------------------------------------------------------------
        var chassis = description.Chassis;
        var drag = -0.5f * chassis.AirDensity * chassis.DragArea * velocity.Length() * velocity;
        if (drag.LengthSquared() > 0) body.ApplyImpulse(drag * dt);
    }

    private void Substep(VehicleDescription description, VehicleWheelState[] wheels, float h)
    {
        var engine = description.Engine;
        var gearbox = description.Gearbox;
        var brakes = description.Brakes;
        var differential = description.Differential;
        var vehicle = Vehicle;

        // Wheels: implicit tyre response, no drive or brake yet.
        for (var i = 0; i < wheels.Length; i++)
        {
            var wheel = description.Wheels[i];
            ref var run = ref _runtime[i];
            var omega = wheels[i].AngularVelocity;
            run.Inertia = wheel.SpinInertia;
            if (run.Grounded && run.Load > 0)
            {
                var fx = TyreForce(wheel, run, omega).X;
                var delta = MathF.Max(0.01f, MathF.Abs(omega) * 1e-3f);
                var slope = MathF.Max(0, (TyreForce(wheel, run, omega + delta).X - fx) / delta);
                run.Inertia += h * wheel.Radius * slope;
                omega += -h * wheel.Radius * fx / run.Inertia;
            }
            run.Omega = omega;
        }

        // Engine with idle governor and fuel cut.
        var rpm = _engineOmega * VehicleMath.RpmPerRadianPerSecond;
        var idleThrottle = Math.Clamp(0.04f + (engine.IdleRpm - rpm) / engine.IdleRpm * 2, 0, 1);
        var throttle = rpm >= engine.RedlineRpm ? 0 : MathF.Max(vehicle.Throttle, idleThrottle);
        var engineTorque = throttle * engine.TorqueAt(rpm) - (1 - throttle) * engine.EngineBraking * Math.Clamp(rpm / engine.RedlineRpm, 0, 1);
        _engineOmega += h * engineTorque / engine.Inertia;

        // Clutch: an impulse that locks the engine to the gearbox input, up to the clutch's torque.
        var ratio = gearbox.Ratio(_gear) * gearbox.FinalDrive;
        var engagement = IsShifting || ratio == 0 ? 0
            : Math.Clamp((rpm - engine.IdleRpm) / MathF.Max(1, description.Clutch.EngageRpm - engine.IdleRpm), 0, 1) * (1 - vehicle.ClutchPedal);
        var transmitted = 0f;
        if (engagement > 0)
        {
            var shares = DriveShares(description);
            float inputSpeed = 0, compliance = 0;
            for (var i = 0; i < wheels.Length; i++)
            {
                if (shares[i] == 0) continue;
                inputSpeed += ratio * shares[i] * _runtime[i].Omega;
                compliance += ratio * ratio * gearbox.Efficiency * shares[i] * shares[i] / _runtime[i].Inertia;
            }
            var capacity = engagement * description.Clutch.MaxTorque;
            transmitted = Math.Clamp((_engineOmega - inputSpeed) / (h / engine.Inertia + h * compliance), -capacity, capacity);
            _engineOmega -= h * transmitted / engine.Inertia;
            for (var i = 0; i < wheels.Length; i++)
                if (shares[i] != 0) _runtime[i].Omega += h * transmitted * ratio * gearbox.Efficiency * shares[i] / _runtime[i].Inertia;
        }
        _engineOmega = MathF.Max(_engineOmega, 0);

        // Limited slip: lock each driven axle's two wheels together, up to the bias capacity.
        if (differential.Type == DifferentialType.LimitedSlip)
            foreach (var axle in (ReadOnlySpan<VehicleAxle>)[VehicleAxle.Front, VehicleAxle.Rear])
            {
                if (!differential.Drives(axle) || !AxlePair(description, axle, out var left, out var right)) continue;
                var axleShare = differential.Layout == DriveLayout.AllWheelDrive
                    ? axle == VehicleAxle.Front ? differential.FrontShare : 1 - differential.FrontShare : 1;
                var capacity = VehicleMath.LimitedSlipCapacity(transmitted * ratio * gearbox.Efficiency * axleShare, differential.BiasRatio, differential.Preload);
                ref var a = ref _runtime[left];
                ref var b = ref _runtime[right];
                var torque = Math.Clamp((a.Omega - b.Omega) / (h * (1 / a.Inertia + 1 / b.Inertia)), -capacity, capacity);
                a.Omega -= h * torque / a.Inertia;
                b.Omega += h * torque / b.Inertia;
            }

        // Brakes, handbrake and rolling resistance: Coulomb torques that can stop a wheel but not reverse it.
        var front = 0;
        foreach (var wheel in description.Wheels) if (wheel.Axle == VehicleAxle.Front) front++;
        var rear = description.Wheels.Count - front;
        for (var i = 0; i < wheels.Length; i++)
        {
            var wheel = description.Wheels[i];
            ref var run = ref _runtime[i];
            var brake = vehicle.Brake * brakes.MaxTorque * (wheel.Axle == VehicleAxle.Front
                ? brakes.FrontBias / MathF.Max(front, 1) : (1 - brakes.FrontBias) / MathF.Max(rear, 1));
            if (wheel.Axle == VehicleAxle.Rear) brake += vehicle.Handbrake * brakes.HandbrakeTorque;
            run.Held = brake > 0;
            var resist = brake + (run.Grounded ? run.RollingResistance * run.Load * wheel.Radius : 0);
            var stop = h * resist / run.Inertia;
            run.Omega = MathF.Abs(run.Omega) <= stop ? 0 : run.Omega - MathF.Sign(run.Omega) * stop;

            wheels[i].AngularVelocity = run.Omega;
            run.SpinTravel += run.Omega * h;
            if (run.Grounded && run.Load > 0)
            {
                var force = TyreForce(wheel, run, run.Omega);
                run.ForceSumX += force.X;
                run.ForceSumY += force.Y;
            }
        }
    }

    private void UpdateGearbox(GearboxDescription gearbox, float dt, VehicleWheelState[] wheels)
    {
        if (_shiftTimer > 0)
        {
            _shiftTimer -= dt;
            if (_shiftTimer <= 0)
            {
                _shiftTimer = 0;
                _gear = Math.Clamp(_targetGear, -1, gearbox.Ratios.Count);
            }
            return;
        }
        if (!gearbox.Automatic || _gear < 1) return;
        var shares = DriveShares(Vehicle.Description);
        var wheelSpeed = 0f;
        for (var i = 0; i < wheels.Length; i++) wheelSpeed += shares[i] * wheels[i].AngularVelocity;
        var rpm = VehicleMath.EngineRpm(wheelSpeed, gearbox.Ratio(_gear), gearbox.FinalDrive);
        if (rpm > gearbox.UpshiftRpm && _gear < gearbox.Ratios.Count && Vehicle.Throttle > 0)
            RequestGear(_gear + 1);
        else if (_gear > 1 && rpm < gearbox.DownshiftRpm
                 && VehicleMath.EngineRpm(wheelSpeed, gearbox.Ratio(_gear - 1), gearbox.FinalDrive) < gearbox.UpshiftRpm * 0.9f)
            RequestGear(_gear - 1);
        else if (_gear > gearbox.Ratios.Count) RequestGear(gearbox.Ratios.Count);
    }

    private float[] _shares = [];

    /// <summary>Share of the drive torque per wheel: the layout picks the axles, each axle splits evenly (open differential).</summary>
    private float[] DriveShares(VehicleDescription description)
    {
        if (_shares.Length != description.Wheels.Count) _shares = new float[description.Wheels.Count];
        var differential = description.Differential;
        int front = 0, rear = 0;
        foreach (var wheel in description.Wheels)
            if (differential.Drives(wheel.Axle)) { if (wheel.Axle == VehicleAxle.Front) front++; else rear++; }
        var frontShare = differential.Layout switch
        {
            DriveLayout.FrontWheelDrive => 1f,
            DriveLayout.RearWheelDrive => 0f,
            _ => front == 0 ? 0 : rear == 0 ? 1 : differential.FrontShare,
        };
        for (var i = 0; i < _shares.Length; i++)
        {
            var axle = description.Wheels[i].Axle;
            _shares[i] = !differential.Drives(axle) ? 0
                : axle == VehicleAxle.Front ? frontShare / front : (1 - frontShare) / rear;
        }
        return _shares;
    }

    private static Vector2 TyreForce(WheelDescription wheel, in WheelRuntime run, float omega)
    {
        var tyre = wheel.Tyre;
        var slipRatio = TyreModel.SlipRatio(omega * wheel.Radius, run.Vx, tyre.LowSpeed);
        var slipAngle = TyreModel.SlipAngle(run.Vx, run.Vy, tyre.LowSpeed);
        return TyreModel.CombinedForce(slipRatio, slipAngle, run.Load, tyre, run.Grip);
    }

    private void ApplyAntiRoll(VehicleDescription description, VehicleWheelState[] wheels)
    {
        foreach (var axle in (ReadOnlySpan<VehicleAxle>)[VehicleAxle.Front, VehicleAxle.Rear])
        {
            if (!AxlePair(description, axle, out var left, out var right)) continue;
            var force = VehicleMath.AntiRollForce(wheels[left].Compression, wheels[right].Compression,
                axle == VehicleAxle.Front ? description.FrontAntiRoll : description.RearAntiRoll);
            if (_runtime[left].Grounded) _runtime[left].Load = MathF.Max(0, _runtime[left].Load + force);
            if (_runtime[right].Grounded) _runtime[right].Load = MathF.Max(0, _runtime[right].Load - force);
        }
    }

    /// <summary>The outermost left (X &lt; 0) and right wheels of an axle.</summary>
    private static bool AxlePair(VehicleDescription description, VehicleAxle axle, out int left, out int right)
    {
        left = right = -1;
        for (var i = 0; i < description.Wheels.Count; i++)
        {
            var wheel = description.Wheels[i];
            if (wheel.Axle != axle) continue;
            if (wheel.Position.X < 0 && (left < 0 || wheel.Position.X < description.Wheels[left].Position.X)) left = i;
            if (wheel.Position.X > 0 && (right < 0 || wheel.Position.X > description.Wheels[right].Position.X)) right = i;
        }
        return left >= 0 && right >= 0;
    }

    /// <summary>
    /// Ackermann geometry: both front wheels aim at the same turning centre on the rear axle line, so the inner wheel
    /// turns more. <paramref name="angle"/> is the angle a wheel on the centre line would take.
    /// </summary>
    private static float AckermannAngle(VehicleDescription description, WheelDescription wheel, float angle)
    {
        var amount = description.Steering.Ackermann;
        if (amount == 0 || MathF.Abs(angle) < 1e-5f) return angle;
        float rearZ = 0;
        var rearCount = 0;
        foreach (var other in description.Wheels)
            if (other.Axle == VehicleAxle.Rear) { rearZ += other.Position.Z; rearCount++; }
        if (rearCount == 0) return angle;
        var wheelbase = rearZ / rearCount - wheel.Position.Z;
        if (wheelbase <= 0) return angle;
        // Turning centre on the rear axle line, at lateral distance R from the centre line (positive to the left).
        var radius = wheelbase / MathF.Tan(angle);
        var exact = MathF.Atan(wheelbase / (radius + wheel.Position.X));
        return float.Lerp(angle, exact, amount);
    }

    /// <summary>Applies an impulse to the chassis at a point and the opposite one to a dynamic body under the wheel.</summary>
    private static void Push(PhysicsBody chassis, PhysicsBody? ground, Vector3 impulse, Vector3 point)
    {
        chassis.ApplyImpulseAt(impulse, point);
        if (ground is { IsDynamic: true, IsKinematic: false, IsDestroyed: false }) ground.ApplyImpulseAt(-impulse, point);
    }

    private static float WrapAngle(float angle) => angle - MathF.Tau * MathF.Floor(angle / MathF.Tau);

    private struct WheelRuntime
    {
        public bool Grounded;
        public bool Held;
        public float Load;
        public Vector3 Point;
        public Vector3 Normal;
        public Vector3 RelativeVelocity;
        public Vector3 Forward;
        public Vector3 Right;
        public PhysicsBody? Ground;
        public float Vx;
        public float Vy;
        public float Grip;
        public float RollingResistance;
        public float Omega;
        public float Inertia;
        public float ForceSumX;
        public float ForceSumY;
        public float SpinTravel;
    }
}
