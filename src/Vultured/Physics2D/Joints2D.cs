using System.Numerics;

namespace Vultured.Physics2D;

/// <summary>
/// Holds two bodies together, or one to the world. Create one with the methods of <see cref="PhysicsWorld2D"/>, or with a
/// Joint 2D component and read it back with <c>App.GetJoint2D(node)</c>.
/// </summary>
public abstract class Joint2D
{
    /// <summary>Joints aim for this stiffness, with enough damping not to ring.</summary>
    private const float Hertz = 60, Damping = 2;

    private protected Softness Soft;
    private protected float Step, Rate;
    private protected Vector2 ArmA, ArmB, Between;
    private protected int IndexA, IndexB;
    private protected float MassA, MassB, InertiaA, InertiaB;
    private protected Vector2 Linear;

    private protected Joint2D(PhysicsWorld2D world, PhysicsBody2D? a, PhysicsBody2D? b, Vector2 anchorA, Vector2 anchorB)
    {
        World = world;
        (BodyA, BodyB) = (a, b);
        (LocalA, LocalB) = (a?.Pose.Unapply(anchorA) ?? anchorA, b?.Pose.Unapply(anchorB) ?? anchorB);
        Angle0 = AngleBetween();
    }

    private protected PhysicsWorld2D World { get; }
    /// <summary>The bodies; null is the world.</summary>
    public PhysicsBody2D? BodyA { get; }
    public PhysicsBody2D? BodyB { get; }
    /// <summary>The anchors in the space of each body, or in the world.</summary>
    internal Vector2 LocalA { get; }
    internal Vector2 LocalB { get; }
    /// <summary>The angle from A to B when the joint was made, which counts as 0.</summary>
    private protected float Angle0 { get; }

    public Vector2 AnchorA => BodyA?.Pose.Apply(LocalA) ?? LocalA;
    public Vector2 AnchorB => BodyB?.Pose.Apply(LocalB) ?? LocalB;
    public bool IsDestroyed { get; internal set; }

    /// <summary>Free slot for the caller; the node of a Joint 2D component.</summary>
    public object? Tag { get; set; }

