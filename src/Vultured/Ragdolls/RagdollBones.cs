using System.Text;

namespace Vultured;

/// <summary>Finds the parts of a body among the bones of a model, from their names and from what carries what.</summary>
internal static class RagdollBones
{
    private static readonly string[] Skipped =
    [
        "finger", "thumb", "index", "middle", "ring", "pinky", "little", "toe", "toes", "ball", "eye", "jaw", "brow", "lip", "tongue", "teeth", "twist", "roll", "ik", "pole",
        "target", "ctrl", "end", "nub", "tip", "top", "hair", "cape", "cloth", "skirt", "ponytail", "strap", "ribbon", "scarf", "breast", "wing", "tail", "root", "socket", "weapon",
    ];

    private enum Side { None, Left, Right }

    /// <summary>What a name says of a bone, with the readings that hold only while nothing better is found.</summary>
    private enum Word { None, Pelvis, Spine, Chest, Neck, Head, Shoulder, Arm, UpperArm, LowerArm, Hand, Hip, Leg, UpperLeg, LowerLeg, Foot }

    public static Dictionary<RagdollPart, int> Find(AnimationRig rig)
    {
        var skinned = Enumerable.Range(0, rig.Count).Any(rig.IsJoint);
        var known = Enumerable.Range(0, rig.Count).Where(bone => !skinned || rig.IsJoint(bone)).Select(bone => (Bone: bone, Said: Read(rig.Names[bone]))).ToArray();
        var parts = new Dictionary<RagdollPart, int>();
        foreach (var side in new[] { Side.Left, Side.Right })
        {
            var upperArm = First(side, Word.UpperArm, Word.Arm, Word.Shoulder);
            var hand = Below(upperArm, First(side, Word.Hand));
            var lowerArm = Below(upperArm, First(side, Word.LowerArm)) ?? Between(upperArm, hand);
            // A leg beside a thigh is a shin; a leg alone is the whole of it.
            var named = First(side, Word.UpperLeg);
            var upperLeg = named ?? First(side, Word.Hip, Word.Leg);
            var foot = Below(upperLeg, First(side, Word.Foot));
            var lowerLeg = Below(upperLeg, First(side, Word.LowerLeg) ?? (First(side, Word.Leg) is { } leg && leg != upperLeg ? leg : null)) ?? Between(upperLeg, foot);
            Set(side == Side.Left ? RagdollPart.LeftUpperArm : RagdollPart.RightUpperArm, upperArm);
            Set(side == Side.Left ? RagdollPart.LeftLowerArm : RagdollPart.RightLowerArm, lowerArm);
            Set(side == Side.Left ? RagdollPart.LeftHand : RagdollPart.RightHand, hand);
            Set(side == Side.Left ? RagdollPart.LeftUpperLeg : RagdollPart.RightUpperLeg, upperLeg);
            Set(side == Side.Left ? RagdollPart.LeftLowerLeg : RagdollPart.RightLowerLeg, lowerLeg);
            Set(side == Side.Left ? RagdollPart.LeftFoot : RagdollPart.RightFoot, foot);
        }

        // What carries both legs is the pelvis, whatever it is called.
        var legs = Shared(parts.GetValueOrDefault(RagdollPart.LeftUpperLeg, -1), parts.GetValueOrDefault(RagdollPart.RightUpperLeg, -1));
        var pelvis = First(Side.None, Word.Pelvis) is { } called && (legs is null || called == legs || IsAbove(called, legs.Value)) ? called : legs;
        Set(RagdollPart.Pelvis, pelvis);

        var head = Below(pelvis, First(Side.None, Word.Head));
        var arms = Shared(parts.GetValueOrDefault(RagdollPart.LeftUpperArm, -1), parts.GetValueOrDefault(RagdollPart.RightUpperArm, -1));
        var top = Below(pelvis, arms) ?? Below(pelvis, Last(Word.Chest)) ?? Below(pelvis, Last(Word.Spine)) ?? (head is { } up ? Trunk(up).Cast<int?>().LastOrDefault() : null);
        Set(RagdollPart.Chest, top);
        if (top is { } chest)
        {
            // The bones between the pelvis and the chest bend as one, about their middle.
            var middle = Trunk(chest).ToArray();
            if (middle.Length > 0) Set(RagdollPart.Spine, middle[middle.Length / 2]);
        }
        Set(RagdollPart.Head, Below(top ?? pelvis, head));
        if (head is { } skull && First(Side.None, Word.Neck) is { } neck && IsAbove(neck, skull)) Set(RagdollPart.Neck, Below(top ?? pelvis, neck));
        return parts;

        void Set(RagdollPart part, int? bone)
        {
            if (bone is { } found && !parts.ContainsValue(found)) parts[part] = found;
        }

        int? First(Side side, params ReadOnlySpan<Word> words)
        {
            foreach (var word in words)
                foreach (var (bone, said) in known.OrderBy(entry => Depth(entry.Bone)))
                    if (said == (word, side)) return bone;
            return null;
        }

        int? Last(Word word) => known.Where(entry => entry.Said == (word, Side.None)).OrderByDescending(entry => Depth(entry.Bone)).Select(entry => (int?)entry.Bone).FirstOrDefault();

        int? Below(int? above, int? bone) => above is { } from && bone is { } to && IsAbove(from, to) ? to : above is null ? bone : null;

        // The bone halfway down a limb whose middle has no name of its own.
        int? Between(int? above, int? below)
        {
            if (above is not { } from || below is not { } to) return null;
            var way = Up(to).TakeWhile(bone => bone != from).ToArray();
            return way.Length > 0 ? way[way.Length / 2] : null;
        }

        IEnumerable<int> Trunk(int bone) => pelvis is { } from ? Up(bone).TakeWhile(above => above != from).Reverse() : [];

        IEnumerable<int> Up(int bone)
        {
            for (var above = rig.Parents[bone]; above >= 0; above = rig.Parents[above]) yield return above;
        }

        bool IsAbove(int above, int bone) => Up(bone).Contains(above);
        int Depth(int bone) => Up(bone).Count();
        int? Shared(int a, int b) => a < 0 || b < 0 ? null : Up(a).Where(bone => !skinned || rig.IsJoint(bone)).Intersect(Up(b)).Cast<int?>().FirstOrDefault();
    }

