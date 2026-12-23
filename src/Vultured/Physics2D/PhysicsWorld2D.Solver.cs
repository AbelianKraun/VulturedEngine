using System.Numerics;
using System.Runtime.CompilerServices;
using Vultured.Physics;

namespace Vultured.Physics2D;

/// <summary>What the solver changes about a body during a step. Static bodies share the first one, which never moves.</summary>
internal struct SolverBody
{
    public Vector2 Velocity;
    public float Spin;
    /// <summary>How far the body came since the step began.</summary>
    public Vector2 Delta;
    public Rot2 Turn;
    public float InverseMass, InverseInertia;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Push(Vector2 impulse, Vector2 arm)
    {
        Velocity += impulse * InverseMass;
        Spin += InverseInertia * (arm.X * impulse.Y - arm.Y * impulse.X);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Pull(Vector2 impulse, Vector2 arm)
    {
        Velocity -= impulse * InverseMass;
        Spin -= InverseInertia * (arm.X * impulse.Y - arm.Y * impulse.X);
    }

    public readonly Vector2 VelocityAt(Vector2 arm) => new(Velocity.X - Spin * arm.Y, Velocity.Y + Spin * arm.X);
}

/// <summary>A constraint that gives like a damped spring, whatever the masses.</summary>
internal readonly record struct Softness(float Bias, float Mass, float Impulse)
{
    public static readonly Softness Rigid = new(0, 1, 0);

    public static Softness Make(float hertz, float damping, float seconds)
    {
        if (hertz <= 0) return new(0, 1, 0);
        var omega = MathF.Tau * hertz;
        var a1 = 2 * damping + seconds * omega;
        var a2 = seconds * omega * a1;
        var a3 = 1 / (1 + a2);
        return new(omega / a1, a2 * a3, a3);
    }
}

public sealed partial class PhysicsWorld2D
{
    private const int Substeps = 4;
    /// <summary>Speed at which overlapping bodies part, and under which they do not bounce, in m/s.</summary>
    private const float PushSpeed = 3, BounceSpeed = 1;
    private const float MaxSpeed = 400;
    /// <summary>A body slower than this for this long rests.</summary>
    private const float SleepSpeed = 0.05f, SleepSeconds = 0.5f;

    private struct PointConstraint
    {
        public Vector2 ArmA, ArmB;
        public float Separation, NormalMass, TangentMass, Approach;
        public float NormalImpulse, TangentImpulse, TotalImpulse, MaxImpulse;
    }

    private struct ContactConstraint
    {
        public int A, B, Count;
        public Vector2 Normal;
        public float Friction, Bounce;
        public Softness Soft;
        public PointConstraint P0, P1;
        public Contact2D Contact;
    }

    private SolverBody[] _solving = [new() { Turn = Rot2.Identity }];
    private (Vector2 Push, float Turn, float Linear, float Angular)[] _forces = [default];
    private ContactConstraint[] _constraints = [];
    private readonly List<Joint2D> _solvingJoints = [];
    private readonly List<PhysicsBody2D> _fast = [], _resting = [];
    private int[] _islands = [];

    private void Solve(float seconds)
    {
        var step = seconds / Substeps;
        var count = _awake.Count + 1;
        if (_solving.Length < count)
        {
            Array.Resize(ref _solving, count * 3 / 2);
            Array.Resize(ref _forces, _solving.Length);
        }
        for (var index = 1; index < count; index++)
        {
            var body = _awake[index - 1];
            body.SolverIndex = index;
            _solving[index] = new()
            {
                Velocity = body.LinearVelocity, Spin = body.AngularVelocity, Turn = Rot2.Identity,
                InverseMass = body.InverseMass, InverseInertia = body.InverseInertia,
            };
            _forces[index] = body.Motion == BodyMotion.Dynamic
                ? ((Gravity * body.GravityScale + body.Force * body.InverseMass) * step, body.Torque * body.InverseInertia * step,
                    1 / (1 + step * body.LinearDamping), 1 / (1 + step * body.AngularDamping))
                : (default, 0, 1, 1);
            (body.Force, body.Torque) = (Vector2.Zero, 0);
        }

        var constraints = Prepare(step);
        _solvingJoints.Clear();
        foreach (var joint in _joints)
        {
            if (joint.BodyA?.IsAwake != true && joint.BodyB?.IsAwake != true) continue;
            _solvingJoints.Add(joint);
            joint.Prepare(step);
        }

        var bodies = _solving;
        for (var substep = 0; substep < Substeps; substep++)
        {
            for (var index = 1; index < count; index++)
            {
                ref var body = ref bodies[index];
                ref var force = ref _forces[index];
                body.Velocity = (body.Velocity + force.Push) * force.Linear;
                body.Spin = (body.Spin + force.Turn) * force.Angular;
                if (body.Velocity.LengthSquared() > MaxSpeed * MaxSpeed) body.Velocity *= MaxSpeed / body.Velocity.Length();
            }
            foreach (var joint in _solvingJoints) joint.WarmStart(bodies);
            WarmStart(bodies, constraints);
            foreach (var joint in _solvingJoints) joint.Solve(bodies, correct: true);
            SolveContacts(bodies, constraints, 1 / step, correct: true);
            for (var index = 1; index < count; index++)
            {
                ref var body = ref bodies[index];
                body.Delta += body.Velocity * step;
                body.Turn = body.Turn.Integrate(body.Spin * step);
            }
            // Once more without the push that parts overlaps, so it leaves no speed behind.
            foreach (var joint in _solvingJoints) joint.Solve(bodies, correct: false);
            SolveContacts(bodies, constraints, 1 / step, correct: false);
        }
        Bounce(bodies, constraints);
        Store(constraints);
        Finish(seconds);
    }

