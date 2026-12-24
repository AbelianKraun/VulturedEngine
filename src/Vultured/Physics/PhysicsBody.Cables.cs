using System.Numerics;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

public sealed unsafe partial class PhysicsBody : ICableBody
{
    bool ICableBody.IsGone => IsDestroyed;
    bool ICableBody.IsPulled => IsDynamic && !IsKinematic;

    (Vector3 Linear, Vector3 Angular) ICableBody.Drift(float seconds) => (_world.Gravity * (_gravityScale * seconds) + _pushed, _spun);

    (Vector3 Linear, Vector3 Angular) ICableBody.VelocityChange(Vector3 impulse, Vector3 angularImpulse) =>
        ((IFluidBody)this).VelocityChange(impulse, angularImpulse);

    Vector3 ICableBody.Follow(Node node, Vector3 point) => Matrix4x4.Decompose(node.WorldMatrix, out _, out var rotation, out var origin)
        ? _position + Vector3.Transform(Vector3.Transform(point - origin, Quaternion.Conjugate(rotation)), _rotation) : point;

    void ICableBody.Pull(Vector3 impulse, Vector3 angularImpulse)
    {
        PxVec3 push = impulse, turn = angularImpulse;
        var body = (PxRigidBody*)RequireSimulatedBody();
        PxRigidBody_addForce_mut(body, &push, PxForceMode.Impulse, false);
        PxRigidBody_addTorque_mut(body, &turn, PxForceMode.Impulse, false);
    }
}
