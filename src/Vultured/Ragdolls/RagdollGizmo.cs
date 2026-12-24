using System.Numerics;

namespace Vultured;

/// <summary>Draws a ragdoll as debug lines: its bodies, and at each joint the cone and the arc the bone may reach.</summary>
internal static class RagdollGizmo
{
    public static readonly Vector4 BodyColor = new(0.45f, 0.95f, 0.55f, 1), SwingColor = new(1, 0.75f, 0.2f, 1), TwistColor = new(0.35f, 0.7f, 1, 1), BoneColor = new(1, 1, 1, 1);

    /// <param name="pose">Where a bone is, or null for one that the character lacks.</param>
    /// <param name="chosen">The bone to stress, or null to draw all alike.</param>
    public static void Draw(RagdollProfile profile, AnimationRig rig, Func<string, BonePose?> pose, float scale, string? chosen = null)
    {
        foreach (var bone in profile.Bones)
        {
            var node = rig.Find(bone.Bone);
            if (node < 0 || pose(bone.Bone) is not { } own) continue;
            var faint = chosen is not null && chosen != bone.Bone;
            SceneHitboxes.Draw(Place(bone, own, scale), faint ? BodyColor with { W = 0.4f } : BodyColor);
            if (faint || bone.Joint is not { } joint || Carrier(profile, rig, node) is not { } above || pose(above.Bone) is not { } carrier) continue;
            var size = MathF.Max(0.08f, 0.45f * (bone.Shape == RagdollShape.Box ? bone.BoxSize.Y : bone.Height)) * scale;
            Reach(joint, own, Middle(joint, rig, rig.Find(above.Bone), node, carrier), size);
        }
    }

    /// <summary>The body of a bone in the world.</summary>
    public static RoundedBox Place(RagdollBone bone, in BonePose pose, float scale)
    {
        var shape = bone.Rounded;
        return new(pose.Position + Vector3.Transform(shape.Center * scale, pose.Rotation), Quaternion.Normalize(pose.Rotation * shape.Rotation), shape.Half * scale, shape.Radius * scale);
    }

    public static RagdollBone? Carrier(RagdollProfile profile, AnimationRig rig, int node)
    {
        for (var above = rig.Parents[node]; above >= 0; above = rig.Parents[above])
            if (profile.Find(rig.Names[above]) is { } bone) return bone;
        return null;
    }

    /// <summary>The middle of the joint's reach in the world: X is the twist, Y the first swing.</summary>
    private static Quaternion Middle(RagdollJoint joint, AnimationRig rig, int above, int node, in BonePose carrier) =>
        Quaternion.Normalize(carrier.Rotation * Quaternion.Inverse(rig.RestRotation(above)) * rig.RestRotation(node) * Quaternion.Normalize(joint.Center) * joint.Frame);

    private static void Reach(RagdollJoint joint, in BonePose own, Quaternion middle, float size)
    {
        const int steps = 32;
        var at = own.Position;
        var (y, z) = (float.DegreesToRadians(joint.SwingY), float.DegreesToRadians(joint.SwingZ));
        var last = Rim(0);
        for (var step = 1; step <= steps; step++)
        {
            var next = Rim(step * MathF.Tau / steps);
            DebugDraw.Line(last, next, SwingColor);
            if (step % 4 == 0) DebugDraw.Line(at, next, SwingColor with { W = 0.5f });
            last = next;
        }
        var (low, high) = (float.DegreesToRadians(joint.TwistMin), float.DegreesToRadians(joint.TwistMax));
        last = Arc(low);
        DebugDraw.Line(at, last, TwistColor);
        for (var step = 1; step <= steps; step++)
        {
            var next = Arc(float.Lerp(low, high, step / (float)steps));
            DebugDraw.Line(last, next, TwistColor);
            last = next;
        }
        DebugDraw.Line(at, last, TwistColor);
        // Where the bone is now, in both.
        var frame = Quaternion.Normalize(own.Rotation * joint.Frame);
        DebugDraw.Line(at, at + Vector3.Transform(Vector3.UnitX, frame) * size * 1.1f, BoneColor);
        DebugDraw.Line(at, at + Vector3.Transform(Vector3.UnitY, frame) * size * 0.8f, BoneColor with { W = 0.6f });

        Vector3 Rim(float around)
        {
            var (sin, cos) = MathF.SinCos(around);
            var swing = new Vector3(0, y * cos, z * sin);
            var angle = swing.Length();
            return at + Vector3.Transform(Vector3.Transform(Vector3.UnitX, Quaternion.CreateFromAxisAngle(swing / angle, angle)), middle) * size;
        }

        Vector3 Arc(float twist) => at + Vector3.Transform(new Vector3(0, MathF.Cos(twist), MathF.Sin(twist)), middle) * size * 0.7f;
    }
}
