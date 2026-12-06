using System.Numerics;

namespace Vultured.Physics;

public enum RagdollJointKind { D6, Spherical }

/// <summary>Angles in radians. A spherical joint uses only the swing cone.</summary>
public sealed record RagdollJointDescription(
    RagdollJointKind Kind, Vector3 TwistAxis, float SwingY, float SwingZ,
    float TwistLower = -0.5f, float TwistUpper = 0.5f, bool Hinge = false);

/// <summary>A Y-axis capsule in bone space. Length is the full tip-to-tip length, and mass is in kilograms.</summary>
public sealed record RagdollBoneDescription(
    string Bone, float Radius, float Length, float Mass, Vector3 Center, Quaternion Rotation,
    RagdollJointDescription? Joint = null, bool KinematicWhenPowered = false);

public sealed record RagdollDrive(float Stiffness = 75, float Damping = 8, float MaxTorque = 90);

public static class RagdollBuilder
{
    /// <summary>Builds a connected rig using the skin's rest pose. Dispose it before its world.</summary>
    public static Ragdoll Build(PhysicsWorld world, SkinPose skin, IReadOnlyList<RagdollBoneDescription> description,
        Matrix4x4 modelToWorld, PhysicsMaterial? material = null)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(skin);
        ArgumentNullException.ThrowIfNull(description);
        RagdollMath.RequireRigid(modelToWorld, nameof(modelToWorld));
        var skeleton = skin.Skeleton;
        var mapped = new Dictionary<int, RagdollBoneDescription>();
        foreach (var bone in description)
        {
            var index = skeleton.JointNames.IndexOf(bone.Bone);
            if (index < 0 || skeleton.JointNames[(index + 1)..].Contains(bone.Bone) || !mapped.TryAdd(index, bone))
                throw new ArgumentException($"Bone '{bone.Bone}' must identify a unique skin joint.", nameof(description));
            if (!float.IsFinite(bone.Radius) || bone.Radius <= 0 ||
                !float.IsFinite(bone.Length) || bone.Length < bone.Radius * 2 ||
                !float.IsFinite(bone.Mass) || bone.Mass <= 0 ||
                !float.IsFinite(bone.Center.LengthSquared()) ||
                !(MathF.Abs(bone.Rotation.LengthSquared() - 1) < 0.001f))
                throw new ArgumentException($"Invalid capsule or mass for '{bone.Bone}'.", nameof(description));
            if (bone.Joint is { } joint) ValidateJoint(joint, bone.Bone);
        }

        int Parent(int index)
        {
            var parent = skeleton.GetJointParent(index);
            while (parent >= 0 && !mapped.ContainsKey(parent)) parent = skeleton.GetJointParent(parent);
            return parent;
        }

        int Depth(int index)
        {
            var depth = 0;
            for (var parent = Parent(index); parent >= 0; parent = Parent(parent)) depth++;
            return depth;
        }

        var ordered = mapped.Keys.OrderBy(Depth).ToArray();
        if (ordered.Count(index => Parent(index) < 0) != 1)
            throw new ArgumentException("A ragdoll needs one connected hierarchy of mapped bones.", nameof(description));
        var rest = new Matrix4x4[skeleton.JointCount];
        skeleton.EvaluateJointTransforms(null, 0, rest);
        foreach (var index in ordered)
        {
            if ((mapped[index].Joint is null) != (Parent(index) < 0))
                throw new ArgumentException($"Only the root can omit a joint ('{mapped[index].Bone}').", nameof(description));
            RagdollMath.RequireRigid(rest[index], nameof(skin));
        }

