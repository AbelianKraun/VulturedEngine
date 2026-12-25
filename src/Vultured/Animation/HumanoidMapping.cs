using System.Numerics;

namespace Vultured;

/// <summary>Finds the bones of a person in a model: what the ragdoll wizard finds, with the shoulders, the spine, the toes and the fingers.</summary>
internal static class HumanoidMapping
{
    private static readonly (HumanoidBone First, string[] Words)[] LeftFingers =
    [
        (HumanoidBone.LeftThumb1, ["thumb"]), (HumanoidBone.LeftIndex1, ["index"]), (HumanoidBone.LeftMiddle1, ["middle"]),
        (HumanoidBone.LeftRing1, ["ring"]), (HumanoidBone.LeftLittle1, ["pinky", "little"]),
    ];

    private const int RightArm = HumanoidBone.RightShoulder - HumanoidBone.LeftShoulder;
    private const int RightLeg = HumanoidBone.RightUpperLeg - HumanoidBone.LeftUpperLeg;
    private const int RightFinger = HumanoidBone.RightThumb1 - HumanoidBone.LeftThumb1;

    public static (Dictionary<HumanoidBone, int> Bones, Vector3 Forward) Find(ImportedModel model, AnimationRig rig)
    {
        var parts = RagdollBones.Find(rig);
        var bones = new Dictionary<HumanoidBone, int>();
        Take(HumanoidBone.Hips, RagdollPart.Pelvis);
        Take(HumanoidBone.Neck, RagdollPart.Neck);
        Take(HumanoidBone.Head, RagdollPart.Head);
        if (parts.TryGetValue(RagdollPart.Chest, out var chest) && parts.TryGetValue(RagdollPart.Pelvis, out var hips))
        {
            int[] trunk = [.. Above(rig, chest).TakeWhile(bone => bone != hips).Reverse(), chest];
            bones[HumanoidBone.Spine] = trunk[0];
            if (trunk.Length > 1) bones[HumanoidBone.Chest] = trunk.Length == 2 ? trunk[1] : trunk[trunk.Length / 2];
            if (trunk.Length > 2) bones[HumanoidBone.UpperChest] = trunk[^1];
        }
        Take(HumanoidBone.LeftUpperArm, RagdollPart.LeftUpperArm);
        Take(HumanoidBone.LeftLowerArm, RagdollPart.LeftLowerArm);
        Take(HumanoidBone.LeftHand, RagdollPart.LeftHand);
        Take(HumanoidBone.RightUpperArm, RagdollPart.RightUpperArm);
        Take(HumanoidBone.RightLowerArm, RagdollPart.RightLowerArm);
        Take(HumanoidBone.RightHand, RagdollPart.RightHand);
        Take(HumanoidBone.LeftUpperLeg, RagdollPart.LeftUpperLeg);
        Take(HumanoidBone.LeftLowerLeg, RagdollPart.LeftLowerLeg);
        Take(HumanoidBone.LeftFoot, RagdollPart.LeftFoot);
        Take(HumanoidBone.RightUpperLeg, RagdollPart.RightUpperLeg);
        Take(HumanoidBone.RightLowerLeg, RagdollPart.RightLowerLeg);
        Take(HumanoidBone.RightFoot, RagdollPart.RightFoot);
        for (var side = 0; side < 2; side++)
        {
            if (bones.TryGetValue(HumanoidBone.LeftUpperArm + side * RightArm, out var arm) && parts.TryGetValue(RagdollPart.Chest, out var trunk)
                && Above(rig, arm).Contains(trunk) && Above(rig, arm).TakeWhile(bone => bone != trunk).DefaultIfEmpty(-1).Last() is >= 0 and var shoulder)
                bones[HumanoidBone.LeftShoulder + side * RightArm] = shoulder;
            if (bones.TryGetValue(HumanoidBone.LeftFoot + side * RightLeg, out var foot) && Below(rig, foot, ["toe", "toes", "ball"]).FirstOrDefault(-1) is >= 0 and var toes)
                bones[HumanoidBone.LeftToes + side * RightLeg] = toes;
            if (!bones.TryGetValue(HumanoidBone.LeftHand + side * RightArm, out var hand)) continue;
            foreach (var (first, words) in LeftFingers)
            {
                var joints = Below(rig, hand, words).Where(bone => words[0] == "thumb" || !RagdollBones.Tokens(rig.Names[bone]).Contains("metacarpal")).Take(3).ToArray();
                for (var joint = 0; joint < joints.Length; joint++) bones[first + side * RightFinger + joint] = joints[joint];
            }
        }

        var across = Apart(HumanoidBone.LeftUpperLeg, HumanoidBone.RightUpperLeg) + Apart(HumanoidBone.LeftUpperArm, HumanoidBone.RightUpperArm);
        var forward = RagdollFit.Forward(model, rig, parts);
        // A model that is only a skeleton has no feet to look at, but may have toes.
        var toe = Apart(HumanoidBone.LeftToes, HumanoidBone.LeftFoot) + Apart(HumanoidBone.RightToes, HumanoidBone.RightFoot);
        if (Vector3.Dot(toe, forward) < 0 && MathF.Abs(Vector3.Dot(toe, forward)) > 0.5f * (toe with { Y = 0 }).Length()) forward = -forward;
        // Some rigs name the sides as someone who looks at the character sees them.
        if (Vector3.Dot(across, Vector3.Cross(Vector3.UnitY, forward)) < 0) bones = bones.ToDictionary(static entry => Mirror(entry.Key), static entry => entry.Value);
        return (bones, forward);

        void Take(HumanoidBone part, RagdollPart from)
        {
            if (parts.TryGetValue(from, out var bone)) bones[part] = bone;
        }

        Vector3 Apart(HumanoidBone a, HumanoidBone b) =>
            bones.TryGetValue(a, out var one) && bones.TryGetValue(b, out var other) ? (rig.RestPosition(one) - rig.RestPosition(other)) with { Y = 0 } : default;
    }

    /// <summary>The same part on the other side.</summary>
    public static HumanoidBone Mirror(HumanoidBone part) => part switch
    {
        < HumanoidBone.LeftShoulder => part,
        < HumanoidBone.RightShoulder => part + RightArm,
        < HumanoidBone.LeftUpperLeg => part - RightArm,
        < HumanoidBone.RightUpperLeg => part + RightLeg,
        < HumanoidBone.LeftThumb1 => part - RightLeg,
        < HumanoidBone.RightThumb1 => part + RightFinger,
        _ => part - RightFinger,
    };

    /// <summary>The bones below one whose name has one of the words, from the top.</summary>
    private static IEnumerable<int> Below(AnimationRig rig, int bone, string[] words) => Enumerable.Range(0, rig.Count)
        .Where(other => RagdollBones.Tokens(rig.Names[other]) is var tokens && tokens.Any(words.Contains) && !tokens.Any(static token => token is "end" or "tip" or "nub"))
        .Select(other => (Bone: other, Depth: Above(rig, other).TakeWhile(above => above != bone).Count(), Under: Above(rig, other).Contains(bone)))
        .Where(static entry => entry.Under).OrderBy(static entry => entry.Depth).ThenBy(static entry => entry.Bone).Select(static entry => entry.Bone);

    private static IEnumerable<int> Above(AnimationRig rig, int bone)
    {
        for (var above = rig.Parents[bone]; above >= 0; above = rig.Parents[above]) yield return above;
    }
}