    private int Prepare(float step)
    {
        if (_constraints.Length < _active.Count) _constraints = new ContactConstraint[_active.Count * 3 / 2];
        // As stiff as the substep allows, and stiffer against what cannot give way.
        var hertz = MathF.Min(30, 0.25f / step);
        var soft = Softness.Make(hertz, 10, step);
        var firm = Softness.Make(2 * hertz, 10, step);
        var count = 0;
        // The ground has the last word.
        for (var pass = 0; pass < 2; pass++)
            foreach (var contact in _active)
            {
                if (contact.Manifold.Count == 0 || !contact.Solves) continue;
                var (a, b) = (contact.BodyA, contact.BodyB);
                var grounded = a.InverseMass == 0 || b.InverseMass == 0;
                if (grounded != (pass == 1)) continue;
                ref var constraint = ref _constraints[count++];
                var (first, second) = (contact.A.Collider.Material, contact.B.Collider.Material);
                constraint.Contact = contact;
                (constraint.A, constraint.B) = (a.IsAwake ? a.SolverIndex : 0, b.IsAwake ? b.SolverIndex : 0);
                constraint.Count = contact.Manifold.Count;
                constraint.Normal = contact.Manifold.Normal;
                constraint.Friction = MathF.Sqrt(first.Friction * second.Friction);
                constraint.Bounce = MathF.Max(first.Bounce, second.Bounce);
                constraint.Soft = grounded ? firm : soft;
                Fill(ref constraint.P0, contact.Manifold.P0, constraint.Normal, a, b);
                if (constraint.Count > 1) Fill(ref constraint.P1, contact.Manifold.P1, constraint.Normal, a, b);
            }
        return count;

        static void Fill(ref PointConstraint point, in ManifoldPoint source, Vector2 normal, PhysicsBody2D a, PhysicsBody2D b)
        {
            var (armA, armB) = (source.Point - a.Center, source.Point - b.Center);
            (point.ArmA, point.ArmB) = (armA, armB);
            // What is left once the movement of the arms is added back.
            point.Separation = source.Separation - Math2D.Dot(armB - armA, normal);
            var tangent = Math2D.Right(normal);
            point.NormalMass = Mass(normal);
            point.TangentMass = Mass(tangent);
            point.Approach = Math2D.Dot(b.VelocityAt(source.Point) - a.VelocityAt(source.Point), normal);
            (point.NormalImpulse, point.TangentImpulse, point.TotalImpulse, point.MaxImpulse) = (source.NormalImpulse, source.TangentImpulse, 0, 0);

            float Mass(Vector2 axis)
            {
                var (ra, rb) = (Math2D.Cross(armA, axis), Math2D.Cross(armB, axis));
                var k = a.InverseMass + b.InverseMass + a.InverseInertia * ra * ra + b.InverseInertia * rb * rb;
                return k > 0 ? 1 / k : 0;
            }
        }
    }

    private void WarmStart(SolverBody[] bodies, int count)
    {
        for (var index = 0; index < count; index++)
        {
            ref var c = ref _constraints[index];
            ref var a = ref bodies[c.A];
            ref var b = ref bodies[c.B];
            var tangent = Math2D.Right(c.Normal);
            for (var side = 0; side < c.Count; side++)
            {
                ref var point = ref side == 0 ? ref c.P0 : ref c.P1;
                var impulse = c.Normal * point.NormalImpulse + tangent * point.TangentImpulse;
                a.Pull(impulse, point.ArmA);
                b.Push(impulse, point.ArmB);
            }
        }
    }

