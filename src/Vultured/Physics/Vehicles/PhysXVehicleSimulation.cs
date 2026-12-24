using System.Numerics;
using System.Runtime.InteropServices;
using MagicPhysX;

namespace Vultured.Physics;

/// <summary>
/// The <see cref="VehicleBackend.PhysX"/> backend: NVIDIA PhysX Vehicle2 (engine drive) through the engine_vehicle_* shim
/// in libmagicphysx (<see cref="PhysXVehicleNative"/>). Vehicle2 integrates the chassis itself and writes its velocity
/// before the scene step, so the chassis actor's gravity is off while this backend owns it.
/// <para>
/// Every step the <see cref="VehicleDescription"/> is mapped to Vehicle2 parameters again and pushed only when the bytes
/// differ from the last push, so any value can change at runtime. Mapping (and what has no Vehicle2 counterpart):
/// </para>
/// <list type="bullet">
/// <item>Suspension: Vehicle2 attaches the strut where the wheel centre sits at full compression (mount − (RestLength −
/// Travel)) and lets it drop by Travel, so its jounce equals the description's compression. Spring force is
/// Stiffness × jounce + damping × jounce speed; Damping or ReboundDamping is picked from the last step's jounce speed.
/// Full compression is a PhysX constraint instead of the stiffer bump-stop spring.</item>
/// <item>Tyres: Vehicle2 uses the Michigan (CarSimEd) model, whose force saturates where the linear force would reach
/// 3 × friction × load. Longitudinal stiffness is set so that happens at PeakSlipRatio (3 × LongitudinalGrip × rest load
/// / PeakSlipRatio); lateral stiffness so it happens at PeakSlipAngleDegrees (3 × LateralGrip × load / tan(peak)),
/// growing with load up to twice the rest load. The friction-versus-longitudinal-slip curve runs from LateralGrip at
/// zero slip (pure cornering) to LongitudinalGrip at PeakSlipRatio and to LongitudinalGrip × sin(LongitudinalShape·π/2)
/// (the sliding level of the magic formula) at full slip. Curvature, LateralShape (sideways falloff after the peak) and
/// LowSpeed have no counterpart: Vehicle2 keeps its own low-speed slip denominators and sticky-tyre constraints (the shim damps the latter much harder
/// than Vehicle2's default, so a braked car holds on a slope). Because
/// Vehicle2 integrates the wheel spin explicitly, the shim also lowers the longitudinal stiffness at low slip speeds to
/// what one substep can integrate without overshooting, so the peak slip is only honoured once the car is moving.
/// TyreSurface.Grip multiplies the friction per material; rolling resistance (the surface's or the tyre's) is a viscous
/// wheel damping giving Crr × load × radius of torque above 1 rad/s.</item>
/// <item>Engine: up to 8 torque-curve points (resampled when there are more), normalised by the peak torque and by the
/// highest of the last curve rpm and RedlineRpm (Vehicle2's maximum engine speed). Gearbox efficiency scales the engine
/// torque. EngineBraking becomes the zero-throttle damping rate (torque per rad/s reaching EngineBraking at the redline);
/// the throttle is cut at the redline.</item>
/// <item>Clutch: a viscous coupling that passes MaxTorque at 200 rpm of slip and is weakened beyond (from the previous
/// step's slip) so it never passes much more, engaged like the description's centrifugal
/// clutch from the idle to EngageRpm (of the engine or of the wheels through the gearing) and opened by ClutchPedal.</item>
/// <item>Gearbox: reverse, neutral and the forward ratios; with Automatic, Vehicle2's autobox shifts at UpshiftRpm and
/// DownshiftRpm with ShiftTime + 0.5 s between shifts. The car starts in first gear.</item>
/// <item>Differential: Vehicle2's four-wheel differential with the layout's torque split (FrontShare for all-wheel
/// drive). LimitedSlip sets each driven two-wheel axle (and the centre, with all-wheel drive) to keep its wheel speed
/// ratio below BiasRatio, pulling it back halfway to 1; Preload has no counterpart.</item>
/// <item>Steering, Ackermann, speed sensitivity, brake bias, handbrake and aerodynamic drag are computed here.</item>
/// </list>
/// </summary>
internal sealed unsafe class PhysXVehicleSimulation : VehicleSimulation
{
    // Viscous clutch strength: MaxTorque passes at this much slip.
    private const float ClutchSlipAtMaxTorque = 200 / VehicleMath.RpmPerRadianPerSecond;
    private const uint FirstGearIndex = 2;
    private const int NeutralIndex = 1;
    private const int MaxSurfaces = 64;

