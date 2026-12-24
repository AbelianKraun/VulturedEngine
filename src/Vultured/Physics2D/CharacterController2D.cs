using System.Numerics;
using Vultured.Physics;

namespace Vultured.Physics2D;

/// <summary>
/// An upright capsule that a script or the keyboard moves: it slides along walls, walks slopes and steps, rides on moving
/// ground and pushes bodies, but nothing knocks it over. Create one with <see cref="PhysicsWorld2D.CreateCharacter"/> or a
/// Character 2D component. It moves in the fixed step, after the bodies.
/// </summary>
public sealed class CharacterController2D
{
    /// <summary>The gap it keeps to everything, so that sliding along a surface never catches on it.</summary>
    private const float Skin = 0.01f;
    /// <summary>It slips off an edge that carries it closer to its side than this.</summary>
    private const float LedgeHold = 0.5f;

    private readonly PhysicsWorld2D _world;
    private readonly CharacterJumpWindow _jump = new();
    private Hull2D _hull = null!;
    private Vector2 _feet, _before;
    private float _speed, _vertical, _walkable;
    private Collider2D? _ground, _passing;

    private readonly record struct Hit(Fixture2D Fixture, Vector2 Normal, Vector2 Point, float Fraction);

    internal CharacterController2D(PhysicsWorld2D world, Character2DSettings settings, Vector2 feet)
    {
        _world = world;
        Settings = settings;
        Body = world.Create(new(world, BodyMotion.Kinematic, feet, 0) { ReportsStatic = true });
        (_feet, _before) = (feet, feet);
        Apply(settings);
    }

    /// <summary>The kinematic body the others meet. It follows the character; moving it does not move the character.</summary>
    public PhysicsBody2D Body { get; }

    public Character2DSettings Settings { get; private set; }

    /// <summary>The middle of its lower end. Assigning it teleports.</summary>
    public Vector2 Position
    {
        get => _feet;
        set
        {
            Body.SetPose(value, 0);
            (_feet, _before, _ground, _passing) = (value, value, null, null);
            IsGrounded = false;
            _jump.Reset();
        }
    }

    /// <summary>Metres per second along the ground or to the right, and up. Assign it to throw the character.</summary>
    public Vector2 Velocity
    {
        get => new(_speed, _vertical);
        set
        {
            if (!Math2D.IsFinite(value)) throw new ArgumentException("The velocity must be finite.");
            (_speed, _vertical) = (value.X, value.Y);
            if (value.Y > 0) Leave();
        }
    }

    public bool IsGrounded { get; private set; }
    /// <summary>The normal of the ground it stands on, or up.</summary>
    public Vector2 GroundNormal { get; private set; } = Vector2.UnitY;
    /// <summary>What it stands on, or null in the air.</summary>
    public Collider2D? Ground => IsGrounded && _ground is { IsDestroyed: false } ? _ground : null;
    /// <summary>The speed the character is after, in m/s; right is positive.</summary>
    public float DesiredSpeed { get; private set; }

    public Node? Node => Body.Tag as Node;

    /// <summary>Changes its size, speeds and options while it runs.</summary>
    public void Configure(Character2DSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        Apply(settings);
    }

    private void Apply(Character2DSettings settings)
    {
        Settings = settings;
        _walkable = MathF.Cos(float.DegreesToRadians(settings.SlopeLimit)) - 1e-3f;
        (Body.Layer, Body.CollidesWith) = (settings.Layer, settings.CollidesWith);
        var shape = new Shape2D.Capsule(settings.Radius, settings.Height);
        if (Body.Colliders.Count > 0 && Body.Colliders[0].Shape == shape) return;
        foreach (var collider in Body.Colliders.ToArray()) collider.Destroy();
        _hull = Body.AddCollider(shape, new(0, settings.Height / 2)).Fixtures[0].Hull;
    }

    /// <summary>Walks at <paramref name="speed"/> m/s, right when positive, until the next call.</summary>
    public void Move(float speed)
    {
        if (!float.IsFinite(speed)) throw new ArgumentException("The speed must be finite.");
        DesiredSpeed = speed;
    }

    /// <summary>
    /// Jumps in the next step. In the air the wish lasts for <see cref="Character2DSettings.JumpBuffer"/>, and just after an
    /// edge it still works for <see cref="Character2DSettings.CoyoteTime"/>.
    /// </summary>
    public void Jump() => _jump.Request(Settings.JumpBuffer);

    /// <summary>Lets go of the one-way platform it stands on. Without one it does nothing.</summary>
    /// <returns>Whether it falls through.</returns>
    public bool DropThrough()
    {
        if (Ground is not { OneWay: true } platform) return false;
        _passing = platform;
        Leave();
        return true;
    }

    public void Destroy() => _world.Destroy(this);

    /// <summary>The feet between the last two steps, for drawing.</summary>
    public Vector2 GetInterpolatedPosition(float alpha) => Vector2.Lerp(_before, _feet, alpha);

    private void Leave()
    {
        (IsGrounded, _ground, GroundNormal) = (false, null, Vector2.UnitY);
    }

