using System.Numerics;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

/// <summary>An overlap between a trigger collider and another collider that began (<see cref="Entered"/>) or ended.</summary>
public sealed record TriggerEvent(PhysicsCollider Trigger, PhysicsCollider Other, bool Entered)
{
    public PhysicsBody TriggerBody => Trigger.Body;
    public PhysicsBody OtherBody => Other.Body;
}

/// <summary>
/// One shape attached to a <see cref="PhysicsBody"/>, editable while the simulation runs: swap or resize the
/// shape, move it relative to the body, change its material, or turn it into a trigger. The body keeps its
/// native actor, velocity and joints through every edit; a dynamic body's mass is recomputed afterwards.
/// </summary>
public sealed unsafe class PhysicsCollider
{
    private enum Kind { Box, Sphere, Capsule, Convex, TriangleMesh }

    // PhysX capsules lie along X; turning them a quarter about Z puts the axis on Y like MeshData.Capsule.
    private static readonly Quaternion AlongY = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);

    private readonly PhysicsWorld _world;
    private ColliderShape _shape;
    private Kind _kind;
    private Vector3 _offset;
    private Quaternion _offsetRotation = Quaternion.Identity;
    private PhysicsMaterial _material;
    private bool _isTrigger;

    internal PhysicsCollider(PhysicsWorld world, PhysicsBody body, ColliderShape shape, Vector3 offset,
        Quaternion offsetRotation, PhysicsMaterial material, bool isTrigger)
    {
        _world = world;
        Body = body;
        _shape = shape;
        _kind = KindOf(shape);
        _offset = offset;
        _offsetRotation = Quaternion.Normalize(offsetRotation);
        _material = material;
        _isTrigger = isTrigger;
        Native = CreateNative(shape, _kind);
    }

    internal PxShape* Native { get; private set; }

    public PhysicsBody Body { get; }
    public bool IsDestroyed => Native is null;

    /// <summary>Free slot for the caller.</summary>
    public object? Tag { get; set; }

    /// <summary>
    /// The outline, in the XY plane of the body, of a platform that characters pass through from below and from the sides.
    /// Null for an ordinary shape. Bodies and queries meet both alike.
    /// </summary>
    internal Vector2[]? OneWay
    {
        get;
        set
        {
            _world.OneWayColliders += (value is null ? 0 : 1) - (field is null ? 0 : 1);
            field = value;
        }
    }

    /// <summary>Whether a character with its feet at <paramref name="feet"/> stands on this one-way platform or above it.</summary>
    internal bool Carries(Vector3 feet)
    {
        const float tolerance = 0.02f;
        var local = Vector3.Transform(feet - Body.Position, Quaternion.Inverse(Body.Rotation));
        return local.Y >= TileCollider.TopAt(OneWay, local.X) - tolerance;
    }

    /// <summary>
    /// The geometry. Assigning a new shape keeps the collider, its material and its trigger state; the native
    /// shape is edited in place when its geometry kind stays the same and replaced otherwise.
    /// </summary>
    public ColliderShape Shape
    {
        get => _shape;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            RequireAlive();
            if (value == _shape) return;
            Validate(value);
            var kind = KindOf(value);
            if (kind == _kind)
            {
                WriteGeometry(value);
                _shape = value;
                WriteLocalPose();
            }
            else
            {
                var replacement = CreateNative(value, kind);
                var old = Native;
                _world.Unregister(this);
                _shape = value;
                _kind = kind;
                Native = replacement;
                PxRigidActor_detachShape_mut(Body.Actor, old, true);
                _world.Register(this);
            }
            Body.OnShapesChanged();
        }
    }

    /// <summary>Position of the shape in the body's local space.</summary>
    public Vector3 Offset
    {
        get => _offset;
        set { RequireAlive(); _offset = value; WriteLocalPose(); Body.OnShapesChanged(); }
    }

    /// <summary>Rotation of the shape in the body's local space.</summary>
    public Quaternion OffsetRotation
    {
        get => _offsetRotation;
        set { RequireAlive(); _offsetRotation = Quaternion.Normalize(value); WriteLocalPose(); Body.OnShapesChanged(); }
    }

    public PhysicsMaterial Material
    {
        get => _material;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            RequireAlive();
            _material = value;
            var native = value.Native;
            PxShape_setMaterials_mut(Native, &native, 1);
            if (SurfaceName is not null) ReportSurface();
        }
    }

    /// <summary>
    /// What this collider is made of, in place of what its <see cref="Material"/> says; null leaves it to the material.
    /// The friction and bounce of the type only come with <see cref="PhysicsMaterial.Surface"/>.
    /// </summary>
    public string? Surface
    {
        get;
        set
        {
            RequireAlive();
            field = string.IsNullOrEmpty(value) ? null : value;
            if (field is not null) ReportSurface();
        }
    }

    internal string? SurfaceName => Surface ?? _material.Surface;

    /// <summary>Makes PhysX report the contacts of this shape, for the effects of its surface.</summary>
    internal void ReportSurface()
    {
        _world.HasSurfaces = true;
        if ((PxShape_getSimulationFilterData(Native).word1 & PhysicsWorld.SurfaceReportBit) != 0) return;
        WriteFilterBit(Native, PhysicsWorld.SurfaceReportBit, true);
        // What touches it already was filtered without the bit.
        _world.ResetFiltering(Body);
    }

    /// <summary>
    /// A trigger reports overlaps (<see cref="PhysicsWorld.TriggerEntered"/>, <see cref="PhysicsWorld.TriggerExited"/>)
    /// and has no collision response or mass. A trigger needs at least one moving (dynamic or kinematic) body
    /// to overlap with to produce events.
    /// </summary>
    public bool IsTrigger
    {
        get => _isTrigger;
        set
        {
            RequireAlive();
            if (value == _isTrigger) return;
            if (value && _kind == Kind.TriangleMesh)
                throw new InvalidOperationException("Triangle mesh colliders cannot be triggers.");
            _isTrigger = value;
            WriteFlags();
            _world.ForgetShape(Native);
            Body.OnShapesChanged();
        }
    }

    /// <summary>Removes the shape from the body. A dynamic body keeps its other shapes and recomputes its mass.</summary>
    public void Destroy()
    {
        if (IsDestroyed) return;
        _world.Unregister(this);
        PxRigidActor_detachShape_mut(Body.Actor, Native, true);
        MarkDestroyed();
        Body.Forget(this);
    }

    private (Vector3 Position, Quaternion Rotation) LocalPose(Kind kind) =>
        (_offset, kind == Kind.Capsule ? _offsetRotation * AlongY : _offsetRotation);

    internal void MarkDestroyed()
    {
        Native = null;
        OneWay = null;
    }

    private static Kind KindOf(ColliderShape shape) => shape switch
    {
        ColliderShape.Box => Kind.Box,
        ColliderShape.Sphere => Kind.Sphere,
        ColliderShape.Capsule { Radius: var r, Height: var h } when h > 2 * r => Kind.Capsule,
        ColliderShape.Capsule => Kind.Sphere,
        ColliderShape.Convex => Kind.Convex,
        ColliderShape.TriangleMesh => Kind.TriangleMesh,
        _ => throw new NotSupportedException($"Unknown collider shape {shape}."),
    };

    private void Validate(ColliderShape shape)
    {
        switch (shape)
        {
            case ColliderShape.TriangleMesh when Body.IsDynamic || _isTrigger:
                throw new ArgumentException("Triangle mesh colliders require a static body and cannot be triggers.", nameof(shape));
            case ColliderShape.Box { Size: var s } when s.X <= 0 || s.Y <= 0 || s.Z <= 0:
                throw new ArgumentOutOfRangeException(nameof(shape), "A box needs a positive size on every axis.");
            case ColliderShape.Sphere { Radius: <= 0 }:
            case ColliderShape.Capsule { Radius: <= 0 }:
                throw new ArgumentOutOfRangeException(nameof(shape), "The radius must be positive.");
        }
    }

    private PxShape* CreateNative(ColliderShape shape, Kind kind)
    {
        Validate(shape);
        var buffer = stackalloc byte[GeometryBytes];
        var geometry = BuildGeometry(shape, buffer, out var mesh, out var triangles);
        PxShape* native;
        try { native = PxPhysics_createShape_mut(_world.Physics, geometry, _material.Native, true, ShapeFlags()); }
        finally
        {
            if (mesh is not null) PxConvexMesh_release_mut(mesh);
            if (triangles is not null) PxTriangleMesh_release_mut(triangles);
        }
        if (native is null) throw new InvalidOperationException("PhysX could not create the shape.");
        var (p, q) = LocalPose(kind);
        var local = PxTransform_new_5((PxVec3*)&p, (PxQuat*)&q);
        PxShape_setLocalPose_mut(native, &local);
        var filter = new PxFilterData { word0 = PhysicsLayers.Bit(Body.Layer) };
        PxShape_setQueryFilterData_mut(native, &filter);
        _world.WriteSimulationLayer(native, Body.Layer);
        WriteFilterBit(native, PhysicsWorld.ContactReportBit, Body.ReportContactImpulses);
        WriteFilterBit(native, PhysicsWorld.SweptBit, Body.IsSwept);
        WriteFilterBit(native, PhysicsWorld.CollisionReportBit, Body.ReportCollisions);
        WriteFilterBit(native, PhysicsWorld.BeltBit, _world.HasBelts);
        if (SurfaceName is not null)
        {
            _world.HasSurfaces = true;
            WriteFilterBit(native, PhysicsWorld.SurfaceReportBit, true);
        }
        var attached = PxRigidActor_attachShape_mut(Body.Actor, native);
        // The actor keeps its own reference; dropping ours lets the shape die with the actor.
        PxShape_release_mut(native);
        if (!attached) throw new InvalidOperationException("PhysX could not attach the shape.");
        return native;
    }

    internal static void WriteFilterBit(PxShape* shape, uint bit, bool enabled)
    {
        var filter = PxShape_getSimulationFilterData(shape);
        filter.word1 = enabled ? filter.word1 | bit : filter.word1 & ~bit;
        PxShape_setSimulationFilterData_mut(shape, &filter);
    }

    private void WriteGeometry(ColliderShape shape)
    {
        var buffer = stackalloc byte[GeometryBytes];
        var geometry = BuildGeometry(shape, buffer, out var mesh, out var triangles);
        try { PxShape_setGeometry_mut(Native, geometry); }
        finally
        {
            if (mesh is not null) PxConvexMesh_release_mut(mesh);
            if (triangles is not null) PxTriangleMesh_release_mut(triangles);
        }
    }

    private void WriteLocalPose()
    {
        var (p, q) = LocalPose(_kind);
        var local = PxTransform_new_5((PxVec3*)&p, (PxQuat*)&q);
        PxShape_setLocalPose_mut(Native, &local);
    }

    private PxShapeFlags ShapeFlags() => _isTrigger
        ? PxShapeFlags.TriggerShape | PxShapeFlags.SceneQueryShape
        : PxShapeFlags.SimulationShape | PxShapeFlags.SceneQueryShape;

    private void WriteFlags()
    {
        // A shape cannot be simulation and trigger at once, so the old role goes first.
        PxShape_setFlag_mut(Native, _isTrigger ? PxShapeFlag.SimulationShape : PxShapeFlag.TriggerShape, false);
        PxShape_setFlag_mut(Native, _isTrigger ? PxShapeFlag.TriggerShape : PxShapeFlag.SimulationShape, true);
    }

    /// <summary>Room for the largest PhysX geometry struct (a convex mesh with scale).</summary>
    private const int GeometryBytes = 128;

    /// <summary>
    /// Writes the geometry for <paramref name="shape"/> into <paramref name="buffer"/>. For mesh geometry the caller releases the cooked mesh once the shape holds its own reference.
    /// </summary>
    private PxGeometry* BuildGeometry(ColliderShape shape, byte* buffer, out PxConvexMesh* mesh, out PxTriangleMesh* triangles)
    {
        mesh = null;
        triangles = null;
        switch (shape)
        {
            case ColliderShape.Box box:
            {
                var half = box.Size * 0.5f;
                *(PxBoxGeometry*)buffer = PxBoxGeometry_new(half.X, half.Y, half.Z);
                break;
            }
            case ColliderShape.Capsule { Radius: var radius, Height: var height } when height > 2 * radius:
                *(PxCapsuleGeometry*)buffer = PxCapsuleGeometry_new(radius, (height - 2 * radius) / 2);
                break;
            case ColliderShape.Sphere sphere:
                *(PxSphereGeometry*)buffer = PxSphereGeometry_new(sphere.Radius);
                break;
            case ColliderShape.Capsule capsule:
                *(PxSphereGeometry*)buffer = PxSphereGeometry_new(capsule.Radius);
                break;
            case ColliderShape.Convex convex:
            {
                mesh = _world.CookConvex(convex.Mesh);
                var scale = PxMeshScale_new();
                *(PxConvexMeshGeometry*)buffer = PxConvexMeshGeometry_new(mesh, &scale, default);
                break;
            }
            case ColliderShape.TriangleMesh triangleMesh:
            {
                triangles = _world.CookTriangleMesh(triangleMesh.Mesh);
                var scale = PxMeshScale_new();
                *(PxTriangleMeshGeometry*)buffer = PxTriangleMeshGeometry_new(triangles, &scale, default);
                break;
            }
            default:
                throw new NotSupportedException($"Unknown collider shape {shape}.");
        }
        return (PxGeometry*)buffer;
    }

    private void RequireAlive()
    {
        if (IsDestroyed || Body.IsDestroyed) throw new ObjectDisposedException(nameof(PhysicsCollider), "The collider was destroyed.");
    }
}
