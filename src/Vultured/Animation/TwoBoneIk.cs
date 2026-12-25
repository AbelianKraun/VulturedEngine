using System.Numerics;

namespace Vultured;

/// <summary>
/// Bends an arm or a leg so that its last bone reaches <see cref="Target"/>. The two bones above the last one turn; a
/// target out of reach straightens the limb towards it. Without a target it does nothing.
/// </summary>
/// <param name="name">Name to find the constraint by.</param>
/// <param name="bone">The bone that reaches the target, such as a hand or a foot.</param>
public sealed class TwoBoneIk(string name, string bone) : AnimatorConstraint(name)
{
    private int _upper;
    private int _middle;
    private int _end;
    private Quaternion _rest;
    private bool _flat;

    /// <summary>The bone that reaches the target.</summary>
    public string Bone { get; } = bone;

    /// <summary>The node whose origin the bone goes to.</summary>
    public Node? Target { get; set; }

    /// <summary>A node the elbow or knee points at. Without one the joint bends the way the animation has it.</summary>
    public Node? Pole { get; set; }

    /// <summary>
    /// How much the bone also takes the target's rotation, from 0 to 1. A target turned as the model is holds the bone as in
    /// the rest pose, so the direction of the bone's own axes does not matter.
    /// </summary>
    public float MatchRotation
    {
        get;
        set => field = value is >= 0 and <= 1 ? value : throw new ArgumentOutOfRangeException(nameof(MatchRotation));
    }

    /// <summary>
    /// Where the elbow or knee goes when the animation has the limb straight, in the model's space with the model at rest.
    /// +Z suits knees of a model that faces +Z, as glTF asks; its elbows want -Z. A sprite rig bends in its plane, so give X or Y.
    /// </summary>
    public Vector3 Bend { get; set => field = Direction(value, nameof(Bend)); } = Vector3.UnitZ;

    private protected override void BindBones(AnimationRig rig)
    {
        (_upper, _middle, _end) = Limb(rig, Bone);
        _rest = rig.RestRotation(_end);
        _flat = rig.Flat;
    }

    internal static (int Upper, int Middle, int End) Limb(AnimationRig rig, string bone)
    {
        var end = Require(rig, bone);
        var middle = rig.Parents[end];
        var upper = middle < 0 ? -1 : rig.Parents[middle];
        return upper >= 0 ? (upper, middle, end) : throw new ArgumentException($"Bone '{bone}' needs two bones above it to reach with.");
    }

    internal override void Solve(ConstrainedPose pose, float seconds)
    {
        if (Weight == 0 || !pose.Holds(Target)) return;
        var target = Target!.WorldMatrix;
        var goal = Vector3.Lerp(pose.Position(_end), Vector3.Transform(target.Translation, pose.FromWorld), Weight);
        pose.Reach(_upper, _middle, _end, goal, Bend,
            pose.Holds(Pole) ? Vector3.Transform(Pole!.WorldMatrix.Translation, pose.FromWorld) : null, Weight);

        if (MatchRotation == 0 || !Matrix4x4.Decompose(target, out _, out var rotation, out _)) return;
        if (_flat)
        {
            // The Y axes tell the angle also of a character that is mirrored to face the other way.
            var model = pose.ToWorld;
            var angle = MathF.Atan2(target.M22, target.M21) - MathF.Atan2(model.M22, model.M21);
            if (model.M11 * model.M22 < model.M12 * model.M21) angle = -angle;
            rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle);
        }
        else rotation = Quaternion.Inverse(pose.WorldRotation) * rotation;
        var now = pose.Rotation(_end);
        var wanted = rotation * _rest;
        pose.Rotate(_end, Quaternion.Slerp(now, wanted, MatchRotation * Weight) * Quaternion.Inverse(now));
    }
}
