using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

/// <summary>What a physics query may hit. The default accepts every layer, ignores triggers and ignores nothing.</summary>
public sealed record QueryFilter
{
    public static QueryFilter Default { get; } = new();

    /// <summary>Bit <c>n</c> accepts bodies on layer <c>n</c>; see <see cref="PhysicsLayers"/>.</summary>
    public uint LayerMask { get; init; } = PhysicsLayers.All;

    /// <summary>Also report bodies marked with <see cref="PhysicsBody.IsTrigger"/>.</summary>
    public bool IncludeTriggers { get; init; }

    /// <summary>One body the query pretends is not there, typically the caster's own.</summary>
    public PhysicsBody? Ignore { get; init; }
}

public sealed unsafe partial class PhysicsWorld
{
    private const int InitialHitBuffer = 64;
    private const int MaxHitBuffer = 16384;
    private readonly CollisionMatrix _collisionMatrix = new();

    public bool CanLayersCollide(int first, int second) => _collisionMatrix.Allows(first, second);

    /// <summary>Changes the simulation filter for a layer pair. Query masks are independent.</summary>
    public void SetLayerCollision(int first, int second, bool enabled)
    {
        ThrowIfDisposed();
        if (_collisionMatrix.Allows(first, second) == enabled) return;
        _collisionMatrix.Set(first, second, enabled);
        foreach (var body in _bodies)
            if (body.Layer == first || body.Layer == second || body.Colliders.Any(collider => collider.Layer is { } own && (own == first || own == second)))
                UpdateLayerFilters(body, body.Layer);
    }

    internal void SetCollisionMatrix(CollisionMatrix matrix)
    {
        for (var first = 0; first < PhysicsLayers.Count; first++)
            for (var second = first; second < PhysicsLayers.Count; second++)
                SetLayerCollision(first, second, matrix.Allows(first, second));
    }

    // ---- Layers and triggers ---------------------------------------------------------------------------------

    /// <summary>Puts every collider of the body without a layer of its own on <paramref name="layer"/> (0 to 31). Stored as the shape's query filter word.</summary>
    internal void SetLayer(PhysicsBody body, int layer)
    {
        ThrowIfDisposed();
        UpdateLayerFilters(body, layer);
    }

    private void UpdateLayerFilters(PhysicsBody body, int layer)
    {
        var data = new PxFilterData { word0 = PhysicsLayers.Bit(layer) };
        foreach (var collider in body.Colliders) collider.WriteLayer(layer);
        // A heightfield has a shape and no collider.
        if (body.Colliders.Count == 0)
            foreach (var shape in ShapesOf(body))
            {
                PxShape_setQueryFilterData_mut(shape, &data);
                WriteSimulationLayer(shape, layer);
            }
        ResetFiltering(body);
    }

    internal void ResetFiltering(PhysicsBody body) => PxScene_resetFiltering_mut(_scene, (PxActor*)body.Actor);

    internal void WriteSimulationLayer(PxShape* shape, int layer)
    {
        var data = PxShape_getSimulationFilterData(shape);
        data.word2 = _collisionMatrix.MaskFor(layer);
        data.word3 = PhysicsLayers.Bit(layer);
        PxShape_setSimulationFilterData_mut(shape, &data);
    }

    /// <summary>A trigger takes part in queries (when asked for) but does not collide.</summary>
    internal void SetTrigger(PhysicsBody body, bool trigger)
    {
        ThrowIfDisposed();
        if (body.IsDestroyed) throw new ObjectDisposedException(nameof(PhysicsBody));
        if (trigger && (body.Colliders.Count == 0 || body.Colliders.Any(c => c.Shape is ColliderShape.TriangleMesh)))
            throw new InvalidOperationException("Heightfields and triangle meshes cannot be triggers.");
        foreach (var collider in body.Colliders) collider.IsTrigger = trigger;
    }

    internal bool IsTrigger(PhysicsBody body)
    {
        ThrowIfDisposed();
        var shapes = ShapesOf(body);
        return shapes.Length > 0 && IsTriggerShape(shapes[0]);
    }

    // ---- Rays --------------------------------------------------------------------------------------------------

