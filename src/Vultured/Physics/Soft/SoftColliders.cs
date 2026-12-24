using System.Numerics;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics.Soft;

/// <summary>Particles that collide: positions, velocities, inverse masses (0 is held) and the positions the substep began with.</summary>
internal readonly record struct ParticleSet(Vector3[] X, Vector3[] V, float[] W, Vector3[] Prev, float CollisionRadius, float Friction, bool PushesBodies);

/// <summary>
/// The obstacles one soft object can touch during one step, gathered once per step and resolved every substep.
/// Spheres, boxes, capsules and planes are projected analytically in C#. Other PhysX geometry (convex hulls,
/// heightfields, triangle meshes) becomes one contact plane per nearby particle, found at the start of the step
/// with <c>PxGeometryQuery::computePenetration</c>, so the native call count is per step, not per substep.
/// </summary>
internal sealed unsafe class SoftColliders
{
    private PxOverlapHit[] _hits = new PxOverlapHit[256];
    private Collider[] _colliders = new Collider[16];
    private int _colliderCount;
    private ContactPlane[] _planes = new ContactPlane[256];
    private int _planeCount;

    /// <summary>Collects what <paramref name="body"/> may reach in a step of <paramref name="dt"/> seconds.</summary>
    public void Gather(SoftObject body, PhysicsWorld? physics, float? groundHeight, float dt) => Gather(Set(body), physics, groundHeight, dt);

    /// <param name="counts">Says which bodies count, called once per shape. With it, triggers and one-way platforms do not.</param>
    public void Gather(in ParticleSet body, PhysicsWorld? physics, float? groundHeight, float dt, Func<PhysicsBody?, bool>? counts = null)
    {
        _colliderCount = 0;
        _planeCount = 0;
        var x = body.X;
        var v = body.V;
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        var maxSpeedSquared = 0f;
        for (var i = 0; i < x.Length; i++)
        {
            min = Vector3.Min(min, x[i]);
            max = Vector3.Max(max, x[i]);
            maxSpeedSquared = MathF.Max(maxSpeedSquared, v[i].LengthSquared());
        }
        // Reach covers the particle radius, a step of travel at the fastest speed (doubled for gravity and
        // constraint pulls) and a small slack.
        var reach = body.CollisionRadius + 2 * MathF.Sqrt(maxSpeedSquared) * dt + 0.05f;
        min -= new Vector3(reach);
        max += new Vector3(reach);

        if (groundHeight is { } ground)
            Add(new Collider { Kind = ColliderKind.Plane, A = Vector3.UnitY, Radius = ground, Min = new(float.MinValue), Max = new(float.MaxValue) });

        if (physics is null) return;
        var scene = physics.Scene;
        var half = (max - min) * 0.5f;
        var center = (min + max) * 0.5f;
        var box = PxBoxGeometry_new(half.X, half.Y, half.Z);
        var identity = Quaternion.Identity;
        var pose = PxTransform_new_5((PxVec3*)&center, (PxQuat*)&identity);
        var filter = PxQueryFilterData_new_2(PxQueryFlags.Static | PxQueryFlags.Dynamic | PxQueryFlags.NoBlock);
        int hitCount;
        while (true)
        {
            fixed (PxOverlapHit* hits = _hits)
                hitCount = PxSceneQueryExt_overlapMultiple(scene, (PxGeometry*)&box, &pose, hits, (uint)_hits.Length, &filter, null);
            if (hitCount >= 0) break;
            Array.Resize(ref _hits, checked(_hits.Length * 2));
        }

        for (var h = 0; h < hitCount; h++)
        {
            var actor = _hits[h].actor;
            var shape = _hits[h].shape;
            var owner = physics.GetBody(actor);
            if (counts is not null && ((PxShape_getFlags(shape) & PxShapeFlags.TriggerShape) != 0 || !counts(owner) || physics.IsOneWay(shape))) continue;
            var dynamicBody = owner is { IsDynamic: true } && body.PushesBodies ? owner : null;
            var shapePose = PxShapeExt_getGlobalPose(shape, actor);
            var geometry = PxShape_getGeometry(shape);
            var bounds = PxShapeExt_getWorldBounds(shape, actor, 1.01f);
            var margin = new Vector3(body.CollisionRadius);
            var collider = new Collider
            {
                Position = shapePose.p,
                Rotation = shapePose.q,
                Min = (Vector3)bounds.minimum - margin,
                Max = (Vector3)bounds.maximum + margin,
                Body = dynamicBody,
            };
            if (owner is { IsDynamic: true })
            {
                collider.CenterOfMass = owner.CenterOfMass;
                collider.LinearVelocity = owner.LinearVelocity;
                collider.AngularVelocity = owner.AngularVelocity;
            }
            var axisX = Vector3.Transform(Vector3.UnitX, collider.Rotation);
            switch (PxGeometry_getType(geometry))
            {
                case PxGeometryType.Sphere:
                    collider.Kind = ColliderKind.Sphere;
                    collider.Radius = ((PxSphereGeometry*)geometry)->radius;
                    Add(collider);
                    break;
                case PxGeometryType.Box:
                    collider.Kind = ColliderKind.Box;
                    collider.A = ((PxBoxGeometry*)geometry)->halfExtents;
                    collider.Inverse = Quaternion.Conjugate(collider.Rotation);
                    Add(collider);
                    break;
                case PxGeometryType.Capsule:
                {
                    // PhysX capsules lie along the shape's local X axis.
                    var capsule = (PxCapsuleGeometry*)geometry;
                    collider.Kind = ColliderKind.Capsule;
                    collider.Radius = capsule->radius;
                    collider.A = collider.Position - axisX * capsule->halfHeight;
                    collider.B = collider.Position + axisX * capsule->halfHeight;
                    Add(collider);
                    break;
                }
                case PxGeometryType.Plane:
                    // PhysX planes face along their local +X axis through the shape's position.
                    collider.Kind = ColliderKind.Plane;
                    collider.A = axisX;
                    collider.Radius = Vector3.Dot(axisX, collider.Position);
                    collider.Min = new Vector3(float.MinValue);
                    collider.Max = new Vector3(float.MaxValue);
                    Add(collider);
                    break;
                case PxGeometryType.Convexmesh or PxGeometryType.Trianglemesh or PxGeometryType.Heightfield:
                    collider.Kind = ColliderKind.PlanesOnly;
                    var index = Add(collider);
                    AddContactPlanes(body, index, geometry, &shapePose, dt);
                    break;
            }
        }
    }

