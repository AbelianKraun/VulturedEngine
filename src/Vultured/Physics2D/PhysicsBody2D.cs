using System.Numerics;
using Vultured.Physics;

namespace Vultured.Physics2D;

/// <summary>
/// A rigid body in the XY plane. Create one with <see cref="PhysicsWorld2D.CreateBody"/>, or with a Rigid body 2D component
/// and read it back with <c>App.GetBody2D(node)</c>. Angles are radians, counterclockwise.
/// </summary>
public sealed partial class PhysicsBody2D
{
    private readonly List<Collider2D> _colliders = [];
    private BodyMotion _motion;
    private float _mass = 1;
    private bool _fixedRotation, _canSleep = true;
    private int _layer;
    private uint _collidesWith = PhysicsLayers.All;
    private Vector2 _velocity;
    private float _spin;
    private Pose2? _target;
    private bool _ledByNode;

    internal PhysicsBody2D(PhysicsWorld2D world, BodyMotion motion, Vector2 position, float angle)
    {
        World = world;
        _motion = motion;
        Pose = Before = new(position, Rot2.From(angle));
        Center = position;
    }

    internal PhysicsWorld2D World { get; }
    /// <summary>Where the body is after the last step, and before it.</summary>
    internal Pose2 Pose, Before;
    /// <summary>The centre of mass in the world and in the body's space.</summary>
    internal Vector2 Center, LocalCenter;
    internal float InverseMass, InverseInertia;
    /// <summary>The farthest any shape reaches from the centre of mass, and the depth it can go in before it passes through.</summary>
    internal float Extent, InnerRadius;
    internal Vector2 Force;
    internal float Torque;
    internal float SleepTime;
    /// <summary>It was told to rest, so finding itself on the ground does not wake it.</summary>
    internal bool SleepsOn;
    internal int AwakeIndex = -1, SolverIndex;
    internal List<Contact2D> Contacts { get; } = [];
    internal List<Joint2D> Joints { get; } = [];
    /// <summary>A character: it is told about the ground too, which never moves it.</summary>
    internal bool ReportsStatic { get; init; }
    /// <summary>The scripts of its node have collision or trigger callbacks.</summary>
    internal bool Listens { get; set; }
    /// <summary>Its velocity came from a target that has been reached.</summary>
    internal bool Reached { get; private set; }
    /// <summary>It is on the way to where its node was put, or just got there. A target from a script moves the node instead.</summary>
    internal bool FollowsNode => _ledByNode && (_target is not null || Reached);

    public bool IsDestroyed { get; internal set; }

    /// <summary>
    /// Free slot for the caller. While it holds a <see cref="Node"/>, as it does for components, that node's scripts get the
    /// body's collision and trigger callbacks.
    /// </summary>
    public object? Tag { get; set; }

    public IReadOnlyList<Collider2D> Colliders => _colliders;
    /// <summary>The same list without an enumerator on the heap, for the step.</summary>
    internal List<Collider2D> ColliderList => _colliders;

    public BodyMotion Motion
    {
        get => _motion;
        set
        {
            if (_motion == value) return;
            RequireAlive();
            WakeUp();
            World.Settle(this);
            _motion = value;
            (_velocity, _spin, _target) = (Vector2.Zero, 0, null);
            UpdateMass();
            foreach (var collider in _colliders.ToArray()) Rebuild(collider);
            WakeUp();
        }
    }

    public Vector2 Position => Pose.P;
    public float Angle => Pose.Q.Angle;
    public Vector2 CenterOfMass => Center;
    public bool IsAwake => AwakeIndex >= 0;

    /// <summary>Metres per second. A kinematic body keeps it until it changes or a target is set.</summary>
    public Vector2 LinearVelocity
    {
        get => _velocity;
        set
        {
            RequireFinite(value);
            if (_motion == BodyMotion.Static) return;
            (_velocity, Reached) = (value, false);
            if (value != Vector2.Zero) WakeUp();
        }
    }

    /// <summary>Radians per second.</summary>
    public float AngularVelocity
    {
        get => _spin;
        set
        {
            RequireFinite(new(value, 0));
            if (_motion == BodyMotion.Static || _fixedRotation && _motion == BodyMotion.Dynamic) return;
            (_spin, Reached) = (value, false);
            if (value != 0) WakeUp();
        }
    }