    /// <summary>Whether the two bodies still collide with each other.</summary>
    public bool CollideConnected
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (BodyA is { } a && BodyB is not null) World.Refilter(a);
        }
    }

    /// <summary>Breaks the joint once it holds more than this many newtons. 0 never breaks it.</summary>
    public float BreakForce { get; set; }

    /// <summary>How hard the joint pulled in the last step, in newtons.</summary>
    public float Force => Rate > 0 ? Linear.Length() * Rate : 0;

    internal bool IsOverloaded => BreakForce > 0 && Force > BreakForce;

    internal PhysicsBody2D? Other(PhysicsBody2D body) => body == BodyA ? BodyB : BodyA;

    public void WakeUp()
    {
        BodyA?.WakeUp();
        BodyB?.WakeUp();
    }

    public void Destroy() => World.Destroy(this);

    private protected float AngleBetween() => Math2D.Wrap((BodyB?.Angle ?? 0) - (BodyA?.Angle ?? 0) - Angle0);

    internal void Prepare(float step)
    {
        Step = step;
        Rate = 1 / step;
        Soft = Softness.Make(MathF.Min(Hertz, 0.25f / step), Damping, step);
        IndexA = BodyA is { IsAwake: true } a ? a.SolverIndex : 0;
        IndexB = BodyB is { IsAwake: true } b ? b.SolverIndex : 0;
        var (centerA, centerB) = (BodyA?.Center ?? Vector2.Zero, BodyB?.Center ?? Vector2.Zero);
        (ArmA, ArmB) = (AnchorA - centerA, AnchorB - centerB);
        Between = centerB - centerA;
        (MassA, MassB) = (BodyA?.InverseMass ?? 0, BodyB?.InverseMass ?? 0);
        (InertiaA, InertiaB) = (BodyA?.InverseInertia ?? 0, BodyB?.InverseInertia ?? 0);
        Start();
    }

    private protected abstract void Start();
    internal abstract void WarmStart(SolverBody[] bodies);
    internal abstract void Solve(SolverBody[] bodies, bool correct);

    /// <summary>The arms and the way from anchor to anchor as the substeps have moved them.</summary>
    private protected Vector2 Now(in SolverBody a, in SolverBody b, out Vector2 armA, out Vector2 armB)
    {
        (armA, armB) = (a.Turn.Apply(ArmA), b.Turn.Apply(ArmB));
        return Between + b.Delta - a.Delta + armB - armA;
    }

    private protected float AngleNow(in SolverBody a, in SolverBody b, float start) => start + b.Turn.Then(a.Turn.Inverse).Angle;

    /// <summary>Keeps the anchors together.</summary>
    private protected void Pin(ref SolverBody a, ref SolverBody b, bool correct)
    {
        var gap = Now(a, b, out var armA, out var armB);
        var soft = correct ? Soft : Softness.Rigid;
        var velocity = b.VelocityAt(armB) - a.VelocityAt(armA) + gap * soft.Bias;
        var k11 = MassA + MassB + armA.Y * armA.Y * InertiaA + armB.Y * armB.Y * InertiaB;
        var k12 = -armA.Y * armA.X * InertiaA - armB.Y * armB.X * InertiaB;
        var k22 = MassA + MassB + armA.X * armA.X * InertiaA + armB.X * armB.X * InertiaB;
        var determinant = k11 * k22 - k12 * k12;
        if (determinant == 0) return;
        var solved = new Vector2(k22 * velocity.X - k12 * velocity.Y, k11 * velocity.Y - k12 * velocity.X) / determinant;
        var impulse = -solved * soft.Mass - Linear * soft.Impulse;
        Linear += impulse;
        a.Pull(impulse, armA);
        b.Push(impulse, armB);
    }

    private protected float SpinMass => InertiaA + InertiaB is > 0 and var sum ? 1 / sum : 0;

    /// <summary>One side of a range: pushes while <paramref name="room"/> is used up, and lets go otherwise.</summary>
    /// <returns>The change of <paramref name="impulse"/>.</returns>
    private protected float Limit(float room, float speed, float mass, ref float impulse, bool correct)
    {
        var (bias, soft) = room > 0 ? (room * Rate, Softness.Rigid) : correct ? (Soft.Bias * room, Soft) : (0, Softness.Rigid);
        var total = MathF.Max(impulse - mass * soft.Mass * (speed + bias) - soft.Impulse * impulse, 0);
        var change = total - impulse;
        impulse = total;
        return change;
    }

    private protected static void CheckRange(float lower, float upper)
    {
        if (!(lower <= upper)) throw new ArgumentException("The lower limit is above the upper one.");
    }
}

/// <summary>Keeps two anchors at a distance, like a rod, within a range, like a rope, or springs back to it.</summary>
public sealed class DistanceJoint2D : Joint2D
{
    private Softness _spring;
    private float _impulse, _lower, _upper, _mass;
    private Vector2 _axis;

    internal DistanceJoint2D(PhysicsWorld2D world, PhysicsBody2D? a, PhysicsBody2D? b, Vector2 anchorA, Vector2 anchorB)
        : base(world, a, b, anchorA, anchorB) => InitialLength = Length = MinLength = MaxLength = MathF.Max(Math2D.Slop, Vector2.Distance(anchorA, anchorB));

    internal float InitialLength { get; }
    /// <summary>The length at rest, in metres.</summary>
    public float Length { get; private set; }
    public float MinLength { get; private set; }
    public float MaxLength { get; private set; }
    /// <summary>Swings per second of the spring; 0 is a rod or a rope.</summary>
    public float Frequency { get; private set; }
    public float DampingRatio { get; private set; }
    public float CurrentLength => Vector2.Distance(AnchorA, AnchorB);

    /// <summary>A rod of one length.</summary>
    public void SetLength(float length) => SetRange(length, length);

    /// <summary>Lets the length change between the two.</summary>
    public void SetRange(float min, float max)
    {
        if (!(min >= 0)) throw new ArgumentOutOfRangeException(nameof(min));
        CheckRange(min, max);
        (MinLength, MaxLength) = (min, MathF.Max(max, Math2D.Slop));
        Length = Math.Clamp(Length, MinLength, MaxLength);
        WakeUp();
    }