    /// <summary>Closest body along the ray within <paramref name="maxDistance"/> meters that passes <paramref name="filter"/>.</summary>
    public bool Raycast(Ray ray, float maxDistance, out RaycastHit hit, QueryFilter? filter = null) =>
        Raycast(ray.Origin, ray.Direction, maxDistance, out hit, filter);

    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out RaycastHit hit, QueryFilter? filter)
    {
        ThrowIfDisposed();
        hit = default;
        if (direction.LengthSquared() < 1e-12f) return false;
        PxVec3 from = origin;
        PxVec3 unit = Vector3.Normalize(direction);
        using var scope = new FilterScope(this, filter, PxQueryHitType.Block);
        var raw = default(PxRaycastHit);
        var data = scope.Data;
        if (!PxSceneQueryExt_raycastSingle(_scene, &from, &unit, maxDistance, PxHitFlags.Default, &raw, &data, scope.Native, null))
            return false;
        if (!_byActor.TryGetValue((nint)raw.actor, out var body)) return false;
        hit = MakeRayHit(body, raw);
        return true;
    }

    private RaycastHit MakeRayHit(PhysicsBody body, in PxRaycastHit raw) =>
        new(body, raw.position, raw.normal, raw.distance) { Collider = ColliderOf(raw.shape), Surface = SurfaceOf(body, (nint)raw.shape, raw.position) };

    /// <summary>Whether anything passing the filter lies along the ray; cheaper than <see cref="Raycast(Ray, float, out RaycastHit, QueryFilter?)"/> because it stops at the first.</summary>
    public bool RaycastAny(Ray ray, float maxDistance, QueryFilter? filter = null)
    {
        ThrowIfDisposed();
        if (ray.Direction.LengthSquared() < 1e-12f) return false;
        PxVec3 from = ray.Origin;
        PxVec3 unit = Vector3.Normalize(ray.Direction);
        using var scope = new FilterScope(this, filter, PxQueryHitType.Block);
        var raw = default(PxQueryHit);
        var data = scope.Data;
        data.flags |= PxQueryFlags.AnyHit;
        return PxSceneQueryExt_raycastAny(_scene, &from, &unit, maxDistance, &raw, &data, scope.Native, null);
    }

    /// <summary>Every body along the ray, nearest first, written to <paramref name="results"/> (cleared first). A body with several colliders may appear once per collider hit. Returns the count.</summary>
    public int RaycastAll(Ray ray, float maxDistance, List<RaycastHit> results, QueryFilter? filter = null)
    {
        ThrowIfDisposed();
        results.Clear();
        if (ray.Direction.LengthSquared() < 1e-12f) return 0;
        PxVec3 from = ray.Origin;
        PxVec3 unit = Vector3.Normalize(ray.Direction);
        using var scope = new FilterScope(this, filter, PxQueryHitType.Touch);
        var data = scope.Data;
        for (var size = InitialHitBuffer; size <= MaxHitBuffer; size *= 4)
        {
            var buffer = new PxRaycastHit[size];
            int count;
            bool blocking;
            fixed (PxRaycastHit* hits = buffer)
                count = PxSceneQueryExt_raycastMultiple(_scene, &from, &unit, maxDistance, PxHitFlags.Default, hits, (uint)size, &blocking, &data, scope.Native, null);
            if (count < 0) continue; // The buffer overflowed; try a bigger one.
            for (var i = 0; i < count; i++)
                if (_byActor.TryGetValue((nint)buffer[i].actor, out var body))
                    results.Add(MakeRayHit(body, buffer[i]));
            SortByDistance(results);
            return results.Count;
        }
        return 0;
    }

    // ---- Sweeps ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Moves a sphere along <paramref name="direction"/> and reports the first body it touches. <see cref="RaycastHit.Distance"/>
    /// is how far the sphere's centre travelled, <see cref="RaycastHit.Point"/> the contact point. A sphere already
    /// overlapping a body reports distance zero.
    /// </summary>
    public bool SphereCast(Vector3 center, float radius, Vector3 direction, float maxDistance, out RaycastHit hit, QueryFilter? filter = null)
    {
        var geometry = PxSphereGeometry_new(radius);
        var pose = MakePose(center, null);
        return Sweep((PxGeometry*)&geometry, pose, direction, maxDistance, out hit, filter);
    }

    public int SphereCastAll(Vector3 center, float radius, Vector3 direction, float maxDistance, List<RaycastHit> results, QueryFilter? filter = null)
    {
        var geometry = PxSphereGeometry_new(radius);
        var pose = MakePose(center, null);
        return SweepAll((PxGeometry*)&geometry, pose, direction, maxDistance, results, filter);
    }

    /// <summary>Sweeps a capsule whose end-cap centres are <paramref name="point0"/> and <paramref name="point1"/>.</summary>
    public bool CapsuleCast(Vector3 point0, Vector3 point1, float radius, Vector3 direction, float maxDistance, out RaycastHit hit, QueryFilter? filter = null)
    {
        var geometry = MakeCapsule(point0, point1, radius, out var pose);
        return Sweep((PxGeometry*)&geometry, pose, direction, maxDistance, out hit, filter);
    }

    public int CapsuleCastAll(Vector3 point0, Vector3 point1, float radius, Vector3 direction, float maxDistance, List<RaycastHit> results, QueryFilter? filter = null)
    {
        var geometry = MakeCapsule(point0, point1, radius, out var pose);
        return SweepAll((PxGeometry*)&geometry, pose, direction, maxDistance, results, filter);
    }

    /// <param name="halfExtents">Half the box's edge lengths.</param>
    public bool BoxCast(Vector3 center, Vector3 halfExtents, Quaternion orientation, Vector3 direction, float maxDistance, out RaycastHit hit, QueryFilter? filter = null)
    {
        var geometry = PxBoxGeometry_new(halfExtents.X, halfExtents.Y, halfExtents.Z);
        var pose = MakePose(center, orientation);
        return Sweep((PxGeometry*)&geometry, pose, direction, maxDistance, out hit, filter);
    }

    public int BoxCastAll(Vector3 center, Vector3 halfExtents, Quaternion orientation, Vector3 direction, float maxDistance, List<RaycastHit> results, QueryFilter? filter = null)
    {
        var geometry = PxBoxGeometry_new(halfExtents.X, halfExtents.Y, halfExtents.Z);
        var pose = MakePose(center, orientation);
        return SweepAll((PxGeometry*)&geometry, pose, direction, maxDistance, results, filter);
    }

    private bool Sweep(PxGeometry* geometry, PxTransform pose, Vector3 direction, float maxDistance, out RaycastHit hit, QueryFilter? filter)
    {
        ThrowIfDisposed();
        hit = default;
        if (direction.LengthSquared() < 1e-12f) return false;
        PxVec3 unit = Vector3.Normalize(direction);
        using var scope = new FilterScope(this, filter, PxQueryHitType.Block);
        var raw = default(PxSweepHit);
        var data = scope.Data;
        if (!PxSceneQueryExt_sweepSingle(_scene, geometry, &pose, &unit, maxDistance, PxHitFlags.Default | PxHitFlags.PreciseSweep, &raw, &data, scope.Native, null, 0f))
            return false;
        if (!_byActor.TryGetValue((nint)raw.actor, out var body)) return false;
        hit = MakeSweepHit(body, raw, pose.p) ;
        return true;
    }

    // The hulls of convex pieces are one shape, which is hit where the nearest is.
    private static void SortByDistance(List<RaycastHit> results)
    {
        results.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        for (var index = results.Count - 1; index > 0; index--)
            if (results[index].Collider is { Natives.Length: > 1 } collider && results.FindIndex(hit => hit.Collider == collider) < index)
                results.RemoveAt(index);
    }

    private int SweepAll(PxGeometry* geometry, PxTransform pose, Vector3 direction, float maxDistance, List<RaycastHit> results, QueryFilter? filter)
    {
        ThrowIfDisposed();
        results.Clear();
        if (direction.LengthSquared() < 1e-12f) return 0;
        PxVec3 unit = Vector3.Normalize(direction);
        using var scope = new FilterScope(this, filter, PxQueryHitType.Touch);
        var data = scope.Data;
        for (var size = InitialHitBuffer; size <= MaxHitBuffer; size *= 4)
        {
            var buffer = new PxSweepHit[size];
            int count;
            bool blocking;
            fixed (PxSweepHit* hits = buffer)
                count = PxSceneQueryExt_sweepMultiple(_scene, geometry, &pose, &unit, maxDistance, PxHitFlags.Default | PxHitFlags.PreciseSweep, hits, (uint)size, &blocking, &data, scope.Native, null, 0f);
            if (count < 0) continue;
            for (var i = 0; i < count; i++)
                if (_byActor.TryGetValue((nint)buffer[i].actor, out var body))
                    results.Add(MakeSweepHit(body, buffer[i], pose.p));
            SortByDistance(results);
            return results.Count;
        }
        return 0;
    }

    // A sweep that starts inside a body reports distance zero and, without a depenetration vector, no valid point or normal.
    private RaycastHit MakeSweepHit(PhysicsBody body, in PxSweepHit raw, Vector3 start)
    {
        var valid = (raw.flags & PxHitFlags.Position) != 0 && raw.distance > 0;
        Vector3 point = valid ? raw.position : start;
        return new RaycastHit(body, point, valid ? raw.normal : Vector3.Zero, raw.distance)
        {
            Collider = ColliderOf(raw.shape), Surface = SurfaceOf(body, (nint)raw.shape, point),
        };
    }

    private PhysicsCollider? ColliderOf(PxShape* shape) => _colliders.GetValueOrDefault((nint)shape);

    // ---- Overlaps ----------------------------------------------------------------------------------------------

    /// <summary>Every body with a collider touching the sphere, written to <paramref name="results"/> (cleared first), each once. Returns the count.</summary>
    public int OverlapSphere(Vector3 center, float radius, List<PhysicsBody> results, QueryFilter? filter = null)
    {
        var geometry = PxSphereGeometry_new(radius);
        return Overlap((PxGeometry*)&geometry, MakePose(center, null), results, filter);
    }

    public int OverlapBox(Vector3 center, Vector3 halfExtents, Quaternion orientation, List<PhysicsBody> results, QueryFilter? filter = null)
    {
        var geometry = PxBoxGeometry_new(halfExtents.X, halfExtents.Y, halfExtents.Z);
        return Overlap((PxGeometry*)&geometry, MakePose(center, orientation), results, filter);
    }

    public int OverlapCapsule(Vector3 point0, Vector3 point1, float radius, List<PhysicsBody> results, QueryFilter? filter = null)
    {
        var geometry = MakeCapsule(point0, point1, radius, out var pose);
        return Overlap((PxGeometry*)&geometry, pose, results, filter);
    }

    /// <summary>Whether anything passing the filter touches the sphere; stops at the first.</summary>
    public bool CheckSphere(Vector3 center, float radius, QueryFilter? filter = null)
    {
        var geometry = PxSphereGeometry_new(radius);
        return OverlapAny((PxGeometry*)&geometry, MakePose(center, null), filter);
    }

    public bool CheckBox(Vector3 center, Vector3 halfExtents, Quaternion orientation, QueryFilter? filter = null)
    {
        var geometry = PxBoxGeometry_new(halfExtents.X, halfExtents.Y, halfExtents.Z);
        return OverlapAny((PxGeometry*)&geometry, MakePose(center, orientation), filter);
    }

    public bool CheckCapsule(Vector3 point0, Vector3 point1, float radius, QueryFilter? filter = null)
    {
        var geometry = MakeCapsule(point0, point1, radius, out var pose);
        return OverlapAny((PxGeometry*)&geometry, pose, filter);
    }

    private int Overlap<T>(PxGeometry* geometry, PxTransform pose, List<T> results, QueryFilter? filter) where T : class
    {
        ThrowIfDisposed();
        results.Clear();
        using var scope = new FilterScope(this, filter, PxQueryHitType.Touch);
        var data = scope.Data;
        for (var size = InitialHitBuffer; size <= MaxHitBuffer; size *= 4)
        {
            var buffer = new PxOverlapHit[size];
            int count;
            fixed (PxOverlapHit* hits = buffer)
                count = PxSceneQueryExt_overlapMultiple(_scene, geometry, &pose, hits, (uint)size, &data, scope.Native);
            if (count < 0) continue;
            for (var i = 0; i < count; i++)
                if ((typeof(T) == typeof(PhysicsBody) ? _byActor.GetValueOrDefault((nint)buffer[i].actor) as T : ColliderOf(buffer[i].shape) as T) is { } found && !results.Contains(found))
                    results.Add(found);
            return results.Count;
        }
        return 0;
    }

    /// <summary>Every shape that touches the sphere, for bodies with several, written to <paramref name="results"/> (cleared first). Returns the count.</summary>
    public int OverlapSphereColliders(Vector3 center, float radius, List<PhysicsCollider> results, QueryFilter? filter = null)
    {
        var geometry = PxSphereGeometry_new(radius);
        return Overlap((PxGeometry*)&geometry, MakePose(center, null), results, filter);
    }

    public int OverlapBoxColliders(Vector3 center, Vector3 halfExtents, Quaternion orientation, List<PhysicsCollider> results, QueryFilter? filter = null)
    {
        var geometry = PxBoxGeometry_new(halfExtents.X, halfExtents.Y, halfExtents.Z);
        return Overlap((PxGeometry*)&geometry, MakePose(center, orientation), results, filter);
    }

    public int OverlapCapsuleColliders(Vector3 point0, Vector3 point1, float radius, List<PhysicsCollider> results, QueryFilter? filter = null)
    {
        var geometry = MakeCapsule(point0, point1, radius, out var pose);
        return Overlap((PxGeometry*)&geometry, pose, results, filter);
    }

    private bool OverlapAny(PxGeometry* geometry, PxTransform pose, QueryFilter? filter)
    {
        ThrowIfDisposed();
        using var scope = new FilterScope(this, filter, PxQueryHitType.Touch);
        var data = scope.Data;
        var raw = default(PxOverlapHit);
        return PxSceneQueryExt_overlapAny(_scene, geometry, &pose, &raw, &data, scope.Native);
    }

    // ---- Closest point -----------------------------------------------------------------------------------------

    /// <summary>
    /// The point on the body's colliders closest to <paramref name="point"/> (the point itself when it is inside a collider)
    /// and its distance. False for a body whose shapes PhysX cannot measure, such as a heightfield.
    /// </summary>
    public bool ClosestPoint(PhysicsBody body, Vector3 point, out Vector3 closest, out float distance)
    {
        ThrowIfDisposed();
        closest = point;
        distance = float.PositiveInfinity;
        PxVec3 query = point;
        foreach (var shape in ShapesOf(body))
        {
            var pose = PxShapeExt_getGlobalPose(shape, body.Actor);
            PxVec3 found = default;
            var d = PxGeometryQuery_pointDistance(&query, PxShape_getGeometry(shape), &pose, &found, null, default);
            if (d < 0 || d >= distance) continue; // Negative means the geometry type is unsupported. PhysX returns the squared distance.
            distance = d;
            if (d == 0) found = query; // Inside a collider PhysX leaves the closest point unset.
            closest = found;
        }
        if (distance == float.PositiveInfinity) return false;
        distance = MathF.Sqrt(distance);
        return true;
    }

    // ---- Helpers -----------------------------------------------------------------------------------------------

    internal PxShape*[] ShapesOf(PhysicsBody body)
    {
        var actor = body.Actor;
        if (actor is null) throw new ObjectDisposedException(nameof(PhysicsBody), "The body was destroyed.");
        var count = (int)PxRigidActor_getNbShapes(actor);
        var shapes = new PxShape*[count];
        fixed (PxShape** buffer = shapes) PxRigidActor_getShapes(actor, buffer, (uint)count, 0);
        return shapes;
    }

    private static bool IsTriggerShape(PxShape* shape) => (PxShape_getFlags(shape) & PxShapeFlags.TriggerShape) != 0;

    // Shapes created before any layer was set carry all-zero filter data, which means layer 0.
    private static uint LayerBits(PxShape* shape)
    {
        var word = PxShape_getQueryFilterData(shape).word0;
        return word == 0 ? 1u : word;
    }

    // PhysX capsules lie along local X; the pose turns that axis onto the segment from point0 to point1.
    private static PxCapsuleGeometry MakeCapsule(Vector3 point0, Vector3 point1, float radius, out PxTransform pose)
    {
        var axis = point1 - point0;
        var length = axis.Length();
        var rotation = length < 1e-6f ? Quaternion.Identity : RotationFromTo(Vector3.UnitX, axis / length);
        pose = MakePose((point0 + point1) * 0.5f, rotation);
        return PxCapsuleGeometry_new(radius, length * 0.5f);
    }

    private static Quaternion RotationFromTo(Vector3 from, Vector3 to)
    {
        var dot = Vector3.Dot(from, to);
        if (dot > 0.999999f) return Quaternion.Identity;
        if (dot < -0.999999f) return Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(from, to)), MathF.Acos(dot)));
    }

    /// <summary>Lets a character through the one-way platforms that it is not standing on.</summary>
    internal sealed class OneWayFilter : IDisposable
    {
        private readonly PhysicsWorld _world;
        private readonly Vector3 _feet;
        private readonly nint _ignored;
        private readonly PxQueryHitType _answer;
        private GCHandle _handle;

        /// <param name="answer">What a shape that counts is: a touch for the controller's own filter, a block for a single sweep.</param>
        public OneWayFilter(PhysicsWorld world, Vector3 feet, PxRigidActor* ignored = null, PxQueryHitType answer = PxQueryHitType.Touch)
        {
            (_world, _feet, _ignored, _answer) = (world, feet, (nint)ignored, answer);
            _handle = GCHandle.Alloc(this);
            Native = create_raycast_filter_callback_func(&PreFilter, (void*)GCHandle.ToIntPtr(_handle));
        }

        public PxQueryFilterCallback* Native { get; private set; }

        public void Dispose()
        {
            if (Native is not null) PxQueryFilterCallback_delete(Native);
            Native = null;
            if (_handle.IsAllocated) _handle.Free();
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static PxQueryHitType PreFilter(PxRigidActor* actor, PxFilterData* queryData, PxShape* shape, uint hitFlags, void* userData)
        {
            var filter = (OneWayFilter)GCHandle.FromIntPtr((nint)userData).Target!;
            if (filter._ignored != 0 && (nint)actor == filter._ignored) return PxQueryHitType.None;
            return filter._world.ColliderOf(shape) is { OneWay: not null } platform && !platform.Carries(filter._feet)
                ? PxQueryHitType.None : filter._answer;
        }
    }

    /// <summary>
    /// Native pre-filter for one query. PhysX asks it about every shape its broad phase finds; it answers
    /// "no" for shapes on an unwanted layer, triggers when they are excluded, the ignored body and actors
    /// without a <see cref="PhysicsBody"/> (character controllers), and otherwise the hit type the query wants.
    /// </summary>
    private sealed class FilterScope : IDisposable
    {
        private readonly PhysicsWorld _world;
        private readonly uint _mask;
        private readonly bool _triggers;
        private readonly nint _ignore;
        private readonly PxQueryHitType _answer;
        private GCHandle _handle;

        public FilterScope(PhysicsWorld world, QueryFilter? filter, PxQueryHitType answer)
        {
            filter ??= QueryFilter.Default;
            _world = world;
            _mask = filter.LayerMask;
            _triggers = filter.IncludeTriggers;
            _ignore = filter.Ignore is { IsDestroyed: false } body ? (nint)body.Actor : 0;
            _answer = answer;
            _handle = GCHandle.Alloc(this);
            Native = create_raycast_filter_callback_func(&PreFilter, (void*)GCHandle.ToIntPtr(_handle));
            Data = PxQueryFilterData_new_2(PxQueryFlags.Static | PxQueryFlags.Dynamic | PxQueryFlags.Prefilter);
        }

        public PxQueryFilterCallback* Native { get; private set; }
        public PxQueryFilterData Data { get; }

        public void Dispose()
        {
            if (Native is not null) PxQueryFilterCallback_delete(Native);
            Native = null;
            if (_handle.IsAllocated) _handle.Free();
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
        private static PxQueryHitType PreFilter(PxRigidActor* actor, PxFilterData* queryData, PxShape* shape, uint hitFlags, void* userData)
        {
            var scope = (FilterScope)GCHandle.FromIntPtr((nint)userData).Target!;
            if ((nint)actor == scope._ignore || !scope._world._byActor.ContainsKey((nint)actor)) return PxQueryHitType.None;
            if ((LayerBits(shape) & scope._mask) == 0) return PxQueryHitType.None;
            if (!scope._triggers && IsTriggerShape(shape)) return PxQueryHitType.None;
            return scope._answer;
        }
    }
}
