using System.Numerics;
using Vultured.Physics;

namespace Vultured;

/// <summary>Where a bone is, without its scale.</summary>
internal readonly record struct BonePose(Vector3 Position, Quaternion Rotation);

/// <summary>A bone of a model with a body on it.</summary>
/// <param name="Node">Its index in the model.</param>
/// <param name="Parent">The limb that carries it, always one before it, or -1 for the first.</param>
/// <param name="Rest">Where it is in the space of the model at rest.</param>
internal sealed record RagdollLimb(int Node, int Parent, RagdollBone Settings, BonePose Rest);

/// <summary>Makes the bodies of ragdolls. The browser player has no rigid bodies, so there a scene has none.</summary>
internal interface IRagdollWorld
{
    /// <summary>One held body per limb at <paramref name="pose"/>.</summary>
    IRagdollRig Create(CharacterRagdoll owner, RagdollProfile profile, RagdollLimb[] limbs, ReadOnlySpan<BonePose> pose, float scale, CharacterController? character);
}

/// <summary>The bodies and joints of one character. A limb is held, and goes where it is told, or free.</summary>
internal interface IRagdollRig : IDisposable
{
    bool IsFree(int limb);
    PhysicsBody Body(int limb);
    /// <summary>The pose between the last two steps, for the frame drawn.</summary>
    BonePose Read(int limb);
    /// <summary>The velocity of the limb's origin and its spin.</summary>
    (Vector3 Linear, Vector3 Angular) Velocity(int limb);
    /// <summary>Where the animation has the limb: a held one goes there in the next step, a driven one is pulled.</summary>
    void Follow(ReadOnlySpan<BonePose> targets);
    void Place(int limb, in BonePose pose);
    void Free(int limb, Vector3 linear, Vector3 angular);
    void Hold(int limb);
    /// <summary>Pulls a free limb to where the animation turns it against the limb that carries it. No stiffness leaves only the friction.</summary>
    void Drive(int limb, float stiffness, float damping);
    void Push(int limb, Vector3 impulse, Vector3? point);
    /// <summary>The fastest limb, in m/s.</summary>
    float Speed { get; }
    bool Asleep { get; }
    /// <summary>Whether rays and characters find the bodies. While they follow the animation, the hitboxes and the capsule stand for the character.</summary>
    bool Solid { set; }
    /// <summary>The physics layer of every body.</summary>
    int Layer { set; }
    /// <summary>Takes the character's capsule out of the world, or puts it back at its feet.</summary>
    bool CapsuleAway { set; }
    /// <summary>The height of what lies below a point, or null for nothing.</summary>
    float? Ground(Vector3 from, float distance);
}