    /// <summary>
    /// Pulls towards <paramref name="length"/> with a spring that swings <paramref name="frequency"/> times a second. A
    /// damping ratio of 1 stops without swinging back. The range opens up; <see cref="SetRange"/> closes it again.
    /// </summary>
    public void SetSpring(float length, float frequency, float dampingRatio = 0.5f)
    {
        if (!(length >= 0) || !(frequency >= 0) || !(dampingRatio >= 0)) throw new ArgumentException("A spring needs a length, frequency and damping of 0 or more.");
        (Length, Frequency, DampingRatio) = (MathF.Max(length, Math2D.Slop), frequency, dampingRatio);
        (MinLength, MaxLength) = frequency > 0 ? (0, float.MaxValue) : (Length, Length);
        WakeUp();
    }

    private protected override void Start()
    {
        var gap = Between + ArmB - ArmA;
        _axis = Math2D.Unit(gap, Vector2.UnitY);
        var (ra, rb) = (Math2D.Cross(ArmA, _axis), Math2D.Cross(ArmB, _axis));
        var k = MassA + MassB + InertiaA * ra * ra + InertiaB * rb * rb;
        _mass = k > 0 ? 1 / k : 0;
        _spring = Softness.Make(Frequency, DampingRatio, Step);
        Linear = _axis * (_impulse + _lower - _upper);
    }

    internal override void WarmStart(SolverBody[] bodies)
    {
        ref var a = ref bodies[IndexA];
        ref var b = ref bodies[IndexB];
        Now(a, b, out var armA, out var armB);
        Apply(ref a, ref b, armA, armB, _impulse + _lower - _upper);
    }

    internal override void Solve(SolverBody[] bodies, bool correct)
    {
        ref var a = ref bodies[IndexA];
        ref var b = ref bodies[IndexB];
        var gap = Now(a, b, out var armA, out var armB);
        var length = gap.Length();
        if (length > 1e-6f) _axis = gap / length;
        var rod = MinLength >= MaxLength;
        if (rod || Frequency > 0)
        {
            var soft = !rod ? _spring : correct ? Soft : Softness.Rigid;
            var change = -_mass * soft.Mass * (Speed(a, b) + soft.Bias * (length - Length)) - soft.Impulse * _impulse;
            _impulse += change;
            Apply(ref a, ref b, armA, armB, change);
        }
        else _impulse = 0;
        if (!rod)
        {
            Apply(ref a, ref b, armA, armB, Limit(length - MinLength, Speed(a, b), _mass, ref _lower, correct));
            if (MaxLength < float.MaxValue) Apply(ref a, ref b, armA, armB, -Limit(MaxLength - length, -Speed(a, b), _mass, ref _upper, correct));
            else _upper = 0;
        }
        else (_lower, _upper) = (0, 0);
        Linear = _axis * (_impulse + _lower - _upper);

        float Speed(in SolverBody a, in SolverBody b) => Math2D.Dot(b.VelocityAt(armB) - a.VelocityAt(armA), _axis);
    }

    private void Apply(ref SolverBody a, ref SolverBody b, Vector2 armA, Vector2 armB, float impulse)
    {
        a.Pull(_axis * impulse, armA);
        b.Push(_axis * impulse, armB);
    }
}

/// <summary>Lets B turn about a point of A.</summary>
public sealed class HingeJoint2D : Joint2D
{
    private float _angle, _motor, _lower, _upper;

    internal HingeJoint2D(PhysicsWorld2D world, PhysicsBody2D? a, PhysicsBody2D? b, Vector2 anchor) : base(world, a, b, anchor, anchor) { }

    /// <summary>Radians B has turned on A since the joint was made, from -π to π.</summary>
    public float Angle => AngleBetween();
    public (float Lower, float Upper)? Limits { get; private set; }
    public float MotorSpeed { get; private set; }
    public float MaxMotorTorque { get; private set; }

    /// <summary>Keeps the angle between two values in radians, within -π and π.</summary>
    public void SetLimits(float lower, float upper)
    {
        CheckRange(lower, upper);
        Limits = (lower, upper);
        WakeUp();
    }

    public void ClearLimits()
    {
        Limits = null;
        WakeUp();
    }

    /// <summary>Turns B at a speed in rad/s with up to <paramref name="maxTorque"/> N·m. A torque of 0 switches it off; a speed of 0 is a brake.</summary>
    public void SetMotor(float speed, float maxTorque)
    {
        if (!(maxTorque >= 0) || !float.IsFinite(speed)) throw new ArgumentException("A motor needs a speed and a torque of 0 or more.");
        (MotorSpeed, MaxMotorTorque) = (speed, maxTorque);
        WakeUp();
    }