    internal void SetMotion(Vector2 velocity, float spin) => (_velocity, _spin) = (velocity, spin);

    /// <summary>Kilograms, spread evenly over the area of the colliders that are not triggers.</summary>
    public float Mass
    {
        get => _mass;
        set
        {
            if (!(value > 0) || !float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value), "The mass must be positive.");
            _mass = value;
            UpdateMass();
            WakeUp();
        }
    }

    /// <summary>Share of the speed lost each second, roughly: 0 is a vacuum.</summary>
    public float LinearDamping { get; set => field = NotNegative(value); }
    public float AngularDamping { get; set => field = NotNegative(value); }

    /// <summary>Share of the world's gravity the body feels; negative pulls the other way.</summary>
    public float GravityScale { get; set { field = value; WakeUp(); } } = 1;

    /// <summary>Keeps the body at its angle whatever hits it.</summary>
    public bool FixedRotation
    {
        get => _fixedRotation;
        set
        {
            _fixedRotation = value;
            if (value && _motion == BodyMotion.Dynamic) _spin = 0;
            UpdateMass();
        }
    }

    /// <summary>
    /// Stops a fast body at other moving bodies too, for bullets and small balls. Static and kinematic colliders always stop
    /// it.
    /// </summary>
    public bool Continuous { get; set; }

    /// <summary>Whether the body may rest without being simulated once it stands still.</summary>
    public bool CanSleep
    {
        get => _canSleep;
        set
        {
            _canSleep = value;
            if (!value) WakeUp();
        }
    }

    /// <summary>Collision layer, 0 to 31. The project's collision matrix says which layers meet.</summary>
    public int Layer
    {
        get => _layer;
        set
        {
            _ = PhysicsLayers.Bit(value);
            if (_layer == value) return;
            _layer = value;
            World.Refilter(this);
        }
    }

    /// <summary>The layers this body meets, one bit each, besides what the project's collision matrix allows. Both bodies must accept each other.</summary>
    public uint CollidesWith
    {
        get => _collidesWith;
        set
        {
            if (_collidesWith == value) return;
            _collidesWith = value;
            World.Refilter(this);
        }
    }

    /// <summary>Adds a shape to the body.</summary>
    /// <param name="angle">Radians the shape is turned by on the body.</param>
    public Collider2D AddCollider(Shape2D shape, Vector2 offset = default, float angle = 0, PhysicsMaterial2D? material = null,
        bool isTrigger = false, bool oneWay = false) => Add(shape, offset, angle, material ?? PhysicsMaterial2D.Default, isTrigger, oneWay, ColliderUse.Both);

    internal Collider2D Add(Shape2D shape, Vector2 offset, float angle, PhysicsMaterial2D material, bool isTrigger, bool oneWay, ColliderUse use)
    {
        RequireAlive();
        ArgumentNullException.ThrowIfNull(shape);
        shape.Validate();
        material.Validate();
        RequireFinite(offset);
        // The flags first: without fixtures they rebuild nothing.
        var collider = new Collider2D(this, shape, offset, angle, material) { Use = use, IsTrigger = isTrigger, OneWay = oneWay };
        collider.CreateFixtures();
        Attach(collider);
        return collider;
    }

    /// <summary>Adds one-sided edges that only touch, such as the outline of a tilemap.</summary>
    internal Collider2D AddOutline(IEnumerable<(Hull2D Hull, ChainLink Link)> edges, PhysicsMaterial2D material)
    {
        var collider = new Collider2D(this, new Shape2D.Edge([]), default, 0, material) { Use = ColliderUse.Contacts };
        foreach (var (hull, link) in edges) collider.Fixtures.Add(new(collider, hull, link));
        Attach(collider);
        return collider;
    }

    private void Attach(Collider2D collider)
    {
        _colliders.Add(collider);
        foreach (var fixture in collider.Fixtures) World.Add(fixture);
        UpdateMass();
        WakeUp();
    }

    internal void Remove(Collider2D collider)
    {
        if (!_colliders.Remove(collider)) return;
        collider.IsDestroyed = true;
        foreach (var fixture in collider.Fixtures) World.Remove(fixture);
        collider.Fixtures.Clear();
        if (IsDestroyed) return;
        UpdateMass();
        WakeUp();
    }

    /// <summary>Makes the fixtures of a collider again after one of its properties changed.</summary>
    internal void Rebuild(Collider2D collider)
    {
        if (!_colliders.Contains(collider) || (collider.Use & ColliderUse.Queries) == 0) return;
        foreach (var fixture in collider.Fixtures) World.Remove(fixture);
        collider.Fixtures.Clear();
        collider.CreateFixtures();
        foreach (var fixture in collider.Fixtures) World.Add(fixture);
        UpdateMass();
        WakeUp();
    }

    private void UpdateMass()
    {
        if (_motion == BodyMotion.Static)
        {
            (LocalCenter, Center, InverseMass, InverseInertia, Extent) = (Vector2.Zero, Pose.P, 0, 0, 0);
            return;
        }
        float area = 0, moment = 0;
        var center = Vector2.Zero;
        foreach (var collider in _colliders)
        {
            if (collider.IsTrigger) continue;
            foreach (var fixture in collider.Fixtures)
            {
                var (own, middle, about) = fixture.Hull.Mass();
                area += own;
                center += middle * own;
                moment += about + own * Math2D.Dot(middle, middle);
            }
        }
        if (area > 0) center /= area;
        // The point the centre of mass moves to keeps its speed.
        var old = Center;
        LocalCenter = center;
        Center = Pose.Apply(center);
        _velocity += Math2D.Cross(_spin, Center - old);
        InverseMass = _motion == BodyMotion.Dynamic ? 1 / _mass : 0;
        var inertia = area > 0 ? MathF.Max(1e-9f, (moment / area - Math2D.Dot(center, center)) * _mass) : _mass;
        InverseInertia = _motion == BodyMotion.Dynamic && !_fixedRotation ? 1 / inertia : 0;

        (Extent, InnerRadius) = (0, float.PositiveInfinity);
        foreach (var collider in _colliders)
        {
            if (collider.IsTrigger) continue;
            foreach (var fixture in collider.Fixtures)
            {
                InnerRadius = MathF.Min(InnerRadius, fixture.Hull.InnerRadius);
                foreach (var point in fixture.Hull.Points) Extent = MathF.Max(Extent, Vector2.Distance(point, center) + fixture.Hull.Radius);
            }
        }
    }

    /// <summary>A push in newtons through the centre of mass during the next step. Call it from FixedUpdate to keep pushing.</summary>
    public void ApplyForce(Vector2 force) => ApplyForceAt(force, Center);

    /// <summary>A push in newtons at a point of the world during the next step.</summary>
    public void ApplyForceAt(Vector2 force, Vector2 point)
    {
        if (!RequireDynamic(force)) return;
        Force += force;
        Torque += Math2D.Cross(point - Center, force);
        WakeUp();
    }

    /// <summary>A turn in N·m during the next step.</summary>
    public void ApplyTorque(float torque)
    {
        if (!RequireDynamic(new(torque, 0))) return;
        Torque += torque;
        WakeUp();
    }

    /// <summary>An immediate change of speed by <paramref name="impulse"/> (N·s) over the mass.</summary>
    public void ApplyImpulse(Vector2 impulse) => ApplyImpulseAt(impulse, Center);

    public void ApplyImpulseAt(Vector2 impulse, Vector2 point)
    {
        if (!RequireDynamic(impulse)) return;
        _velocity += impulse * InverseMass;
        _spin += Math2D.Cross(point - Center, impulse) * InverseInertia;
        WakeUp();
    }

    public void ApplyAngularImpulse(float impulse)
    {
        if (!RequireDynamic(new(impulse, 0))) return;
        _spin += impulse * InverseInertia;
        WakeUp();
    }

    /// <summary>The speed of the point of the body at <paramref name="point"/> in the world.</summary>
    public Vector2 VelocityAt(Vector2 point) => _velocity + Math2D.Cross(_spin, point - Center);

    /// <summary>
    /// Sends a kinematic body to a pose over the next step, so it pushes and carries what it meets. Its velocity becomes the
    /// one the way there takes.
    /// </summary>
    public void SetKinematicTarget(Vector2 position, float angle) => SetKinematicTarget(new Pose2(position, Rot2.From(angle)));

    /// <summary>As <see cref="SetKinematicTarget(Vector2, float)"/>, for a node that something else moved.</summary>
    internal void FollowNode(in Pose2 node)
    {
        SetKinematicTarget(node);
        _ledByNode = true;
    }

    internal void SetKinematicTarget(in Pose2 target)
    {
        RequireAlive();
        RequireFinite(target.P);
        if (_motion != BodyMotion.Kinematic) throw new InvalidOperationException("Only a kinematic body follows a target.");
        if (target == Pose && _velocity == Vector2.Zero && _spin == 0)
        {
            _target = null;
            return;
        }
        (_target, _ledByNode) = (target, false);
        WakeUp();
    }

    /// <summary>Turns the target into velocities at the start of a step.</summary>
    internal void Head(float seconds)
    {
        if (_target is { } target)
        {
            _velocity = (target.Apply(LocalCenter) - Center) / seconds;
            _spin = Math2D.Wrap(target.Q.Then(Pose.Q.Inverse).Angle) / seconds;
            return;
        }
        if (!Reached) return;
        (_velocity, _spin, Reached) = (Vector2.Zero, 0, false);
    }

    /// <summary>Puts the body where the step took it. A target is met exactly.</summary>
    internal void Arrive(Vector2 center, Rot2 rotation)
    {
        if (_target is { } target)
        {
            (Pose, _target, Reached) = (target, null, true);
            Center = Pose.Apply(LocalCenter);
            return;
        }
        Center = center;
        Pose = new(center - rotation.Apply(LocalCenter), rotation);
    }

    /// <summary>Moves the body at once, without meeting anything on the way. Its velocity stays.</summary>
    public void SetPose(Vector2 position, float angle) => SetPose(new Pose2(position, Rot2.From(angle)));

    internal void SetPose(in Pose2 pose)
    {
        RequireAlive();
        RequireFinite(pose.P);
        foreach (var contact in Contacts)
            // Nothing simulates a static body, so what rests in it or near it has to look again: it may leave a trigger or be hit.
            if (_motion == BodyMotion.Static) contact.Other(this).WakeUp();
            else World.WakeOther(contact, this);
        Pose = Before = pose;
        Center = pose.Apply(LocalCenter);
        _target = null;
        World.Refit(this);
        WakeUp();
    }

    /// <summary>The pose between the last two steps, for drawing.</summary>
    public void GetInterpolatedPose(float alpha, out Vector2 position, out float angle)
    {
        var pose = Interpolated(alpha);
        (position, angle) = (pose.P, pose.Q.Angle);
    }

    internal Pose2 Interpolated(float alpha)
    {
        if (Before == Pose) return Pose;
        var (c, s) = (float.Lerp(Before.Q.C, Pose.Q.C, alpha), float.Lerp(Before.Q.S, Pose.Q.S, alpha));
        var length = MathF.Sqrt(c * c + s * s);
        return new(Vector2.Lerp(Before.P, Pose.P, alpha), length > 1e-3f ? new(c / length, s / length) : Pose.Q);
    }

    /// <summary>Simulates the body and what it touches again.</summary>
    public void WakeUp()
    {
        if (_motion != BodyMotion.Static && !IsDestroyed) World.Wake(this);
    }

    /// <summary>Stops the body until something touches it or a script moves it.</summary>
    public void Sleep()
    {
        RequireAlive();
        if (_motion == BodyMotion.Static) return;
        (_velocity, _spin, _target, Force, Torque) = (Vector2.Zero, 0, null, Vector2.Zero, 0);
        World.Settle(this);
        SleepsOn = true;
    }

    public void Destroy() => World.Destroy(this);

    internal void Forget() => _colliders.Clear();

    private bool RequireDynamic(Vector2 value)
    {
        RequireAlive();
        RequireFinite(value);
        return _motion == BodyMotion.Dynamic;
    }

    internal void RequireAlive() => ObjectDisposedException.ThrowIf(IsDestroyed, this);

    private static void RequireFinite(Vector2 value)
    {
        if (!Math2D.IsFinite(value)) throw new ArgumentException("The value must be finite.");
    }

    private static float NotNegative(float value) =>
        value >= 0 && float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), "Damping cannot be negative.");
}