    private readonly EvWheelParams[] _wheelParams;
    private readonly EvWheelParams[] _pushedWheelParams;
    private readonly EvWheelInput[] _inputs;
    private readonly EvWheelOutput[] _outputs;
    private EvParams _params;
    private EvParams _pushedParams;
    private EvOutput _output;
    private nint _handle;
    private bool _pushed;
    private TyreSurfaceTable? _surfaces;
    private int _surfacesVersion;
    private TyreSurface? _surfacesDefault;
    private int _requestedGear = 1;
    private float _steer;

    public PhysXVehicleSimulation(Vehicle vehicle) : base(vehicle)
    {
        if (!IsAvailable)
            throw new PhysicsUnavailableException("libmagicphysx was built without the PhysX Vehicle2 exports; rerun tools/build-physx.ps1.");
        var count = vehicle.Description.Wheels.Count;
        if (count > EvParams.MaxWheels) throw new ArgumentException($"The PhysX backend supports at most {EvParams.MaxWheels} wheels.");
        _wheelParams = new EvWheelParams[count];
        _pushedWheelParams = new EvWheelParams[count];
        _inputs = new EvWheelInput[count];
        _outputs = new EvWheelOutput[count];
        _handle = PhysXVehicleNative.Create(vehicle.Body.Actor, count, FirstGearIndex);
        if (_handle == 0) throw new InvalidOperationException("PhysX Vehicle2 could not wrap the chassis actor.");
        _output.CurrentGear = _output.TargetGear = FirstGearIndex;
    }

    public static bool IsAvailable => PhysXVehicleNative.IsAvailable;

    public override float EngineRpm => _output.EngineOmega * VehicleMath.RpmPerRadianPerSecond;

    public override int Gear => (int)(IsShifting ? _output.TargetGear : _output.CurrentGear) - NeutralIndex;

    public override bool IsShifting => _output.CurrentGear != _output.TargetGear;

    public override void RequestGear(int gear) => _requestedGear = gear;

    public override void Step(float dt)
    {
        ObjectDisposedException.ThrowIf(_handle == 0, this);
        var description = Vehicle.Description;
        PushParams(description);
        PushSurfaces();

        var speed = Vehicle.ForwardSpeed;
        var previousSteer = _steer;
        var steerStep = description.Steering.Rate * dt;
        _steer += Math.Clamp(Vehicle.Steering - _steer, -steerStep, steerStep);
        FillWheelInputs(description, speed);

        var gearbox = description.Gearbox;
        var targetGear = gearbox.Automatic && _requestedGear >= 1 ? PhysXVehicleNative.AutomaticGear : (uint)(_requestedGear + NeutralIndex);
        var throttle = EngineRpm >= description.Engine.RedlineRpm ? 0 : Vehicle.Throttle;
        var input = new EvInput
        {
            Throttle = throttle,
            Clutch = ClutchCommand(description),
            TargetGear = targetGear,
            // The substep counts of the PhysX engine-drive snippet: more at low speed, where the tyre slips are stiff.
            Substeps = MathF.Abs(speed) < 5 ? 3u : 1u,
            Wake = throttle > 0 || _steer != previousSteer || Vehicle.Brake > 0 || Vehicle.Handbrake > 0
                || (targetGear != PhysXVehicleNative.AutomaticGear && targetGear != _output.TargetGear) ? 1u : 0u,
        };

        fixed (EvWheelInput* inputs = _inputs)
        fixed (EvWheelOutput* outputs = _outputs)
        fixed (EvOutput* output = &_output)
            PhysXVehicleNative.Step(_handle, Vehicle.World.Scene, dt, &input, inputs, outputs, output);

        WriteWheelStates(description);
    }

    public override void Reset()
    {
        if (_handle == 0) return;
        var gear = _requestedGear >= 1 && Vehicle.Description.Gearbox.Automatic ? FirstGearIndex : (uint)(_requestedGear + NeutralIndex);
        PhysXVehicleNative.Reset(_handle, gear);
        _output = new EvOutput { CurrentGear = gear, TargetGear = gear };
        _steer = 0;
        Array.Clear(_outputs);
    }