    private protected override void Start()
    {
        _angle = AngleBetween();
        if (MaxMotorTorque == 0) _motor = 0;
        if (Limits is null) (_lower, _upper) = (0, 0);
    }

    internal override void WarmStart(SolverBody[] bodies)
    {
        ref var a = ref bodies[IndexA];
        ref var b = ref bodies[IndexB];
        Now(a, b, out var armA, out var armB);
        Turn(ref a, ref b, _motor + _lower - _upper);
        a.Pull(Linear, armA);
        b.Push(Linear, armB);
    }

    internal override void Solve(SolverBody[] bodies, bool correct)
    {
        ref var a = ref bodies[IndexA];
        ref var b = ref bodies[IndexB];
        if (SpinMass > 0)
        {
            if (MaxMotorTorque > 0)
            {
                var most = MaxMotorTorque * Step;
                var total = Math.Clamp(_motor - SpinMass * (b.Spin - a.Spin - MotorSpeed), -most, most);
                Turn(ref a, ref b, total - _motor);
                _motor = total;
            }
            if (Limits is var (lower, upper))
            {
                var angle = AngleNow(a, b, _angle);
                Turn(ref a, ref b, Limit(angle - lower, b.Spin - a.Spin, SpinMass, ref _lower, correct));
                Turn(ref a, ref b, -Limit(upper - angle, a.Spin - b.Spin, SpinMass, ref _upper, correct));
            }
        }
        Pin(ref a, ref b, correct);
    }

    private static void Turn(ref SolverBody a, ref SolverBody b, float impulse)
    {
        a.Spin -= a.InverseInertia * impulse;
        b.Spin += b.InverseInertia * impulse;
    }
}

/// <summary>Holds B to A without any play.</summary>
public sealed class FixedJoint2D : Joint2D
{
    private float _angle, _turn;

    internal FixedJoint2D(PhysicsWorld2D world, PhysicsBody2D? a, PhysicsBody2D? b, Vector2 anchor) : base(world, a, b, anchor, anchor) { }

    private protected override void Start() => _angle = AngleBetween();

    internal override void WarmStart(SolverBody[] bodies)
    {
        ref var a = ref bodies[IndexA];
        ref var b = ref bodies[IndexB];
        Now(a, b, out var armA, out var armB);
        a.Spin -= a.InverseInertia * _turn;
        b.Spin += b.InverseInertia * _turn;
        a.Pull(Linear, armA);
        b.Push(Linear, armB);
    }

    internal override void Solve(SolverBody[] bodies, bool correct)
    {
        ref var a = ref bodies[IndexA];
        ref var b = ref bodies[IndexB];
        var soft = correct ? Soft : Softness.Rigid;
        var change = -SpinMass * soft.Mass * (b.Spin - a.Spin + soft.Bias * AngleNow(a, b, _angle)) - soft.Impulse * _turn;
        _turn += change;
        a.Spin -= a.InverseInertia * change;
        b.Spin += b.InverseInertia * change;
        Pin(ref a, ref b, correct);
    }
}

/// <summary>What <see cref="SliderJoint2D"/> and <see cref="WheelJoint2D"/> share: B moves along a line fixed to A.</summary>
public abstract class LineJoint2D : Joint2D
{
    private readonly Vector2 _localAxis;
    private protected Vector2 Axis;
    private protected float Side, Spring, Lower, Upper;
    private Softness _spring;

    private protected LineJoint2D(PhysicsWorld2D world, PhysicsBody2D? a, PhysicsBody2D? b, Vector2 anchor, Vector2 axis) : base(world, a, b, anchor, anchor)
    {
        if (!(axis.LengthSquared() > 1e-12f) || !Math2D.IsFinite(axis)) throw new ArgumentException("The axis needs a direction.");
        axis = Vector2.Normalize(axis);
        _localAxis = a?.Pose.Q.Unapply(axis) ?? axis;
    }

    /// <summary>Metres B is along the axis from where it was when the joint was made.</summary>
    public float Translation => Math2D.Dot(AnchorB - AnchorA, WorldAxis);
    public Vector2 WorldAxis => BodyA?.Pose.Q.Apply(_localAxis) ?? _localAxis;
    public (float Lower, float Upper)? Limits { get; private set; }
    /// <summary>Swings per second of the spring that pulls the translation back to 0; 0 is none.</summary>
    public float Frequency { get; private set; }
    public float DampingRatio { get; private set; }