    /// <summary>Changes when a collider of the last <see cref="Gather(in ParticleSet, PhysicsWorld?, float?, float, Func{PhysicsBody?, bool}?)"/> moves, comes or goes.</summary>
    public int Signature
    {
        get
        {
            var hash = _colliderCount;
            for (var index = 0; index < _colliderCount; index++) hash = HashCode.Combine(hash, _colliders[index].Position, _colliders[index].Rotation);
            return hash;
        }
    }

    /// <summary>One contact plane per particle near the shape, from the penetration of a sphere inflated by a step of travel.</summary>
    private void AddContactPlanes(in ParticleSet body, int colliderIndex, PxGeometry* geometry, PxTransform* shapePose, float dt)
    {
        ref readonly var collider = ref _colliders[colliderIndex];
        var x = body.X;
        var v = body.V;
        var w = body.W;
        var radius = body.CollisionRadius;
        var identity = Quaternion.Identity;
        for (var i = 0; i < x.Length; i++)
        {
            if (w[i] == 0) continue;
            var p = x[i];
            var reach = radius + 2 * v[i].Length() * dt + 0.02f;
            if (p.X < collider.Min.X - reach || p.Y < collider.Min.Y - reach || p.Z < collider.Min.Z - reach
                || p.X > collider.Max.X + reach || p.Y > collider.Max.Y + reach || p.Z > collider.Max.Z + reach) continue;
            var sphere = PxSphereGeometry_new(reach);
            var spherePose = PxTransform_new_5((PxVec3*)&p, (PxQuat*)&identity);
            PxVec3 direction;
            float depth;
            if (!PxGeometryQuery_computePenetration(&direction, &depth, (PxGeometry*)&sphere, &spherePose, geometry, shapePose,
                    PxGeometryQueryFlags.SimdGuard)) continue;
            // The sphere must move `depth` along `direction` to clear the shape, so the surface lies at
            // (reach − depth) behind the centre along that direction.
            Vector3 normal = direction;
            var surface = p - normal * (reach - depth);
            if (_planeCount == _planes.Length) Array.Resize(ref _planes, _planes.Length * 2);
            _planes[_planeCount++] = new ContactPlane(i, normal, Vector3.Dot(normal, surface), colliderIndex);
        }
    }

