using System.Numerics;
using Vultured.Physics.Soft;

namespace Vultured.Physics;

/// <summary>A cable among the bodies of the 3D physics world.</summary>
internal sealed class CableColliders(Func<PhysicsWorld?> world) : ICableContacts
{
    private readonly SoftColliders _colliders = new();
    private Func<PhysicsBody?, bool>? _counts;
    private CableChain? _chain;

    public void Gather(CableChain chain, float seconds)
    {
        _chain = chain;
        _colliders.Gather(Set(chain), world(), null, seconds, _counts ??= Counts);
    }

    public int Signature => _colliders.Signature;

    private bool Counts(PhysicsBody? body) =>
        body is null || (_chain!.LayerMask & PhysicsLayers.Bit(body.Layer)) != 0 && !_chain.Holders.Contains(body);

    public void Resolve(CableChain chain, float h) => _colliders.Resolve(Set(chain), h, chain.Normals, chain.Touched, CableChain.Skin);

    public void End(CableChain chain)
    {
        for (var joint = 0; joint < chain.Joints; joint++)
            if (chain.Pressed[joint] != Vector3.Zero) _colliders.Press(chain.Touched[joint], chain.Pressed[joint], chain.X[joint]);
        _colliders.ApplyReactions(wake: false);
    }

    private static ParticleSet Set(CableChain chain) => new(chain.X, chain.V, chain.W, chain.Previous, chain.Radius, chain.Friction, PushesBodies: true);
}

public sealed unsafe partial class PhysicsWorld
{
    /// <summary>The shape is a platform that stops only what comes down on it.</summary>
    internal bool IsOneWay(MagicPhysX.PxShape* shape) => OneWayColliders > 0 && ColliderOf(shape) is { OneWay: not null };
}