        var created = new List<RagdollLink>(ordered.Length);
        var slots = new Dictionary<int, int>(ordered.Length);
        try
        {
            foreach (var index in ordered)
            {
                var bone = mapped[index];
                var parent = Parent(index);
                var parentSlot = parent >= 0 ? slots[parent] : -1;
                var offset = RagdollMath.Matrix(bone.Center, Quaternion.Normalize(bone.Rotation));
                var transform = rest[index] * modelToWorld;
                var (position, rotation) = RagdollMath.Pose(offset * transform);
                var body = world.CreateKinematic(new ColliderShape.Capsule(bone.Radius, bone.Length), position, rotation, material);
                slots.Add(index, created.Count);
                var link = new RagdollLink(index, parentSlot, bone, offset, RagdollMath.Inverse(offset), body);
                created.Add(link);
                body.Mass = bone.Mass;
                body.AngularDamping = 1.5f;
                if (bone.Joint is { } joint)
                    link.Joint = CreateJoint(world, created[parentSlot].Body, body, transform, joint);
            }
            return new Ragdoll(world, skin, modelToWorld, [.. created]);
        }
        catch
        {
            foreach (var link in created) link.Body.Destroy();
            throw;
        }
    }

    private static void ValidateJoint(RagdollJointDescription joint, string bone)
    {
        if (!Enum.IsDefined(joint.Kind) || !float.IsFinite(joint.TwistAxis.LengthSquared()) ||
            joint.TwistAxis.LengthSquared() < 1e-12f ||
            !(joint.SwingY > 0 && joint.SwingY < MathF.PI && joint.SwingZ > 0 && joint.SwingZ < MathF.PI) ||
            (joint.Kind == RagdollJointKind.D6 && !(joint.TwistLower > -MathF.Tau &&
                joint.TwistUpper < MathF.Tau && joint.TwistLower < joint.TwistUpper)) ||
            (joint.Kind == RagdollJointKind.Spherical && joint.Hinge))
            throw new ArgumentException($"Invalid joint axis or limits for '{bone}'.");
    }

    private static PhysicsJoint CreateJoint(PhysicsWorld world, PhysicsBody parent, PhysicsBody body,
        Matrix4x4 boneWorld, RagdollJointDescription settings)
    {
        var axis = Vector3.TransformNormal(settings.TwistAxis, boneWorld);
        var frames = JointFrames.FromWorld(parent, body, boneWorld.Translation, axis);
        if (settings.Kind == RagdollJointKind.Spherical)
        {
            var ball = world.CreateSphericalJoint(parent, body, frames);
            ball.SetConeLimit(settings.SwingY, settings.SwingZ);
            return ball;
        }

        var joint = world.CreateD6Joint(parent, body, frames);
        joint.SetMotion(D6Axis.Twist, JointMotion.Limited);
        joint.SetTwistLimit(settings.TwistLower, settings.TwistUpper);
        if (!settings.Hinge)
        {
            joint.SetMotion(D6Axis.Swing1, JointMotion.Limited);
            joint.SetMotion(D6Axis.Swing2, JointMotion.Limited);
            joint.SetSwingLimit(settings.SwingY, settings.SwingZ);
        }
        // PhysX disables collision for connected actors by default.
        return joint;
    }
}

internal sealed record RagdollLink(int JointIndex, int Parent, RagdollBoneDescription Description,
    Matrix4x4 BodyFromBone, Matrix4x4 BoneFromBody, PhysicsBody Body)
{
    public PhysicsJoint? Joint { get; set; }
}

internal static class RagdollMath
{
    public static Matrix4x4 Matrix(Vector3 translation, Quaternion rotation) =>
        Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(translation);

    public static (Vector3 Position, Quaternion Rotation) Pose(Matrix4x4 matrix) =>
        (matrix.Translation, Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(matrix)));

    public static Matrix4x4 Inverse(Matrix4x4 matrix)
    {
        Matrix4x4.Invert(matrix, out var inverse);
        return inverse;
    }

    public static void RequireRigid(Matrix4x4 matrix, string parameter)
    {
        if (!Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var position) ||
            !(Vector3.DistanceSquared(scale, Vector3.One) < 1e-6f) ||
            !float.IsFinite(position.LengthSquared()) ||
            !Matrix4x4.Invert(matrix, out _) ||
            !Approximately(matrix, Matrix(position, rotation)))
            throw new ArgumentException("Ragdoll transforms require a rigid rotation and translation.", parameter);
    }

    private static bool Approximately(Matrix4x4 a, Matrix4x4 b) =>
        Vector4.DistanceSquared(a.X, b.X) < 1e-6f && Vector4.DistanceSquared(a.Y, b.Y) < 1e-6f &&
        Vector4.DistanceSquared(a.Z, b.Z) < 1e-6f && Vector4.DistanceSquared(a.W, b.W) < 1e-6f;

    public static Matrix4x4 Blend(Matrix4x4 a, Matrix4x4 b, float weight)
    {
        var (pa, ra) = Pose(a);
        var (pb, rb) = Pose(b);
        return Matrix(Vector3.Lerp(pa, pb, weight), Quaternion.Slerp(ra, rb, weight));
    }

    public static Quaternion DriveRotation(JointFrames frames, Matrix4x4 parentBody, Matrix4x4 childBody)
    {
        var frameA = Matrix(frames.A.Position, frames.A.Rotation) * parentBody;
        var frameB = Matrix(frames.B.Position, frames.B.Rotation) * childBody;
        return Pose(frameB * Inverse(frameA)).Rotation;
    }

    public static Vector3 AngularVelocity(Quaternion from, Quaternion to, float seconds)
    {
        var delta = Quaternion.Normalize(to * Quaternion.Conjugate(from));
        var axis = new Vector3(delta.X, delta.Y, delta.Z);
        var length = axis.Length();
        if (length < 1e-6f) return Vector3.Zero;
        var angle = 2 * MathF.Atan2(length, MathF.Abs(delta.W));
        return axis * (MathF.CopySign(angle, delta.W) / (length * seconds));
    }
}
