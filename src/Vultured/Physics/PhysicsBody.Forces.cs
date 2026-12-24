using System.Numerics;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

public sealed unsafe partial class PhysicsBody
{
    // Below these changes per step a sleeping body is left alone: 0.12 m/s² and the spin that goes with it.
    private const float WakingChange = 0.002f;

    private float _buoyancyDensity;
    private (Vector3 Center, Vector3 Half, float Volume)? _bulk;
    private Vector3 _pushed, _spun;

    /// <summary>
    /// Kilograms per cubic metre that decide how deep the body floats in Water, instead of its mass over the volume of its
    /// shapes: half the water's density floats half under, more than the water's sinks. 0, the default, uses mass and
    /// volume. Set it for hollow hulls and for props whose mass was chosen for how they collide.
    /// </summary>
    public float BuoyancyDensity
    {
        get { RequireDynamic(); return _buoyancyDensity; }
        set
        {
            RequireDynamic();
            _buoyancyDensity = NotNegative(value);
        }
    }

    /// <summary>Volume of the shapes that collide, in cubic metres. Overlapping shapes count twice.</summary>
    public float Volume => Bulk.Volume;

    /// <summary>Volume of water the body pushes aside when it is all under.</summary>
    internal float DisplacedVolume => _buoyancyDensity > 0 ? Mass / _buoyancyDensity : Bulk.Volume;

    /// <summary>Box around the shapes that collide, in the body's axes, and their volume.</summary>
    internal (Vector3 Center, Vector3 Half, float Volume) Bulk => _bulk ??= Measure();

    private (Vector3, Vector3, float) Measure()
    {
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        var volume = 0f;
        foreach (var collider in _colliders)
        {
            if (!collider.IsSolid) continue;
            foreach (PxShape* native in collider.Natives)
            {
                var geometry = PxShape_getGeometry(native);
                var pose = PxShape_getLocalPose(native);
                PxBounds3 box;
                PxGeometryQuery_computeGeomBounds(&box, geometry, &pose, 0, 1, default);
                min = Vector3.Min(min, box.minimum);
                max = Vector3.Max(max, box.maximum);
                volume += PxMassProperties_new_2(geometry).mass; // At a density of one.
            }
        }
        return volume > 0 ? ((min + max) * 0.5f, (max - min) * 0.5f, volume) : default;
    }

    /// <summary>
    /// Changes the velocities for the next step. Awake bodies may still fall asleep under a steady push; a sleeping body
    /// wakes when the push is no longer the one it came to rest with.
    /// </summary>
    internal void Push(Vector3 linear, Vector3 angular)
    {
        if (IsSleeping)
        {
            if ((linear - _pushed).LengthSquared() < WakingChange * WakingChange
                && (angular - _spun).LengthSquared() < 4 * WakingChange * WakingChange) return;
            WakeUp();
        }
        (_pushed, _spun) = (linear, angular);
        PxVec3 change = linear, spin = angular;
        var body = (PxRigidBody*)Actor;
        if (linear != Vector3.Zero) PxRigidBody_addForce_mut(body, &change, PxForceMode.VelocityChange, false);
        if (angular != Vector3.Zero) PxRigidBody_addTorque_mut(body, &spin, PxForceMode.VelocityChange, false);
    }
}