    private static (Word Word, Side Side) Read(string name)
    {
        var tokens = Tokens(name);
        var side = tokens.Contains("left") || tokens.Contains("l") ? Side.Left : tokens.Contains("right") || tokens.Contains("r") ? Side.Right : Side.None;
        if (tokens.Any(token => Skipped.Contains(token))) return (Word.None, side);
        var text = string.Concat(tokens.Where(static token => token is not ("left" or "right" or "l" or "r" or "bip" or "def" or "armature" or "mixamorig")));
        // Words written together keep the side inside: "leftarm".
        if (side == Side.None)
        {
            side = text.Contains("left") ? Side.Left : text.Contains("right") ? Side.Right : Side.None;
            text = text.Replace("left", "").Replace("right", "");
        }
        if (side == Side.None)
            return (Says("head", "skull") ? Word.Head : Says("neck") ? Word.Neck : Says("chest", "ribcage", "thorax") ? Word.Chest
                : Says("spine", "torso", "abdomen", "waist", "belly") ? Word.Spine : Says("pelvis", "hips", "hip") ? Word.Pelvis : Word.None, side);
        return (Says("forearm", "lowerarm", "lowarm", "elbow") ? Word.LowerArm : Says("upperarm", "uparm") ? Word.UpperArm
            : Says("hand", "wrist") ? Word.Hand : Says("shoulder", "clavicle", "collar") ? Word.Shoulder : Says("arm") ? Word.Arm
            : Says("upperleg", "upleg", "thigh") ? Word.UpperLeg : Says("lowerleg", "lowleg", "calf", "shin", "knee") ? Word.LowerLeg
            : Says("foot", "ankle") ? Word.Foot : Says("leg") ? Word.Leg : Says("hip") ? Word.Hip : Word.None, side);

        bool Says(params ReadOnlySpan<string> words)
        {
            foreach (var word in words)
                if (text.Contains(word, StringComparison.Ordinal)) return true;
            return false;
        }
    }

    /// <summary>"mixamorig:LeftForeArm", "Bip01 L Forearm" and "forearm_l" in small words.</summary>
    internal static List<string> Tokens(string name)
    {
        var tokens = new List<string>();
        var word = new StringBuilder();
        for (var index = 0; index < name.Length; index++)
        {
            var letter = name[index];
            if (char.IsUpper(letter) && word.Length > 0 && (char.IsLower(name[index - 1]) || index + 1 < name.Length && char.IsLower(name[index + 1]))) End();
            if (char.IsLetter(letter)) word.Append(char.ToLowerInvariant(letter));
            else End();
        }
        End();
        return tokens;

        void End()
        {
            if (word.Length > 0) tokens.Add(word.ToString());
            word.Clear();
        }
    }
}