    private void SolveContacts(SolverBody[] bodies, int count, float rate, bool correct)
    {
        for (var index = 0; index < count; index++)
        {
            ref var c = ref _constraints[index];
            ref var a = ref bodies[c.A];
            ref var b = ref bodies[c.B];
            var normal = c.Normal;
            var tangent = new Vector2(normal.Y, -normal.X);
            var shift = b.Delta - a.Delta;

            for (var side = 0; side < c.Count; side++)
            {
                ref var point = ref side == 0 ? ref c.P0 : ref c.P1;
                var slip = b.VelocityAt(point.ArmB) - a.VelocityAt(point.ArmA);
                var limit = c.Friction * point.NormalImpulse;
                var total = Math.Clamp(point.TangentImpulse - point.TangentMass * Math2D.Dot(slip, tangent), -limit, limit);
                var impulse = tangent * (total - point.TangentImpulse);
                point.TangentImpulse = total;
                a.Pull(impulse, point.ArmA);
                b.Push(impulse, point.ArmB);
            }
            for (var side = 0; side < c.Count; side++)
            {
                ref var point = ref side == 0 ? ref c.P0 : ref c.P1;
                var moved = shift + b.Turn.Apply(point.ArmB) - a.Turn.Apply(point.ArmA);
                var separation = Math2D.Dot(moved, normal) + point.Separation;
                float bias = 0, mass = 1, give = 0;
                if (separation > 0) bias = separation * rate;
                else if (correct)
                {
                    bias = MathF.Max(c.Soft.Bias * separation, -PushSpeed);
                    (mass, give) = (c.Soft.Mass, c.Soft.Impulse);
                }
                var speed = Math2D.Dot(b.VelocityAt(point.ArmB) - a.VelocityAt(point.ArmA), normal);
                var total = MathF.Max(point.NormalImpulse - point.NormalMass * mass * (speed + bias) - give * point.NormalImpulse, 0);
                var impulse = normal * (total - point.NormalImpulse);
                point.NormalImpulse = total;
                if (total > point.MaxImpulse) point.MaxImpulse = total;
                if (!correct) point.TotalImpulse += total;
                a.Pull(impulse, point.ArmA);
                b.Push(impulse, point.ArmB);
            }
        }
    }

    private void Bounce(SolverBody[] bodies, int count)
    {
        for (var index = 0; index < count; index++)
        {
            ref var c = ref _constraints[index];
            if (c.Bounce == 0) continue;
            ref var a = ref bodies[c.A];
            ref var b = ref bodies[c.B];
            for (var side = 0; side < c.Count; side++)
            {
                ref var point = ref side == 0 ? ref c.P0 : ref c.P1;
                if (point.Approach > -BounceSpeed || point.MaxImpulse == 0) continue;
                var speed = Math2D.Dot(b.VelocityAt(point.ArmB) - a.VelocityAt(point.ArmA), c.Normal);
                var total = MathF.Max(point.NormalImpulse - point.NormalMass * (speed + c.Bounce * point.Approach), 0);
                var impulse = c.Normal * (total - point.NormalImpulse);
                point.TotalImpulse += total - point.NormalImpulse;
                point.NormalImpulse = total;
                a.Pull(impulse, point.ArmA);
                b.Push(impulse, point.ArmB);
            }
        }
    }

    private void Store(int count)
    {
        for (var index = 0; index < count; index++)
        {
            ref var c = ref _constraints[index];
            ref var manifold = ref c.Contact.Manifold;
            Copy(c.P0, ref manifold.P0);
            if (c.Count > 1) Copy(c.P1, ref manifold.P1);
            // A contact made ahead of time counts once it pushes.
            c.Contact.Touching |= c.P0.MaxImpulse > 0 || c.Count > 1 && c.P1.MaxImpulse > 0;
            c.Contact = null!;
        }

        static void Copy(in PointConstraint from, ref ManifoldPoint to) =>
            (to.NormalImpulse, to.TangentImpulse, to.TotalImpulse, to.MaxImpulse) = (from.NormalImpulse, from.TangentImpulse, from.TotalImpulse, from.MaxImpulse);
    }

    /// <summary>Moves the bodies to where the solver took them, stops the fast ones at walls and lets the slow ones rest.</summary>
    private void Finish(float seconds)
    {
        _fast.Clear();
        foreach (var body in _awake)
        {
            ref var solved = ref _solving[body.SolverIndex];
            if (body.Motion == BodyMotion.Dynamic) body.SetMotion(solved.Velocity, solved.Spin);
            body.Arrive(body.Center + solved.Delta, body.Pose.Q.Then(solved.Turn));
            var spin = MathF.Abs(solved.Spin);
            if (body.Motion == BodyMotion.Dynamic && float.IsFinite(body.InnerRadius)
                && (solved.Velocity.Length() + spin * body.Extent) * seconds > 0.5f * body.InnerRadius) _fast.Add(body);
            var slow = solved.Velocity.LengthSquared() < SleepSpeed * SleepSpeed && spin * body.Extent < SleepSpeed;
            body.SleepTime = slow && body.CanSleep ? body.SleepTime + seconds : 0;
        }
        foreach (var body in _fast) StopAtWalls(body);
        foreach (var body in _awake)
            foreach (var collider in body.ColliderList)
                foreach (var fixture in collider.Fixtures) Refit(fixture, body, seconds);
        Rest();
    }