    public override void Write(RecordWriter state)
    {
        state.Write(_requestedGear);
        state.Write(_steer);
    }

    /// <summary>Vehicle2 has no way to set the speed of its engine and wheels, so they start over from <see cref="Reset"/>.</summary>
    public override void Read(RecordReader state)
    {
        _requestedGear = state.ReadInt();
        Reset();
        _steer = state.ReadFloat();
    }

    public override void Dispose()
    {
        if (_handle == 0) return;
        // A released chassis (world disposed first) takes the vehicle's constraints with it; only free the memory then.
        PhysXVehicleNative.Destroy(_handle, releaseNative: !Vehicle.Body.IsDestroyed);
        _handle = 0;
    }

    private void FillWheelInputs(VehicleDescription description, float speed)
    {
        var wheels = description.Wheels;
        int front = 0, rear = 0;
        float frontZ = 0, rearZ = 0;
        foreach (var wheel in wheels)
        {
            if (wheel.Axle == VehicleAxle.Front) { front++; frontZ += wheel.Position.Z; }
            else { rear++; rearZ += wheel.Position.Z; }
        }
        var rearAxleZ = rear > 0 ? rearZ / rear : frontZ / Math.Max(front, 1);
        var brakes = description.Brakes;
        var frontShare = front == 0 ? 0 : rear == 0 ? 1 : brakes.FrontBias;
        // Road-wheel angle of the axle centre; positive steering input turns right, Vehicle2 angles are positive left.
        var steer = -_steer * description.Steering.MaxAngleAt(speed);

        for (var i = 0; i < wheels.Count; i++)
        {
            var wheel = wheels[i];
            var isFront = wheel.Axle == VehicleAxle.Front;
            var output = _outputs[i];
            var brake = Vehicle.Brake * brakes.MaxTorque * (isFront ? frontShare / front : (1 - frontShare) / Math.Max(rear, 1));
            if (!isFront) brake += Vehicle.Handbrake * brakes.HandbrakeTorque;

            var rolling = output.Grounded != 0 && SurfaceOf(output.Material) is { } surface ? surface.RollingResistance : wheel.Tyre.RollingResistance;
            _inputs[i] = new EvWheelInput
            {
                Steer = isFront ? AckermannAngle(steer, rearAxleZ - wheel.Position.Z, wheel.Position.X, description.Steering.Ackermann) : 0,
                BrakeTorque = brake,
                // Crr × load × radius of torque against the spin, as viscous damping so a slow wheel never flips sign.
                WheelDamping = rolling * output.Load * wheel.Radius / MathF.Max(MathF.Abs(output.RotationSpeed), 1),
                SuspensionDamping = output.JounceSpeed >= 0 ? wheel.Damping : wheel.ReboundDamping,
            };
        }
    }

    /// <summary>
    /// Angle of a steered wheel <paramref name="wheelBase"/> ahead of the rear axle and <paramref name="lateral"/> to the
    /// right of the centreline: full Ackermann points every wheel at the turn centre on the rear axle line.
    /// </summary>
    private static float AckermannAngle(float steer, float wheelBase, float lateral, float ackermann)
    {
        if (MathF.Abs(steer) < 1e-5f || wheelBase <= 1e-3f || ackermann <= 0) return steer;
        // Turn centre on the rear axle line, radius to the left of the centreline (negative: to the right).
        var radius = wheelBase / MathF.Tan(steer);
        var ideal = MathF.Atan(wheelBase / (radius + lateral));
        return float.Lerp(steer, ideal, ackermann);
    }