    /// <summary>Keeps the translation between two values in metres.</summary>
    public void SetLimits(float lower, float upper)
    {
        CheckRange(lower, upper);
        Limits = (lower, upper);
        WakeUp();
    }

    public void ClearLimits()
    {
        Limits = null;
        WakeUp();
    }

    public void SetSpring(float frequency, float dampingRatio = 0.7f)
    {
        if (!(frequency >= 0) || !(dampingRatio >= 0)) throw new ArgumentException("A spring needs a frequency and damping of 0 or more.");
        (Frequency, DampingRatio) = (frequency, dampingRatio);
        WakeUp();
    }

    private protected override void Start()
    {
        Axis = WorldAxis;
        _spring = Softness.Make(Frequency, DampingRatio, Step);
        if (Frequency == 0) Spring = 0;
        if (Limits is null) (Lower, Upper) = (0, 0);
    }

    /// <summary>The axis as A has turned it, and the lever of a push along <paramref name="direction"/> on each body.</summary>
    private protected static (float A, float B) Levers(Vector2 gap, Vector2 armA, Vector2 armB, Vector2 direction) =>
        (Math2D.Cross(gap + armA, direction), Math2D.Cross(armB, direction));

    private protected float LineMass((float A, float B) lever) =>
        MassA + MassB + InertiaA * lever.A * lever.A + InertiaB * lever.B * lever.B is > 0 and var k ? 1 / k : 0;

    private protected static float Speed(in SolverBody a, in SolverBody b, Vector2 direction, (float A, float B) lever) =>
        Math2D.Dot(direction, b.Velocity - a.Velocity) + lever.B * b.Spin - lever.A * a.Spin;

    private protected static void Push(ref SolverBody a, ref SolverBody b, Vector2 direction, (float A, float B) lever, float impulse)
    {
        a.Velocity -= direction * (a.InverseMass * impulse);
        a.Spin -= a.InverseInertia * lever.A * impulse;
        b.Velocity += direction * (b.InverseMass * impulse);
        b.Spin += b.InverseInertia * lever.B * impulse;
    }

    private protected void SolveLine(ref SolverBody a, ref SolverBody b, Vector2 gap, Vector2 axis, (float A, float B) lever, bool correct)
    {
        var mass = LineMass(lever);
        var translation = Math2D.Dot(axis, gap);
        if (Frequency > 0)
        {
            var change = -mass * _spring.Mass * (Speed(a, b, axis, lever) + _spring.Bias * translation) - _spring.Impulse * Spring;
            Spring += change;
            Push(ref a, ref b, axis, lever, change);
        }
        if (Limits is not var (lower, upper)) return;
        Push(ref a, ref b, axis, lever, Limit(translation - lower, Speed(a, b, axis, lever), mass, ref Lower, correct));
        Push(ref a, ref b, axis, lever, -Limit(upper - translation, -Speed(a, b, axis, lever), mass, ref Upper, correct));
    }
}

/// <summary>Lets B slide along a line of A without turning: lifts, drawers and pistons.</summary>
public sealed class SliderJoint2D : LineJoint2D
{
    private float _angle, _turn, _motor;

    internal SliderJoint2D(PhysicsWorld2D world, PhysicsBody2D? a, PhysicsBody2D? b, Vector2 anchor, Vector2 axis) : base(world, a, b, anchor, axis) { }

    public float MotorSpeed { get; private set; }
    public float MaxMotorForce { get; private set; }

    /// <summary>Moves B along the axis at a speed in m/s with up to <paramref name="maxForce"/> newtons. A force of 0 switches it off.</summary>
    public void SetMotor(float speed, float maxForce)
    {
        if (!(maxForce >= 0) || !float.IsFinite(speed)) throw new ArgumentException("A motor needs a speed and a force of 0 or more.");
        (MotorSpeed, MaxMotorForce) = (speed, maxForce);
        WakeUp();
    }

    private protected override void Start()
    {
        base.Start();
        _angle = AngleBetween();
        if (MaxMotorForce == 0) _motor = 0;
    }