    /// <summary>Rests the groups of touching and joined bodies in which every one has been slow for a while.</summary>
    private void Rest()
    {
        var count = _awake.Count;
        if (_islands.Length < count) _islands = new int[Math.Max(64, count * 3 / 2)];
        for (var index = 0; index < count; index++) _islands[index] = index;
        foreach (var contact in _active)
            if (contact is { Touching: true, Sensor: false }) Link(contact.BodyA, contact.BodyB);
        foreach (var joint in _solvingJoints)
            if (joint is { BodyA: { } a, BodyB: { } b }) Link(a, b);

        for (var index = 0; index < count; index++)
        {
            var root = Find(index);
            _awake[root].SleepTime = MathF.Min(_awake[root].SleepTime, _awake[index].SleepTime);
        }
        _resting.Clear();
        for (var index = 0; index < count; index++)
        {
            var body = _awake[index];
            if (body.Motion == BodyMotion.Kinematic ? body.SleepTime >= SleepSeconds && !Moves(body) : _awake[Find(index)].SleepTime >= SleepSeconds) _resting.Add(body);
        }
        foreach (var body in _resting)
        {
            body.SetMotion(Vector2.Zero, 0);
            Settle(body);
        }

        int Find(int index)
        {
            while (_islands[index] != index) index = _islands[index] = _islands[_islands[index]];
            return index;
        }

        void Link(PhysicsBody2D a, PhysicsBody2D b)
        {
            if (!a.IsAwake || !b.IsAwake) return;
            if (a.Motion == BodyMotion.Dynamic && b.Motion == BodyMotion.Dynamic) _islands[Find(a.AwakeIndex)] = Find(b.AwakeIndex);
            // What stands on something that moves does not rest.
            else if (a.Motion == BodyMotion.Kinematic && Moves(a)) b.SleepTime = 0;
            else if (b.Motion == BodyMotion.Kinematic && Moves(b)) a.SleepTime = 0;
        }

        static bool Moves(PhysicsBody2D body) => body.LinearVelocity != Vector2.Zero || body.AngularVelocity != 0;
    }

    /// <summary>Takes a body that would have passed through something back to where it met it.</summary>
    private void StopAtWalls(PhysicsBody2D body)
    {
        var delta = body.Center - body.Before.Apply(body.LocalCenter);
        var spin = Math2D.Wrap(body.Pose.Q.Then(body.Before.Q.Inverse).Angle);
        var first = 1f;
        foreach (var collider in body.ColliderList)
        {
            if (collider.IsTrigger) continue;
            foreach (var fixture in collider.Fixtures)
            {
                _found.Clear();
                _tree.Query(fixture.Hull.Bounds(body.Before).Union(fixture.Hull.Bounds(body.Pose)), _found);
                foreach (var other in _found)
                {
                    var wall = other.Body;
                    if (other.Collider.IsTrigger || !Meets(fixture, other) || wall.Motion == BodyMotion.Dynamic && !body.Continuous) continue;
                    var start = body.Before.In(wall.Pose);
                    var local = wall.Pose.Q.Unapply(delta);
                    var hull = other.Hull;
                    if (Distance2D.Closest(hull, fixture.Hull, start, out _, out _, out _) - hull.Radius - fixture.Hull.Radius < 2 * Math2D.Slop) continue;
                    if (other.Link is { TwoSided: false } && Math2D.Dot(hull.Normals[0], start.Apply(fixture.Hull.Centroid) - hull.Points[0]) < 0) continue;
                    if (other.Collider.OneWay && (Math2D.Dot(local, other.Collider.Up) >= 0
                        || other.AboveOneWay(fixture.Hull, body.Before, wall.Pose, out _, out _) < 0)) continue;
                    if (!Distance2D.Cast(hull, fixture.Hull, start, local, Math2D.Slop, out var fraction, out var normal, out var point, spin, body.LocalCenter)
                        || fraction >= first) continue;
                    // Coming to lie on it is for the solver. Only a middle that would end up inside or behind has to stop here.
                    var end = Distance2D.Turned(start, local, spin, body.LocalCenter, 1);
                    if (Math2D.Dot(end.Apply(fixture.Hull.Centroid) - point, normal) < 0.5f * fixture.Hull.InnerRadius) first = fraction;
                }
            }
        }
        if (first >= 1) return;
        var pose = Distance2D.Turned(body.Before, delta, spin, body.LocalCenter, first);
        body.Arrive(pose.Apply(body.LocalCenter), pose.Q);
    }
}