    internal void Step(float seconds)
    {
        _before = _feet;
        var carried = Vector2.Zero;
        if (Ground is { Body: { Motion: not BodyMotion.Static } ground })
        {
            carried = ground.Pose.Apply(ground.Before.Unapply(_feet)) - _feet;
            if (carried != Vector2.Zero) _feet += carried * (Sweep(carried, out var stop, ground) ? stop.Fraction : 1);
        }
        Part();
        if (_passing is { } passing && (passing.IsDestroyed || !Meets(passing))) _passing = null;

        if (_jump.TryConsume(IsGrounded))
        {
            // It keeps the speed of what it jumps from.
            _speed += carried.X / seconds;
            _vertical = Settings.JumpSpeed + MathF.Max(0, carried.Y / seconds);
            Leave();
        }
        var most = (IsGrounded ? Settings.Acceleration : Settings.AirAcceleration) * seconds;
        _speed += Math.Clamp(DesiredSpeed - _speed, -most, most);
        var wasGrounded = IsGrounded;
        if (IsGrounded)
        {
            _vertical = 0;
            Walk(seconds);
        }
        else
        {
            _vertical = MathF.Max(_vertical + _world.Gravity.Y * Settings.GravityScale * seconds, -Settings.MaxFallSpeed);
            Fly(seconds);
        }
        FindGround(wasGrounded, carried / seconds);
        Lean(seconds);
        _jump.Advance(seconds, IsGrounded ? Settings.CoyoteTime : null);
        Body.SetKinematicTarget(_feet, 0);
    }

    private void Walk(float seconds)
    {
        var way = Math2D.Right(GroundNormal) * (_speed * seconds);
        for (var turn = 0; turn < 4 && way.LengthSquared() > 1e-12f; turn++)
        {
            if (!Sweep(way, out var hit))
            {
                _feet += way;
                return;
            }
            _feet += way * hit.Fraction;
            way *= 1 - hit.Fraction;
            // An edge no higher than the feet, where two tiles meet, or one the middle has passed, at the top of a slope that
            // goes down, is no step: the round end rolls over it.
            if (Carries(hit, out var ground) && (hit.Normal == ground || hit.Point.Y <= _feet.Y || hit.Normal.X * way.X >= 0))
            {
                way = Math2D.Right(hit.Normal) * (MathF.Sign(way.X) * way.Length());
                continue;
            }
            if (StepUp(way.X, hit)) return;
            if (!Push(hit, seconds)) _speed = 0;
            return;
        }
    }

    private void Fly(float seconds)
    {
        var way = new Vector2(_speed, _vertical) * seconds;
        for (var turn = 0; turn < 4 && way.LengthSquared() > 1e-12f; turn++)
        {
            if (!Sweep(way, out var hit))
            {
                _feet += way;
                return;
            }
            _feet += way * hit.Fraction;
            way *= 1 - hit.Fraction;
            if (_vertical <= 0 && Carries(hit, out var ground))
            {
                _vertical = 0;
                way = Math2D.Right(ground) * way.X;
                continue;
            }
            if (hit.Normal.Y < -0.1f && _vertical > 0) _vertical = 0;
            // Walking into a slope that is too steep is walking into a wall: it never lifts.
            if (way.X * hit.Normal.X < 0 && hit.Normal.Y > -0.1f)
            {
                if (!Push(hit, seconds)) _speed = 0;
                way.X = 0;
            }
            way -= hit.Normal * MathF.Min(0, Math2D.Dot(way, hit.Normal));
        }
    }

    /// <summary>Whether the surface it met is ground, and that ground's normal. At an edge the flat side of it counts.</summary>
    private bool Carries(in Hit hit, out Vector2 ground)
    {
        ground = hit.Normal;
        var hull = hit.Fixture.Hull;
        if (hull.Points.Length > 1 && hit.Normal.Y >= LedgeHold)
        {
            var pose = hit.Fixture.Body.Pose;
            var face = hull.Facing(pose.Q.Unapply(Vector2.UnitY));
            var normal = pose.Q.Apply(hull.Normals[face]);
            if (normal.Y >= _walkable && MathF.Abs(Math2D.Dot(normal, hit.Point - pose.Apply(hull.Points[face])) - hull.Radius) < 1e-3f)
            {
                ground = normal;
                return true;
            }
        }
        return hit.Normal.Y >= _walkable;
    }

    /// <summary>Climbs a low edge: up, on and down again. It stays where it was unless that ends on ground.</summary>
    private bool StepUp(float distance, in Hit wall)
    {
        if (Settings.StepOffset <= 0 || wall.Point.Y - _feet.Y > Settings.StepOffset + Skin) return false;
        var start = _feet;
        var rise = new Vector2(0, Settings.StepOffset + Skin);
        _feet += rise * (Sweep(rise, out var ceiling) ? ceiling.Fraction : 1);
        var lifted = _feet.Y - start.Y;
        // Far enough over the edge to stand on it.
        var on = new Vector2(MathF.CopySign(MathF.Max(MathF.Abs(distance), 0.15f * (Settings.Radius + 2 * Skin)), distance), 0);
        _feet += on * (Sweep(on, out var next) ? next.Fraction : 1);
        var fall = new Vector2(0, -lifted);
        if (lifted > 1e-4f && Sweep(fall, out var floor) && Carries(floor, out _) && floor.Point.Y - start.Y <= Settings.StepOffset + Skin
            && _feet.Y + fall.Y * floor.Fraction > start.Y + 1e-4f)
        {
            _feet += fall * floor.Fraction;
            return true;
        }
        _feet = start;
        return false;
    }