    /// <summary>Pushes every free particle of <paramref name="body"/> out of the gathered colliders, with friction.</summary>
    public void Resolve(SoftObject body, float h) => Resolve(Set(body), h, null, null, 0);

    /// <param name="normals">Receives the normal under each particle that is no farther than <paramref name="skin"/> from a surface.</param>
    /// <param name="touched">Receives the collider there, for <see cref="Press"/>.</param>
    public void Resolve(in ParticleSet body, float h, Vector3[]? normals, int[]? touched, float skin)
    {
        if (normals is not null) Array.Clear(normals);
        if (_colliderCount == 0) return;
        var x = body.X;
        var prev = body.Prev;
        var w = body.W;
        var radius = body.CollisionRadius;
        var friction = body.Friction;
        var colliders = _colliders.AsSpan(0, _colliderCount);
        for (var i = 0; i < x.Length; i++)
        {
            if (w[i] == 0) continue;
            for (var c = 0; c < colliders.Length; c++)
            {
                ref var collider = ref colliders[c];
                var p = x[i];
                if (collider.Kind == ColliderKind.PlanesOnly
                    || p.X < collider.Min.X - skin || p.Y < collider.Min.Y - skin || p.Z < collider.Min.Z - skin
                    || p.X > collider.Max.X + skin || p.Y > collider.Max.Y + skin || p.Z > collider.Max.Z + skin) continue;
                if (!Contact(in collider, p, radius + skin, out var normal, out var depth)) continue;
                if (normals is not null) (normals[i], touched![i]) = (normal, c);
                if (depth > skin) Push(ref x[i], prev[i], w[i], normal, depth - skin, friction, ref collider, h);
            }
        }
        for (var k = 0; k < _planeCount; k++)
        {
            ref readonly var plane = ref _planes[k];
            var depth = plane.Offset + radius - Vector3.Dot(plane.Normal, x[plane.Particle]);
            if (normals is not null && depth > -skin) (normals[plane.Particle], touched![plane.Particle]) = (plane.Normal, plane.Collider);
            if (depth > 0)
                Push(ref x[plane.Particle], prev[plane.Particle], w[plane.Particle], plane.Normal, depth, friction, ref _colliders[plane.Collider], h);
        }
    }

    /// <summary>Gives each pushed dynamic body the opposite of the momentum its contacts gave the particles.</summary>
    /// <param name="wake">False lets a body sleep under a light load that lies on it.</param>
    public void ApplyReactions(bool wake = true)
    {
        for (var c = 0; c < _colliderCount; c++)
        {
            ref var collider = ref _colliders[c];
            if (collider.Body is not { IsDestroyed: false } target) continue;
            if (!wake)
            {
                ((ICableBody)target).Lean(collider.Impulse, collider.AngularImpulse);
                continue;
            }
            if (collider.Impulse != Vector3.Zero) target.ApplyImpulse(collider.Impulse);
            if (collider.AngularImpulse != Vector3.Zero) target.ApplyAngularImpulse(collider.AngularImpulse);
        }
    }

    /// <summary>Adds an impulse on a collider <see cref="Resolve(in ParticleSet, float, Vector3[], int[], float)"/> reported.</summary>
    public void Press(int touched, Vector3 impulse, Vector3 point)
    {
        if (touched < 0 || touched >= _colliderCount) return;
        ref var collider = ref _colliders[touched];
        collider.Impulse += impulse;
        collider.AngularImpulse += Vector3.Cross(point - collider.CenterOfMass, impulse);
    }

    private static ParticleSet Set(SoftObject body) => new(body.X, body.V, body.W, body.Prev, body.CollisionRadius, body.Friction, body.PushesBodies);