    internal override void WarmStart(SolverBody[] bodies)
    {
        ref var a = ref bodies[IndexA];
        ref var b = ref bodies[IndexB];
        var gap = Now(a, b, out var armA, out var armB);
        var axis = a.Turn.Apply(Axis);
        var side = Math2D.Left(axis);
        Push(ref a, ref b, axis, Levers(gap, armA, armB, axis), _motor + Spring + Lower - Upper);
        Push(ref a, ref b, side, Levers(gap, armA, armB, side), Side);
        a.Spin -= a.InverseInertia * _turn;
        b.Spin += b.InverseInertia * _turn;
    }

    internal override void Solve(SolverBody[] bodies, bool correct)
    {
        ref var a = ref bodies[IndexA];
        ref var b = ref bodies[IndexB];
        var gap = Now(a, b, out var armA, out var armB);
        var axis = a.Turn.Apply(Axis);
        var along = Levers(gap, armA, armB, axis);
        if (MaxMotorForce > 0)
        {
            var most = MaxMotorForce * Step;
            var total = Math.Clamp(_motor - LineMass(along) * (Speed(a, b, axis, along) - MotorSpeed), -most, most);
            Push(ref a, ref b, axis, along, total - _motor);
            _motor = total;
        }
        SolveLine(ref a, ref b, gap, axis, along, correct);

        // Sideways movement and turning are solved together.
        var side = Math2D.Left(axis);
        var lever = Levers(gap, armA, armB, side);
        var soft = correct ? Soft : Softness.Rigid;
        var speed = Speed(a, b, side, lever) + soft.Bias * Math2D.Dot(side, gap);
        var spin = b.Spin - a.Spin + soft.Bias * AngleNow(a, b, _angle);
        var k11 = MassA + MassB + InertiaA * lever.A * lever.A + InertiaB * lever.B * lever.B;
        var k12 = InertiaA * lever.A + InertiaB * lever.B;
        var k22 = InertiaA + InertiaB is > 0 and var sum ? sum : 1;
        var determinant = k11 * k22 - k12 * k12;
        if (determinant != 0)
        {
            var push = -(k22 * speed - k12 * spin) / determinant * soft.Mass - soft.Impulse * Side;
            var turn = -(k11 * spin - k12 * speed) / determinant * soft.Mass - soft.Impulse * _turn;
            Side += push;
            _turn += turn;
            Push(ref a, ref b, side, lever, push);
            a.Spin -= a.InverseInertia * turn;
            b.Spin += b.InverseInertia * turn;
        }
        Linear = side * Side + axis * (_motor + Spring + Lower - Upper);
    }
}

/// <summary>A wheel B on a sprung axle of A: it slides along the axis, turns freely and can be driven.</summary>
public sealed class WheelJoint2D : LineJoint2D
{
    private float _motor;

    internal WheelJoint2D(PhysicsWorld2D world, PhysicsBody2D? a, PhysicsBody2D? b, Vector2 anchor, Vector2 axis) : base(world, a, b, anchor, axis) { }

    public float MotorSpeed { get; private set; }
    public float MaxMotorTorque { get; private set; }

    /// <summary>Turns the wheel at a speed in rad/s with up to <paramref name="maxTorque"/> N·m. A torque of 0 lets it roll.</summary>
    public void SetMotor(float speed, float maxTorque)
    {
        if (!(maxTorque >= 0) || !float.IsFinite(speed)) throw new ArgumentException("A motor needs a speed and a torque of 0 or more.");
        (MotorSpeed, MaxMotorTorque) = (speed, maxTorque);
        WakeUp();
    }

    private protected override void Start()
    {
        base.Start();
        if (MaxMotorTorque == 0) _motor = 0;
    }

    internal override void WarmStart(SolverBody[] bodies)
    {
        ref var a = ref bodies[IndexA];
        ref var b = ref bodies[IndexB];
        var gap = Now(a, b, out var armA, out var armB);
        var axis = a.Turn.Apply(Axis);
        var side = Math2D.Left(axis);
        Push(ref a, ref b, axis, Levers(gap, armA, armB, axis), Spring + Lower - Upper);
        Push(ref a, ref b, side, Levers(gap, armA, armB, side), Side);
        a.Spin -= a.InverseInertia * _motor;
        b.Spin += b.InverseInertia * _motor;
    }