    /// <summary>Pushes a body towards the walking speed. False when what it met does not give way.</summary>
    private bool Push(in Hit hit, float seconds)
    {
        var body = hit.Fixture.Body;
        if (body.Motion != BodyMotion.Dynamic || Settings.PushForce <= 0) return false;
        var way = -hit.Normal;
        var missing = DesiredSpeed * way.X - Math2D.Dot(body.LinearVelocity, way);
        if (missing > 0) body.ApplyImpulse(way * MathF.Min(missing * body.Mass, Settings.PushForce * seconds));
        return true;
    }

    private void FindGround(bool wasGrounded, Vector2 groundSpeed)
    {
        if (_vertical > 0)
        {
            Leave();
            return;
        }
        var reach = 2 * Skin + (wasGrounded ? Settings.GroundSnap : 0);
        var down = new Vector2(0, -reach);
        if (Sweep(down, out var hit))
        {
            var found = hit;
            // At the foot of a wall that leans, the wall is met first and the floor just after it.
            if (Carries(hit, out var normal) || Sweep(down, out found, onlyGround: true) && (found.Fraction - hit.Fraction) * reach < Skin
                && Carries(found, out normal))
            {
                _feet.Y -= reach * hit.Fraction;
                (IsGrounded, _ground, GroundNormal, _vertical) = (true, found.Fixture.Collider, normal, 0);
                return;
            }
        }
        if (wasGrounded) _speed += groundSpeed.X;
        Leave();
    }

    /// <summary>Weighs on the body it stands on.</summary>
    private void Lean(float seconds)
    {
        if (Ground is not { Body: { Motion: BodyMotion.Dynamic } body } || Settings.Mass <= 0) return;
        var weight = MathF.Min(0, _world.Gravity.Y * Settings.GravityScale) * Settings.Mass * seconds;
        body.ApplyImpulseAt(new(0, weight), _feet);
    }

    /// <summary>Gets out of what moved into it.</summary>
    private void Part()
    {
        for (var turn = 0; turn < 4; turn++)
        {
            var pose = new Pose2(_feet, Rot2.Identity);
            var push = Vector2.Zero;
            var deepest = 0f;
            foreach (var fixture in _world.Near(_hull.Bounds(pose)))
            {
                if (!Stops(fixture) || fixture.Collider.OneWay) continue;
                var frame = fixture.Body.Pose;
                var manifold = Collide2D.Hulls(fixture.Hull, _hull, pose.In(frame), 0);
                if (manifold.Count == 0 || manifold.Separation >= deepest) continue;
                deepest = manifold.Separation;
                push = frame.Q.Apply(manifold.Normal) * (Skin - manifold.Separation);
            }
            if (deepest == 0) return;
            _feet += push;
        }
    }

    private bool Stops(Fixture2D fixture) =>
        fixture.Body != Body && !fixture.Collider.IsTrigger && _world.Meets(Body.Layer, Body.CollidesWith, fixture.Body);

    /// <summary>Whether the character is still within the platform it falls through.</summary>
    private bool Meets(Collider2D platform)
    {
        var box = _hull.Bounds(new(_feet, Rot2.Identity)).Grown(2 * Skin);
        foreach (var fixture in platform.Fixtures)
            if (box.Overlaps(fixture.Hull.Bounds(platform.Body.Pose))) return true;
        return false;
    }

    private bool Sweep(Vector2 way, out Hit first, PhysicsBody2D? except = null, bool onlyGround = false)
    {
        first = default;
        var pose = new Pose2(_feet, Rot2.Identity);
        var nearest = 1f;
        var length = way.Length();
        foreach (var fixture in _world.Near(_hull.Bounds(pose).Swept(way).Grown(Skin)))
        {
            if (!Stops(fixture) || fixture.Body == except) continue;
            var frame = fixture.Body.Pose;
            if (fixture.Collider.OneWay && (fixture.Collider == _passing || Math2D.Dot(way, frame.Q.Apply(fixture.Collider.Up)) >= 0
                || fixture.AboveOneWay(_hull, pose, frame, out _, out _) < -Math2D.Slop)) continue;
            if (!Distance2D.Cast(fixture.Hull, _hull, pose.In(frame), frame.Q.Unapply(way), Skin, out var fraction, out var normal, out var point)
                || fraction >= nearest) continue;
            normal = frame.Q.Apply(normal);
            // Rounding makes a path along a surface point into it a little.
            if (Math2D.Dot(way, normal) > -1e-4f * length) continue;
            var hit = new Hit(fixture, normal, frame.Apply(point), fraction);
            if (onlyGround && !Carries(hit, out _)) continue;
            (nearest, first) = (fraction, hit);
        }
        return nearest < 1;
    }
}
