using System.Numerics;

namespace Vultured;

public enum AnimatorConstraintKind
{
    /// <summary>An arm or leg reaches for a node: <see cref="Vultured.TwoBoneIk"/>.</summary>
    TwoBoneIk,
    /// <summary>A head, or any chain of bones, faces a node: <see cref="LookAtConstraint"/>.</summary>
    LookAt,
    /// <summary>The feet stand on the ground under them: <see cref="Vultured.FootPlacement"/>.</summary>
    FootPlacement,
    /// <summary>A tail, or any chain of bones, reaches for a node: <see cref="ChainIk"/>.</summary>
    Chain,
}

/// <summary>An authored <see cref="AnimatorConstraint"/>. Each kind reads the fields that name it.</summary>
public sealed record AnimatorConstraintSettings
{
    public string Name { get; init; } = "Constraint";
    public AnimatorConstraintKind Kind { get; init; }
    public float Weight { get; init; } = 1;
    /// <summary>Two-bone and chain IK: the bone that reaches the target. Look at: the bone that faces it.</summary>
    public string? Bone { get; init; }
    /// <summary>Two-bone IK, chain IK and look at: the ID of the node to reach or face. Null waits for a script to set one.</summary>
    public string? TargetNode { get; init; }
    /// <summary>Two-bone IK: the ID of a node the elbow or knee points at.</summary>
    public string? PoleNode { get; init; }
    /// <summary>Two-bone IK: how much the bone also takes the target's rotation.</summary>
    public float MatchRotation { get; init; }
    /// <summary>Two-bone IK, chain IK and feet: where the joint goes when the animation has the limb straight, in the model's space.</summary>
    public Vector3 Bend { get; init; } = Vector3.UnitZ;
    /// <summary>Look at: how many bones share the turn, counting <see cref="Bone"/> and going up. Chain IK: how many bones above it turn.</summary>
    public int Bones { get; init; } = 1;
    /// <summary>Look at: where the bone faces with the model at rest, in the model's space.</summary>
    public Vector3 Forward { get; init; } = Vector3.UnitZ;
    /// <summary>Look at: the furthest turn to either side, in degrees.</summary>
    public float MaxYaw { get; init; } = 80;
    /// <summary>Look at: the furthest turn up or down, in degrees.</summary>
    public float MaxPitch { get; init; } = 50;
    /// <summary>Look at and feet: seconds to cover about two thirds of the way to a new place.</summary>
    public float Smoothing { get; init; } = 0.1f;
    /// <summary>Feet: the foot bones, at the ankles.</summary>
    public string[]? Feet { get; init; }
    /// <summary>Feet: the bone that lowers the body. Null is the topmost joint of the skin.</summary>
    public string? Pelvis { get; init; }
    /// <summary>Feet: how far above or below the node the ground may be, in metres.</summary>
    public float StepHeight { get; init; } = 0.4f;
    /// <summary>Feet: metres from the sole up to the foot bone. 0 takes the rest pose's.</summary>
    public float FootHeight { get; init; }
    /// <summary>Feet: the steepest slope the soles follow, in degrees.</summary>
    public float MaxTilt { get; init; } = 40;
    /// <summary>Feet: the collision layers to stand on, one bit per layer.</summary>
    public uint LayerMask { get; init; } = Physics.PhysicsLayers.All;

    /// <summary>The constraint with these settings. <paramref name="find"/> gives the node of an ID, or null when it is gone.</summary>
    /// <exception cref="ArgumentException">A setting is missing or out of range.</exception>
    public AnimatorConstraint Create(Func<string, Node?> find)
    {
        return Kind switch
        {
            AnimatorConstraintKind.TwoBoneIk => new TwoBoneIk(Name, NeedBone())
            {
                Weight = Weight, Target = Find(TargetNode), Pole = Find(PoleNode), MatchRotation = MatchRotation, Bend = Bend,
            },
            AnimatorConstraintKind.LookAt => new LookAtConstraint(Name, NeedBone(), Bones)
            {
                Weight = Weight, Target = Find(TargetNode), Forward = Forward, MaxYaw = MaxYaw, MaxPitch = MaxPitch, Smoothing = Smoothing,
            },
            AnimatorConstraintKind.FootPlacement => new FootPlacement(Name, Feet ?? [], Pelvis)
            {
                Weight = Weight, Bend = Bend, StepHeight = StepHeight, FootHeight = FootHeight, MaxTilt = MaxTilt, Smoothing = Smoothing, LayerMask = LayerMask,
            },
            AnimatorConstraintKind.Chain => new ChainIk(Name, NeedBone(), Bones) { Weight = Weight, Target = Find(TargetNode), Bend = Bend },
            _ => throw new ArgumentException($"Constraint '{Name}' has the unknown kind {Kind}."),
        };

        string NeedBone() => string.IsNullOrEmpty(Bone) ? throw new ArgumentException($"Constraint '{Name}' names no bone.") : Bone;
        Node? Find(string? id) => string.IsNullOrEmpty(id) ? null : find(id);
    }

    /// <summary>These settings with every node ID passed through <paramref name="map"/>.</summary>
    internal AnimatorConstraintSettings MapNodes(Func<string?, string?> map) => this with { TargetNode = map(TargetNode), PoleNode = map(PoleNode) };
}