    private static bool Contact(in Collider collider, Vector3 p, float radius, out Vector3 normal, out float depth)
    {
        normal = default;
        depth = 0;
        switch (collider.Kind)
        {
            case ColliderKind.Plane:
                depth = collider.Radius + radius - Vector3.Dot(collider.A, p);
                normal = collider.A;
                return depth > 0;
            case ColliderKind.Sphere:
                return SphereContact(collider.Position, collider.Radius + radius, p, out normal, out depth);
            case ColliderKind.Capsule:
            {
                var axis = collider.B - collider.A;
                var t = Math.Clamp(Vector3.Dot(p - collider.A, axis) / MathF.Max(axis.LengthSquared(), 1e-12f), 0f, 1f);
                return SphereContact(collider.A + axis * t, collider.Radius + radius, p, out normal, out depth);
            }
            case ColliderKind.Box:
            {
                var local = Vector3.Transform(p - collider.Position, collider.Inverse);
                var half = collider.A;
                var outside = Vector3.Abs(local) - half;
                if (outside.X > 0 || outside.Y > 0 || outside.Z > 0)
                {
                    var closest = Vector3.Clamp(local, -half, half);
                    var offset = local - closest;
                    var distanceSquared = offset.LengthSquared();
                    if (distanceSquared >= radius * radius) return false;
                    var distance = MathF.Sqrt(distanceSquared);
                    normal = Vector3.Transform(offset / distance, collider.Rotation);
                    depth = radius - distance;
                    return true;
                }
                // Inside: leave through the nearest face.
                Vector3 localNormal;
                float inside;
                if (outside.X >= outside.Y && outside.X >= outside.Z) (localNormal, inside) = (new Vector3(MathF.Sign(local.X) is 0 ? 1 : MathF.Sign(local.X), 0, 0), outside.X);
                else if (outside.Y >= outside.Z) (localNormal, inside) = (new Vector3(0, MathF.Sign(local.Y) is 0 ? 1 : MathF.Sign(local.Y), 0), outside.Y);
                else (localNormal, inside) = (new Vector3(0, 0, MathF.Sign(local.Z) is 0 ? 1 : MathF.Sign(local.Z)), outside.Z);
                normal = Vector3.Transform(localNormal, collider.Rotation);
                depth = radius - inside;
                return true;
            }
            default:
                return false;
        }
    }

    private static bool SphereContact(Vector3 center, float reach, Vector3 p, out Vector3 normal, out float depth)
    {
        var offset = p - center;
        var distanceSquared = offset.LengthSquared();
        if (distanceSquared >= reach * reach)
        {
            normal = default;
            depth = 0;
            return false;
        }
        var distance = MathF.Sqrt(distanceSquared);
        normal = distance > 1e-9f ? offset / distance : Vector3.UnitY;
        depth = reach - distance;
        return true;
    }

    /// <summary>
    /// Moves the particle out along the normal, then removes tangential motion relative to the surface: all of it
    /// while it is within the friction cone (static), else the friction-limited part (kinetic). The body, if
    /// dynamic, takes the opposite of the particle's momentum change.
    /// </summary>
    private static void Push(ref Vector3 x, Vector3 prev, float w, Vector3 normal, float depth, float friction,
        ref Collider collider, float h)
    {
        var before = x;
        x += normal * depth;
        var travel = x - prev;
        travel -= (collider.LinearVelocity + Vector3.Cross(collider.AngularVelocity, x - collider.CenterOfMass)) * h;
        var tangential = travel - normal * Vector3.Dot(travel, normal);
        var slide = tangential.Length();
        if (slide > 1e-12f)
            x -= tangential * MathF.Min(1f, friction * depth / slide);
        if (collider.Body is null) return;
        var impulse = (before - x) / (w * h);
        collider.Impulse += impulse;
        collider.AngularImpulse += Vector3.Cross(x - collider.CenterOfMass, impulse);
    }

    private int Add(in Collider collider)
    {
        if (_colliderCount == _colliders.Length) Array.Resize(ref _colliders, _colliders.Length * 2);
        _colliders[_colliderCount] = collider;
        return _colliderCount++;
    }

    private enum ColliderKind { Plane, Sphere, Capsule, Box, PlanesOnly }

    /// <summary>
    /// A shape in world space. Plane: normal A, offset Radius. Sphere: Position, Radius. Capsule: segment A to B,
    /// Radius. Box: Position, Rotation, half extents A. Min and Max bound it, grown by the particle radius.
    /// </summary>
    private struct Collider
    {
        public ColliderKind Kind;
        public Vector3 Position;
        public Quaternion Rotation;
        public Quaternion Inverse;
        public Vector3 A;
        public Vector3 B;
        public float Radius;
        public Vector3 Min;
        public Vector3 Max;
        /// <summary>Set only for dynamic bodies this object pushes.</summary>
        public PhysicsBody? Body;
        public Vector3 CenterOfMass;
        public Vector3 LinearVelocity;
        public Vector3 AngularVelocity;
        public Vector3 Impulse;
        public Vector3 AngularImpulse;
    }

    /// <summary>Particle must stay where Normal · x ≥ Offset + radius.</summary>
    private readonly record struct ContactPlane(int Particle, Vector3 Normal, float Offset, int Collider);
}
