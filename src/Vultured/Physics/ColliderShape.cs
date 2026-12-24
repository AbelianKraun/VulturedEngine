using System.Numerics;
using MagicPhysX;

namespace Vultured.Physics;

/// <summary>
/// Collision geometry, described in the same terms as <see cref="MeshData"/> so a collider matches its mesh
/// with the same arguments. Every shape is centred on the body's origin; capsules, cylinders and cones have
/// their axis along Y.
/// </summary>
public abstract record ColliderShape
{
    /// <summary>Box with the given edge lengths.</summary>
    public sealed record Box(Vector3 Size) : ColliderShape;

    public sealed record Sphere(float Radius) : ColliderShape;

    /// <summary>Capsule along Y. <paramref name="Height"/> is the total height including both hemispheres, as in <see cref="MeshData.Capsule"/>.</summary>
    public sealed record Capsule(float Radius, float Height) : ColliderShape;

    /// <summary>Convex hull of the mesh's vertices. Concave meshes are wrapped, not followed.</summary>
    public sealed record Convex(MeshData Mesh) : ColliderShape;

    /// <summary>
    /// The mesh's triangles as-is, so concave shapes such as roads and tunnels are followed exactly. Static bodies
    /// only (<see cref="PhysicsWorld.CreateStatic"/>); PhysX cannot simulate a dynamic triangle mesh. Rays and
    /// sweeps only hit the front (counter-clockwise) side of each triangle.
    /// </summary>
    public sealed record TriangleMesh(MeshData Mesh) : ColliderShape;

    public static ColliderShape Cylinder(float radius = 0.5f, float height = 1f) =>
        new Convex(MeshData.Cylinder(radius, height, segments: 24));

    public static ColliderShape Cone(float radius = 0.5f, float height = 1f) =>
        new Convex(MeshData.Cone(radius, height, segments: 24));
}

/// <summary>
/// Surface properties of a collider. Create through <see cref="PhysicsWorld.CreateMaterial"/>. Every collider that
/// uses a material shares it, so changing a value affects them all from the next step.
/// </summary>
public sealed unsafe class PhysicsMaterial
{
    private float _staticFriction, _dynamicFriction, _restitution;

    internal PhysicsMaterial(PhysicsWorld world, PxMaterial* native, float staticFriction, float dynamicFriction, float restitution)
    {
        _world = world;
        _native = native;
        _staticFriction = staticFriction;
        _dynamicFriction = dynamicFriction;
        _restitution = restitution;
    }

    private readonly PhysicsWorld _world;
    private PxMaterial* _native;
    private SurfaceType? _type;

    internal PxMaterial* Native => IsReleased
        ? throw new ObjectDisposedException(nameof(PhysicsMaterial), "The body this material was made for was destroyed.") : _native;
    internal bool IsReleased => _native is null;

    /// <summary>The world released the material together with the body it was made for.</summary>
    internal void MarkReleased() => _native = null;

    /// <summary>
    /// What the colliders with this material are made of: a name of the world's <see cref="PhysicsWorld.Surfaces"/>, such
    /// as the asset key of a <see cref="SurfaceType"/>, or null. Where the type has a friction or a bounce it takes the
    /// place of this material's while the name stays.
    /// </summary>
    public string? Surface
    {
        get;
        set
        {
            _ = Native;
            field = string.IsNullOrEmpty(value) ? null : value;
            ReadSurface();
            if (field is not null) _world.SurfaceNamed(this);
        }
    }

    /// <summary>Takes the friction and bounce of the surface, or the material's own back.</summary>
    internal void ReadSurface()
    {
        _type = _world.Surfaces.Get(Surface);
        NativeMethods.PxMaterial_setStaticFriction_mut(Native, _type?.Friction ?? _staticFriction);
        NativeMethods.PxMaterial_setDynamicFriction_mut(Native, _type?.Friction ?? _dynamicFriction);
        NativeMethods.PxMaterial_setRestitution_mut(Native, _type?.Bounce ?? _restitution);
    }

    public float StaticFriction
    {
        get => _staticFriction;
        set { _staticFriction = Math.Max(0f, value); NativeMethods.PxMaterial_setStaticFriction_mut(Native, _type?.Friction ?? _staticFriction); }
    }

    public float DynamicFriction
    {
        get => _dynamicFriction;
        set { _dynamicFriction = Math.Max(0f, value); NativeMethods.PxMaterial_setDynamicFriction_mut(Native, _type?.Friction ?? _dynamicFriction); }
    }

    public float Restitution
    {
        get => _restitution;
        set { _restitution = Math.Clamp(value, 0f, 1f); NativeMethods.PxMaterial_setRestitution_mut(Native, _type?.Bounce ?? _restitution); }
    }
}

/// <summary>Closest hit of a ray: the body, where, the surface normal there and how far along the ray.</summary>
public readonly record struct RaycastHit(PhysicsBody Body, Vector3 Point, Vector3 Normal, float Distance)
{
    /// <summary>The shape that was hit, with its <see cref="PhysicsCollider.Material"/>; null when the shape has no collider handle, such as a heightfield.</summary>
    public PhysicsCollider? Collider { get; init; }

    /// <summary>What was hit is made of: the surface of the collider or its material, or of the terrain layer that covers the point. Null when it names none.</summary>
    public SurfaceType? Surface { get; init; }
}