    internal override void Solve(SolverBody[] bodies, bool correct)
    {
        ref var a = ref bodies[IndexA];
        ref var b = ref bodies[IndexB];
        if (MaxMotorTorque > 0)
        {
            var most = MaxMotorTorque * Step;
            var total = Math.Clamp(_motor - SpinMass * (b.Spin - a.Spin - MotorSpeed), -most, most);
            a.Spin -= a.InverseInertia * (total - _motor);
            b.Spin += b.InverseInertia * (total - _motor);
            _motor = total;
        }
        var gap = Now(a, b, out var armA, out var armB);
        var axis = a.Turn.Apply(Axis);
        SolveLine(ref a, ref b, gap, axis, Levers(gap, armA, armB, axis), correct);

        var side = Math2D.Left(axis);
        var lever = Levers(gap, armA, armB, side);
        var soft = correct ? Soft : Softness.Rigid;
        var push = -LineMass(lever) * soft.Mass * (Speed(a, b, side, lever) + soft.Bias * Math2D.Dot(side, gap)) - soft.Impulse * Side;
        Side += push;
        Push(ref a, ref b, side, lever, push);
        Linear = side * Side + axis * (Spring + Lower - Upper);
    }
}

public sealed partial class PhysicsWorld2D
{
    /// <summary>Joins two anchors in the world at the distance they have now. Set a range or a spring on the result.</summary>
    /// <param name="a">Null holds the other body to the world, here and in the other joints.</param>
    public DistanceJoint2D CreateDistanceJoint(PhysicsBody2D? a, PhysicsBody2D? b, Vector2 anchorA, Vector2 anchorB, bool collideConnected = false) =>
        Add(new DistanceJoint2D(this, a, b, anchorA, anchorB), collideConnected);

    /// <summary>Lets the bodies turn about <paramref name="anchor"/>, a point in the world.</summary>
    public HingeJoint2D CreateHingeJoint(PhysicsBody2D? a, PhysicsBody2D? b, Vector2 anchor, bool collideConnected = false) =>
        Add(new HingeJoint2D(this, a, b, anchor), collideConnected);

    public FixedJoint2D CreateFixedJoint(PhysicsBody2D? a, PhysicsBody2D? b, Vector2 anchor, bool collideConnected = false) =>
        Add(new FixedJoint2D(this, a, b, anchor), collideConnected);

    /// <summary>Lets B slide along <paramref name="axis"/>, a direction in the world that then turns with A.</summary>
    public SliderJoint2D CreateSliderJoint(PhysicsBody2D? a, PhysicsBody2D? b, Vector2 anchor, Vector2 axis, bool collideConnected = false) =>
        Add(new SliderJoint2D(this, a, b, anchor, axis), collideConnected);

    /// <summary>Hangs the wheel B on A at <paramref name="anchor"/>, sprung along <paramref name="axis"/>.</summary>
    public WheelJoint2D CreateWheelJoint(PhysicsBody2D? a, PhysicsBody2D? b, Vector2 anchor, Vector2 axis, bool collideConnected = false)
    {
        var wheel = Add(new WheelJoint2D(this, a, b, anchor, axis), collideConnected);
        wheel.SetSpring(4);
        return wheel;
    }

    private T Add<T>(T joint, bool collideConnected) where T : Joint2D
    {
        RequireIdle();
        joint.BodyA?.RequireAlive();
        joint.BodyB?.RequireAlive();
        if (joint.BodyA == joint.BodyB) throw new ArgumentException("A joint needs two bodies, or one body and the world.");
        if (joint.BodyA is { } a && a.World != this || joint.BodyB is { } b && b.World != this) throw new ArgumentException("The bodies belong to another world.");
        if (!Math2D.IsFinite(joint.LocalA) || !Math2D.IsFinite(joint.LocalB)) throw new ArgumentException("The anchor must be finite.");
        joint.BodyA?.Joints.Add(joint);
        joint.BodyB?.Joints.Add(joint);
        _joints.Add(joint);
        if (collideConnected) joint.CollideConnected = true;
        else if (joint is { BodyA: { } first, BodyB: not null }) Refilter(first);
        joint.WakeUp();
        return joint;
    }

    public void Destroy(Joint2D joint)
    {
        RequireIdle();
        if (!_joints.Remove(joint)) return;
        joint.IsDestroyed = true;
        joint.BodyA?.Joints.Remove(joint);
        joint.BodyB?.Joints.Remove(joint);
        if (joint is { BodyA: { } a, BodyB: not null, CollideConnected: false }) Refilter(a);
        joint.WakeUp();
    }
}