    private float ClutchCommand(VehicleDescription description)
    {
        var engine = description.Engine;
        var engage = description.Clutch.EngageRpm;
        // The clutch input shaft turns with the driven wheels through the current gear.
        var ratio = MathF.Abs(description.Gearbox.Ratio(Vehicle.Gear) * description.Gearbox.FinalDrive);
        float shaft = 0, weight = 0;
        for (var i = 0; i < _outputs.Length; i++)
        {
            var share = _params.TorqueRatios[i];
            shaft += share * MathF.Abs(_outputs[i].RotationSpeed);
            weight += share;
        }
        var shaftRpm = weight > 0 ? shaft / weight * ratio * VehicleMath.RpmPerRadianPerSecond : 0;
        var rpm = MathF.Max(EngineRpm, shaftRpm);
        var engaged = engage <= engine.IdleRpm ? (rpm >= engage ? 1 : 0) : Math.Clamp((rpm - engine.IdleRpm) / (engage - engine.IdleRpm), 0, 1);
        // Vehicle2's clutch is viscous (torque = strength × slip); a friction clutch slips at MaxTorque instead. Weaken it
        // when the last step's slip would pass more, or the engine dumps its spin into the wheels after every shift.
        var slip = MathF.Abs(_output.ClutchSlip);
        if (slip > ClutchSlipAtMaxTorque) engaged *= ClutchSlipAtMaxTorque / slip;
        return 1 - (1 - Vehicle.ClutchPedal) * engaged;
    }

    private void WriteWheelStates(VehicleDescription description)
    {
        var states = Vehicle.Wheels;
        for (var i = 0; i < states.Length; i++)
        {
            var wheel = description.Wheels[i];
            var o = _outputs[i];
            var state = states[i];
            var grounded = o.Grounded != 0;
            state.IsGrounded = grounded;
            state.Compression = o.Jounce;
            state.SuspensionLength = wheel.RestLength - o.Jounce;
            state.Load = o.Load;
            state.ContactPoint = grounded ? o.ContactPoint : Vector3.Zero;
            state.ContactNormal = grounded ? o.ContactNormal : Vector3.Zero;
            state.ContactBody = grounded && o.Actor != 0 ? Vehicle.World.GetBody((PxRigidActor*)o.Actor) : null;
            state.Surface = grounded ? SurfaceOf(o.Material) : null;
            state.AngularVelocity = o.RotationSpeed;
            state.SpinAngle = o.RotationAngle;
            state.SteerAngle = _inputs[i].Steer;
            state.SlipRatio = o.LongitudinalSlip;
            // Vehicle2's lateral axis points left; Vultured reports slip and force towards the wheel's right.
            state.SlipAngle = -o.LateralSlip;
            state.LongitudinalForce = o.LongitudinalForce;
            state.LateralForce = -o.LateralForce;
            var slide = o.RotationSpeed * wheel.Radius - o.LongitudinalSpeed;
            state.SlideSpeed = grounded ? MathF.Sqrt(slide * slide + o.LateralSpeed * o.LateralSpeed) : 0;
        }
    }

    private TyreSurface SurfaceOf(nint material)
    {
        var table = Vehicle.Surfaces;
        if (material != 0)
            foreach (var (key, surface) in table.Entries)
                if (!key.IsReleased && (nint)key.Native == material) return surface;
        return table.Default;
    }

    private void PushSurfaces()
    {
        var table = Vehicle.Surfaces;
        // Version does not count Default changes, so compare that too.
        if (ReferenceEquals(table, _surfaces) && table.Version == _surfacesVersion && ReferenceEquals(table.Default, _surfacesDefault)) return;
        _surfaces = table;
        _surfacesVersion = table.Version;
        _surfacesDefault = table.Default;
        var count = Math.Min(table.Entries.Count, MaxSurfaces);
        var materials = stackalloc nint[count];
        var grips = stackalloc float[count];
        var n = 0;
        foreach (var (material, surface) in table.Entries)
        {
            if (n == count) break;
            if (material.IsReleased) continue;
            materials[n] = (nint)material.Native;
            grips[n++] = surface.Grip;
        }
        PhysXVehicleNative.SetFrictions(_handle, materials, grips, n, table.Default.Grip);
    }

