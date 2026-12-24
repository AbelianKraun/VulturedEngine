using MagicPhysX;

namespace Vultured.Physics;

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
