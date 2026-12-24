using System.Numerics;
using Vultured.Physics;

namespace Vultured.Physics2D;

public sealed partial class PhysicsBody2D : ICableBody
{
    bool ICableBody.IsGone => IsDestroyed;
    bool ICableBody.IsPulled => _motion == BodyMotion.Dynamic;
    bool ICableBody.IsSleeping => !IsAwake;
    Vector3 ICableBody.CenterOfMass => new(Center, 0);
    Vector3 ICableBody.LinearVelocity => new(_velocity, 0);
    Vector3 ICableBody.AngularVelocity => new(0, 0, _spin);

    (Vector3 Linear, Vector3 Angular) ICableBody.Drift(float seconds) =>
        (new((World.Gravity * GravityScale + Force * InverseMass) * seconds, 0), new(0, 0, Torque * InverseInertia * seconds));

    (Vector3 Linear, Vector3 Angular) ICableBody.VelocityChange(Vector3 impulse, Vector3 angularImpulse) =>
        (new(impulse.X * InverseMass, impulse.Y * InverseMass, 0), new(0, 0, angularImpulse.Z * InverseInertia));

    Vector3 ICableBody.Follow(Node node, Vector3 point) => Placement2D.TryRead(node, out var place)
        ? new(Pose.Apply(place.Pose.Unapply(new(point.X, point.Y))), point.Z) : point;

    void ICableBody.Pull(Vector3 impulse, Vector3 angularImpulse) =>
        SetMotion(_velocity + new Vector2(impulse.X, impulse.Y) * InverseMass, _spin + angularImpulse.Z * InverseInertia);
}

/// <summary>A cable among the bodies of the 2D physics world.</summary>
internal sealed class CableColliders2D(Func<PhysicsWorld2D> world) : ICableContacts
{
    private struct Entry
    {
        public Fixture2D Fixture;
        public Aabb2 Bounds;
        public Vector2 Impulse;
        public float Turn;
    }

    private Entry[] _entries = new Entry[8];
    private int _count;

    public void Gather(CableChain chain, float seconds)
    {
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        var fastest = 0f;
        for (var joint = 0; joint < chain.Joints; joint++)
        {
            var at = new Vector2(chain.X[joint].X, chain.X[joint].Y);
            (min, max) = (Vector2.Min(min, at), Vector2.Max(max, at));
            fastest = MathF.Max(fastest, chain.V[joint].Length());
        }
        _count = 0;
        foreach (var fixture in world().Near(new Aabb2(min, max).Grown(chain.Radius + 2 * fastest * seconds + 0.05f)))
        {
            var body = fixture.Body;
            if (fixture.Collider.IsTrigger || fixture.Collider.OneWay || (chain.LayerMask & PhysicsLayers.Bit(body.Layer)) == 0 || chain.Holders.Contains(body)) continue;
            if (_count == _entries.Length) Array.Resize(ref _entries, 2 * _count);
            _entries[_count++] = new() { Fixture = fixture, Bounds = fixture.Hull.Bounds(body.Pose).Grown(chain.Radius + CableChain.Skin) };
        }
    }

    public int Signature
    {
        get
        {
            var hash = _count;
            for (var index = 0; index < _count; index++) hash = HashCode.Combine(hash, _entries[index].Fixture, _entries[index].Fixture.Body.Pose);
            return hash;
        }
    }

    public void Resolve(CableChain chain, float h)
    {
        Array.Clear(chain.Normals);
        for (var index = 0; index < _count; index++)
        {
            ref var entry = ref _entries[index];
            var body = entry.Fixture.Body;
            for (var joint = 0; joint < chain.Joints; joint++)
            {
                if (chain.W[joint] == 0) continue;
                ref var at = ref chain.X[joint];
                var point = new Vector2(at.X, at.Y);
                if (point.X < entry.Bounds.Min.X || point.Y < entry.Bounds.Min.Y || point.X > entry.Bounds.Max.X || point.Y > entry.Bounds.Max.Y) continue;
                var gap = Distance(entry.Fixture.Hull, body.Pose.Unapply(point), out var normal) - chain.Radius;
                if (gap >= CableChain.Skin) continue;
                normal = body.Pose.Q.Apply(normal);
                (chain.Normals[joint], chain.Touched[joint]) = (new(normal, 0), index);
                if (gap >= 0) continue;
                var pushed = point - normal * gap;
                var before = new Vector2(chain.Previous[joint].X, chain.Previous[joint].Y);
                var slide = pushed - before - body.VelocityAt(pushed) * h;
                slide -= normal * Math2D.Dot(slide, normal);
                var length = slide.Length();
                if (length > 1e-9f) pushed -= slide * MathF.Min(1, chain.Friction * -gap / length);
                var impulse = (point - pushed) / (chain.W[joint] * h);
                entry.Impulse += impulse;
                entry.Turn += Math2D.Cross(pushed - body.CenterOfMass, impulse);
                at = new(pushed, at.Z);
            }
        }
    }

    public void End(CableChain chain)
    {
        for (var joint = 0; joint < chain.Joints; joint++)
        {
            if (chain.Pressed[joint] == Vector3.Zero || chain.Touched[joint] is not (>= 0 and var index)) continue;
            ref var entry = ref _entries[index];
            var impulse = new Vector2(chain.Pressed[joint].X, chain.Pressed[joint].Y);
            entry.Impulse += impulse;
            entry.Turn += Math2D.Cross(new Vector2(chain.X[joint].X, chain.X[joint].Y) - entry.Fixture.Body.CenterOfMass, impulse);
        }
        for (var index = 0; index < _count; index++)
            ((ICableBody)_entries[index].Fixture.Body).Lean(new(_entries[index].Impulse, 0), new(0, 0, _entries[index].Turn));
    }

    /// <summary>From a point to the outline in its space, negative inside.</summary>
    private static float Distance(Hull2D hull, Vector2 point, out Vector2 normal)
    {
        var points = hull.Points;
        if (points.Length > 2)
        {
            var (inside, face) = (float.NegativeInfinity, 0);
            for (var index = 0; index < points.Length; index++)
                if (Math2D.Dot(hull.Normals[index], point - points[index]) is var along && along > inside) (inside, face) = (along, index);
            if (inside <= 0)
            {
                normal = hull.Normals[face];
                return inside - hull.Radius;
            }
        }
        var closest = points[0];
        for (var index = 0; points.Length > 1 && index < points.Length; index++)
            if (Hull2D.ClosestOnSegment(points[index], points[hull.Next(index)], point) is var near
                && Vector2.DistanceSquared(near, point) < Vector2.DistanceSquared(closest, point)) closest = near;
        var distance = Vector2.Distance(point, closest);
        normal = distance > 1e-6f ? (point - closest) / distance : Vector2.UnitY;
        return distance - hull.Radius;
    }
}