    private void PushParams(VehicleDescription description)
    {
        MapParams(description);
        var bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<EvParams>(ref _params));
        if (_pushed && bytes.SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<EvParams>(ref _pushedParams)))
            && MemoryMarshal.AsBytes(_wheelParams.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(_pushedWheelParams.AsSpan())))
            return;
        fixed (EvParams* parameters = &_params)
        fixed (EvWheelParams* wheels = _wheelParams)
            PhysXVehicleNative.SetParams(_handle, parameters, wheels);
        _pushedParams = _params;
        _wheelParams.CopyTo(_pushedWheelParams);
        _pushed = true;
    }

    private void MapParams(VehicleDescription d)
    {
        var wheels = d.Wheels;
        _params = default;
        ref var p = ref _params;
        p.WheelCount = (uint)wheels.Count;

        for (var i = 0; i < wheels.Count; i++)
        {
            var w = wheels[i];
            var t = w.Tyre;
            ref var wp = ref _wheelParams[i];
            wp = default;
            wp.Mount = w.Position;
            wp.RestLength = w.RestLength;
            wp.Travel = w.Travel;
            wp.Radius = w.Radius;
            wp.HalfWidth = w.Width / 2;
            wp.Mass = w.Mass;
            wp.Moi = w.SpinInertia;
            wp.Stiffness = w.Stiffness;
            // Michigan tyre: saturation (K = 3) at the description's peak slips; see the class summary.
            // Lateral stiffness is LatStiffY × smooth(3 × load / (LatStiffX × restLoad)) with smooth(x) = x − x²/3 + x³/27
            // (flat at 1 from x = 3); LatStiffX = 2 puts the rest load at smooth(1.5) = 0.875, which the 0.875 undoes.
            wp.LatStiffX = 2;
            wp.LatStiffYPerLoad = 3 * t.LateralGrip / MathF.Tan(float.DegreesToRadians(t.PeakSlipAngleDegrees)) / 0.875f;
            wp.LongStiffPerLoad = 3 * t.LongitudinalGrip / t.PeakSlipRatio;
            wp.FrictionVsSlip[0] = 0;
            wp.FrictionVsSlip[1] = t.LateralGrip;
            wp.FrictionVsSlip[2] = t.PeakSlipRatio;
            wp.FrictionVsSlip[3] = t.LongitudinalGrip;
            wp.FrictionVsSlip[4] = MathF.Max(1, 2 * t.PeakSlipRatio);
            wp.FrictionVsSlip[5] = t.LongitudinalGrip * MathF.Sin(t.LongitudinalShape * MathF.PI / 2);
        }

        MapAntiRoll(d, ref p);
        MapEngine(d, ref p);
        MapGearbox(d, ref p);
        MapDifferential(d, ref p);
        p.DragCoefficient = 0.5f * d.Chassis.AirDensity * d.Chassis.DragArea;
    }

    private static void MapAntiRoll(VehicleDescription d, ref EvParams p)
    {
        // One bar per left/right pair of an axle, pairing the wheels of each side front to back.
        foreach (var (axle, stiffness) in new[] { (VehicleAxle.Front, d.FrontAntiRoll), (VehicleAxle.Rear, d.RearAntiRoll) })
        {
            if (stiffness <= 0) continue;
            var left = Side(d, axle, left: true);
            var right = Side(d, axle, left: false);
            for (var k = 0; k < Math.Min(left.Count, right.Count) && p.AntiRollCount < EvParams.MaxAntiRoll; k++)
            {
                p.AntiRollWheel0[p.AntiRollCount] = (uint)left[k];
                p.AntiRollWheel1[p.AntiRollCount] = (uint)right[k];
                p.AntiRollStiffness[p.AntiRollCount] = stiffness;
                p.AntiRollCount++;
            }
        }
    }

    private static List<int> Side(VehicleDescription d, VehicleAxle axle, bool left) =>
        Enumerable.Range(0, d.Wheels.Count)
            .Where(i => d.Wheels[i].Axle == axle && (d.Wheels[i].Position.X < 0) == left)
            .OrderBy(i => d.Wheels[i].Position.Z).ToList();

    private static void MapEngine(VehicleDescription d, ref EvParams p)
    {
        var engine = d.Engine;
        var curve = engine.TorqueCurve;
        var maxRpm = MathF.Max(curve[^1].X, engine.RedlineRpm);
        var peak = 0f;
        foreach (var point in curve) peak = MathF.Max(peak, point.Y);
        if (peak <= 0) peak = 1;
        var count = Math.Min(curve.Count, EvParams.MaxTorqueCurve);
        for (var i = 0; i < count; i++)
        {
            // More points than Vehicle2 holds: sample the curve evenly over its rpm range.
            var rpm = curve.Count <= EvParams.MaxTorqueCurve ? curve[i].X : float.Lerp(curve[0].X, curve[^1].X, i / (float)(count - 1));
            p.TorqueCurveX[i] = rpm / maxRpm;
            p.TorqueCurveY[i] = engine.TorqueAt(rpm) / peak;
        }
        p.TorqueCurveCount = (uint)count;
        p.PeakTorque = peak * d.Gearbox.Efficiency;
        p.EngineMoi = engine.Inertia;
        p.IdleOmega = engine.IdleRpm / VehicleMath.RpmPerRadianPerSecond;
        p.MaxOmega = maxRpm / VehicleMath.RpmPerRadianPerSecond;
        var braking = engine.EngineBraking / (engine.RedlineRpm / VehicleMath.RpmPerRadianPerSecond);
        p.DampingFullThrottle = 0;
        p.DampingZeroThrottleEngaged = braking;
        p.DampingZeroThrottleDisengaged = braking;
        p.ClutchStrength = d.Clutch.MaxTorque / ClutchSlipAtMaxTorque;
    }

    private static void MapGearbox(VehicleDescription d, ref EvParams p)
    {
        var gearbox = d.Gearbox;
        var maxRpm = p.MaxOmega * VehicleMath.RpmPerRadianPerSecond;
        p.NeutralGear = NeutralIndex;
        p.Ratios[0] = -gearbox.ReverseRatio;
        p.Ratios[1] = 0;
        var forward = Math.Min(gearbox.Ratios.Count, EvParams.MaxGears - 2);
        for (var i = 0; i < forward; i++)
        {
            p.Ratios[i + 2] = gearbox.Ratios[i];
            p.UpRatios[i + 2] = gearbox.UpshiftRpm / maxRpm;
            p.DownRatios[i + 2] = gearbox.DownshiftRpm / maxRpm;
        }
        p.GearCount = (uint)(forward + 2);
        p.FinalRatio = gearbox.FinalDrive;
        p.SwitchTime = gearbox.ShiftTime;
        p.AutoboxLatency = gearbox.ShiftTime + 0.5f;
    }

    private static void MapDifferential(VehicleDescription d, ref EvParams p)
    {
        var diff = d.Differential;
        var wheels = d.Wheels;
        var frontDriven = Enumerable.Range(0, wheels.Count).Where(i => wheels[i].Axle == VehicleAxle.Front && diff.Drives(VehicleAxle.Front)).ToList();
        var rearDriven = Enumerable.Range(0, wheels.Count).Where(i => wheels[i].Axle == VehicleAxle.Rear && diff.Drives(VehicleAxle.Rear)).ToList();
        var frontShare = diff.Layout switch
        {
            DriveLayout.FrontWheelDrive => 1f,
            DriveLayout.RearWheelDrive => 0f,
            _ => frontDriven.Count == 0 ? 0 : rearDriven.Count == 0 ? 1 : diff.FrontShare,
        };
        foreach (var i in frontDriven) p.TorqueRatios[i] = frontShare / frontDriven.Count;
        foreach (var i in rearDriven) p.TorqueRatios[i] = (1 - frontShare) / rearDriven.Count;
        if (diff.Type != DifferentialType.LimitedSlip) return;

        // Vehicle2's limited slip bounds the ratio of the two wheel speeds of an axle (and of the axle sums).
        var target = 1 + (diff.BiasRatio - 1) / 2;
        var front = Pair(d, frontDriven);
        var rear = Pair(d, rearDriven);
        p.DifferentialRate = diff.BiasRatio <= 1 ? float.MaxValue : 10;
        if (front is { } f && p.TorqueRatios[f.Left] > 0)
        {
            (p.FrontWheels[0], p.FrontWheels[1]) = ((uint)f.Left, (uint)f.Right);
            (p.FrontBias, p.FrontTarget) = (diff.BiasRatio, target);
        }
        if (rear is { } r && p.TorqueRatios[r.Left] > 0)
        {
            (p.RearWheels[0], p.RearWheels[1]) = ((uint)r.Left, (uint)r.Right);
            (p.RearBias, p.RearTarget) = (diff.BiasRatio, target);
        }
        if (front is not null && rear is not null && p.FrontBias > 0 && p.RearBias > 0)
            (p.CenterBias, p.CenterTarget) = (diff.BiasRatio, target);
    }

    private static (int Left, int Right)? Pair(VehicleDescription d, List<int> axle) =>
        axle.Count == 2 && d.Wheels[axle[0]].Position.X != d.Wheels[axle[1]].Position.X
            ? d.Wheels[axle[0]].Position.X < d.Wheels[axle[1]].Position.X ? (axle[0], axle[1]) : (axle[1], axle[0])
            : null;
}
