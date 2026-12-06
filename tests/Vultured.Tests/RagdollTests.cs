using System.Numerics;
using Vultured.Physics;
using Xunit.Abstractions;

namespace Vultured.Tests;

[Collection("Physics")]
public sealed class RagdollTests(ITestOutputHelper output)
{
    private const float Frame = 1f / 60f;

    [Fact]
    public void Rigid_pose_math_uses_joint_frames_and_the_shortest_rotation()
    {
        var parent = RagdollMath.Matrix(new(7, 2, -3), Quaternion.CreateFromAxisAngle(Vector3.UnitY, .8f));
        var frameA = new JointFrame(new(.5f, .4f, -.3f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .3f));
        var frameB = new JointFrame(new(-.2f, .6f, .1f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, -.5f));
        var desired = Quaternion.CreateFromAxisAngle(Vector3.UnitX, .7f);
        var child = RagdollMath.Inverse(RagdollMath.Matrix(frameB.Position, frameB.Rotation)) *
            Matrix4x4.CreateFromQuaternion(desired) * RagdollMath.Matrix(frameA.Position, frameA.Rotation) * parent;
        var drive = RagdollMath.DriveRotation(new(frameA, frameB), parent, child);
        Assert.InRange(MathF.Abs(Quaternion.Dot(desired, drive)), .99999f, 1.00001f);
        AssertNear(Vector3.UnitX * 1.4f, RagdollMath.AngularVelocity(Quaternion.Identity, -desired, .5f));
        var half = RagdollMath.Blend(Matrix4x4.Identity, RagdollMath.Matrix(new(2, 4, 6), desired), .5f);
        AssertNear(new(1, 2, 3), half.Translation);
        AssertNear(new(0, MathF.Cos(.35f), MathF.Sin(.35f)), Vector3.TransformNormal(Vector3.UnitY, half));
    }

    [Fact]
    public void Procedural_clips_loop_and_use_the_same_joint_palette_as_the_mesh()
    {
        var data = RagdollHumanoid.Create(Vector4.One);
        var skeleton = new Skeleton(data, 0);
        Assert.Equal(12, skeleton.JointCount);
        Assert.Equal("Pelvis", skeleton.JointNames[0]);
        Assert.Equal(2, skeleton.GetJointParent(3));
        foreach (var primitive in data.Meshes[0].Primitives)
            Assert.Equal(primitive.Data.Vertices.Count, primitive.Data.SkinWeights.Count);
        var rest = new Matrix4x4[skeleton.JointCount];
        skeleton.Evaluate(null, 0, rest);
        Assert.All(rest, matrix => Assert.Equal(Matrix4x4.Identity, matrix));
        var pose = new SkinPose(skeleton);
        foreach (var clip in data.Animations)
        {
            pose.Sample(clip, 0);
            var first = pose.JointMatrices.ToArray();
            pose.Sample(clip, clip.Duration);
            Assert.Equal(first, pose.JointMatrices.ToArray());
            pose.Sample(clip, clip.Duration / 4);
            Assert.NotEqual(first[0], pose.JointMatrices[0]);
        }
    }

    [Fact]
    public void An_unmapped_bone_keeps_its_local_pose_under_a_physics_override()
    {
        var skin = new SkinPose(new Skeleton(SkinnedGltfFixture.Import(), 0));
        var movedRoot = RagdollMath.Matrix(new(4, .5f, -2), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .6f));
        skin.Sample(null, 0, true, [movedRoot, null]);
        AssertNear(movedRoot.Translation, skin.JointMatrices[0].Translation);
        AssertNear(Vector3.Transform(Vector3.UnitY, movedRoot), Vector3.Transform(Vector3.UnitY, skin.JointMatrices[1]));
    }

    [PhysXFact]
    public void Builder_uses_described_bodies_limits_and_adjacent_collision_filtering()
    {
        using var world = new PhysicsWorld();
        var (_, skin) = Humanoid();
        using var ragdoll = RagdollBuilder.Build(world, skin, RagdollHumanoid.Description.Reverse().ToArray(), Matrix4x4.Identity);
        Assert.Equal(12, world.Bodies.Count);
        Assert.Equal(11, world.Joints.Count);
        foreach (var bone in RagdollHumanoid.Description)
        {
            var body = ragdoll.GetBody(bone.Bone);
            Assert.Equal(bone.Mass, body.Mass, 3);
            Assert.Equal(new ColliderShape.Capsule(bone.Radius, bone.Length), Assert.Single(body.Colliders).Shape);
            Assert.True(body.IsKinematic);
            if (bone.Joint is not { } settings) continue;
            var joint = Assert.Single(ragdoll.Joints, joint => joint.BodyB == body);
            Assert.False(joint.CollideConnected);
            if (settings.Kind == RagdollJointKind.Spherical)
            {
                var ball = Assert.IsType<SphericalJoint>(joint);
                Assert.True(ball.LimitEnabled);
                Assert.Equal(settings.SwingY, ball.YLimitAngle);
                Assert.Equal(settings.SwingZ, ball.ZLimitAngle);
                continue;
            }
            var d6 = Assert.IsType<D6Joint>(joint);
            Assert.Equal(JointMotion.Locked, d6.GetMotion(D6Axis.X));
            Assert.Equal(JointMotion.Locked, d6.GetMotion(D6Axis.Y));
            Assert.Equal(JointMotion.Locked, d6.GetMotion(D6Axis.Z));
            Assert.Equal(JointMotion.Limited, d6.GetMotion(D6Axis.Twist));
            Assert.Equal((settings.TwistLower, settings.TwistUpper), d6.TwistLimit);
            Assert.Equal(settings.Hinge ? JointMotion.Locked : JointMotion.Limited, d6.GetMotion(D6Axis.Swing1));
            if (!settings.Hinge) Assert.Equal((settings.SwingY, settings.SwingZ), d6.SwingLimit);
        }
        ragdoll.Dispose();
        Assert.Empty(world.Bodies);
        Assert.Empty(world.Joints);
    }

    [PhysXFact]
    public void Fall_has_bounded_energy_and_the_rendered_bones_follow_interpolated_bodies()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(new ColliderShape.Box(new(30, 1, 30)), new(0, -.5f, 0));
        var (data, skin) = Humanoid();
        var model = Matrix4x4.CreateRotationY(.43f) * Matrix4x4.CreateTranslation(2, .70f, -3);
        using var ragdoll = RagdollBuilder.Build(world, skin, RagdollHumanoid.Description, model);
        ragdoll.SetAnimation(data.Animations[1], .23f, model, 0);
        ragdoll.EnterRagdoll();
        ragdoll.RootBody.ApplyImpulse(new(0, 0, -26));
        var highest = 0f;
        for (var i = 0; i < 480; i++)
        {
            world.Advance(Frame);
            highest = MathF.Max(highest, EnergyUpperBound(ragdoll));
        }
        var final = EnergyUpperBound(ragdoll);
        output.WriteLine($"Upper bound on kinetic energy: peak {highest:F2} J, final {final:F4} J.");
        Assert.InRange(highest, 0.1f, 1400);
        Assert.InRange(final, 0, .35f);
        Assert.InRange(ragdoll.RootBody.Position.Y, .09f, .8f);

        world.Advance(Frame / 2);
        ragdoll.UpdateSkin();
        foreach (var bone in RagdollHumanoid.Description)
        {
            var j = skin.Skeleton.JointNames.IndexOf(bone.Bone);
            var body = ragdoll.GetBody(bone.Bone);
            body.GetInterpolatedPose(world.Alpha, out var position, out var rotation);
            var bindPoint = Vector3.Transform(bone.Center, RagdollMath.Inverse(data.Skins[0].InverseBindMatrices[j]));
            AssertNear(position, Vector3.Transform(bindPoint, skin.JointMatrices[j] * model));
            var bodyAxis = Vector3.Transform(Vector3.UnitY, bone.Rotation);
            AssertNear(Vector3.Transform(Vector3.UnitY, rotation),
                Vector3.TransformNormal(bodyAxis, skin.JointMatrices[j] * model));
        }

        var lying = skin.JointMatrices.ToArray();
        ragdoll.BeginRecovery(.8f);
        ragdoll.UpdateSkin();
        for (var j = 0; j < lying.Length; j++) AssertNear(lying[j].Translation, skin.JointMatrices[j].Translation);
        Assert.Equal(RagdollMode.Recovering, ragdoll.Mode);
        ragdoll.SetAnimation(null, 0, model, .4f);
        ragdoll.UpdateSkin();
        Assert.NotEqual(lying[0], skin.JointMatrices[0]);
        ragdoll.SetAnimation(null, 0, model, .4f);
        world.Advance(Frame);
        ragdoll.UpdateSkin();
        Assert.Equal(RagdollMode.Animated, ragdoll.Mode);
        Assert.All(ragdoll.Bodies, body => Assert.True(body.IsKinematic));
        AssertNear(model.Translation + new Vector3(0, 1.08f, 0), ragdoll.RootBody.Position);
        foreach (var matrix in skin.JointMatrices) Assert.Equal(Matrix4x4.Identity, matrix);
    }

    [PhysXFact]
    public void Powered_hinge_tracks_the_animated_joint_while_root_stays_kinematic()
    {
        using var world = new PhysicsWorld(new PhysicsWorldOptions { Gravity = Vector3.Zero });
        var (_, skin) = Humanoid();
        var description = RagdollHumanoid.Description.Take(2).ToArray();
        description[1] = description[1] with
        {
            Joint = new(RagdollJointKind.D6, Vector3.UnitX, .1f, .1f, -.9f, .9f, Hinge: true),
        };
        using var ragdoll = RagdollBuilder.Build(world, skin, description, Matrix4x4.Identity);
        var clip = new AnimationClip("Lean", [new RotationChannel(1, AnimationInterpolation.Linear, [0f, 1f],
            [Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitX, .5f)])]);
        ragdoll.EnterPowered();
        ragdoll.SetAnimation(clip, 1, Matrix4x4.Identity, 0, loop: false);
        var joint = Assert.IsType<D6Joint>(Assert.Single(ragdoll.Joints));
        for (var i = 0; i < 120; i++) world.Advance(Frame);
        Assert.True(ragdoll.RootBody.IsKinematic);
        Assert.False(ragdoll.GetBody("Spine").IsKinematic);
        Assert.InRange(joint.TwistAngle, .49f, .51f);
        ragdoll.EnterRagdoll();
        Assert.All(ragdoll.Bodies, body => Assert.False(body.IsKinematic));
        ragdoll.GetBody("Spine").ApplyAngularImpulse(new(-.5f, 0, 0));
        for (var i = 0; i < 60; i++) world.Advance(Frame);
        Assert.True(joint.TwistAngle < .4f);
    }

    [PhysXFact]
    public void Animated_capsules_follow_the_model_and_inherit_their_velocity_when_released()
    {
        using var world = new PhysicsWorld(new PhysicsWorldOptions { Gravity = Vector3.Zero });
        var (_, skin) = Humanoid();
        using var ragdoll = RagdollBuilder.Build(world, skin, RagdollHumanoid.Description, Matrix4x4.Identity);
        var start = ragdoll.RootBody.Position;
        var offset = new Vector3(.025f, 0, -.015f);
        ragdoll.SetAnimation(null, 0, Matrix4x4.CreateTranslation(offset), Frame);
        world.Advance(Frame);
        AssertNear(start + offset, ragdoll.RootBody.Position);
        ragdoll.EnterRagdoll();
        AssertNear(offset / Frame, ragdoll.RootBody.LinearVelocity);
    }

    [PhysXFact]
    public void Only_an_impact_above_the_threshold_releases_the_animated_rig()
    {
        using var world = new PhysicsWorld(new PhysicsWorldOptions { Gravity = Vector3.Zero });
        var (_, skin) = Humanoid();
        using var ragdoll = RagdollBuilder.Build(world, skin, RagdollHumanoid.Description, Matrix4x4.Identity);
        ragdoll.ImpactThreshold = 10;
        var ball = world.CreateDynamic(new ColliderShape.Sphere(.12f), new(0, 1.54f, 1));
        ball.Mass = 1.4f;
        ball.LinearVelocity = new(0, 0, -2);
        for (var i = 0; i < 60; i++) world.Advance(Frame);
        Assert.Equal(RagdollMode.Animated, ragdoll.Mode);
        ContactImpulseEvent? received = null;
        ragdoll.ImpactTriggered += impact => received = impact;
        ball.SetPose(new(0, 1.54f, 1), Quaternion.Identity);
        ball.LinearVelocity = new(0, 0, -16);
        for (var i = 0; i < 12; i++) world.Advance(Frame);
        Assert.Equal(RagdollMode.Ragdoll, ragdoll.Mode);
        Assert.True(received.HasValue);
        Assert.InRange(received.Value.ImpulseOnA.Length(), 10, 35);
        Assert.True(ragdoll.GetBody("Chest").LinearVelocity.Z < -.2f);
        output.WriteLine($"Impact impulse: {received.Value.ImpulseOnA.Length():F2} N·s.");
    }

    private static (ImportedModel Data, SkinPose Skin) Humanoid()
    {
        var data = RagdollHumanoid.Create(Vector4.One);
        return (data, new SkinPose(new Skeleton(data, 0)));
    }

    private static float EnergyUpperBound(Ragdoll rig)
    {
        // Each capsule fits in a sphere with radius length/2, so m*r^2 bounds its moment of inertia.
        return RagdollHumanoid.Description.Sum(bone =>
        {
            var body = rig.GetBody(bone.Bone);
            var radius = bone.Length / 2;
            return .5f * body.Mass * (body.LinearVelocity.LengthSquared() + radius * radius * body.AngularVelocity.LengthSquared());
        });
    }

    private static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < .001f, $"Expected {expected}, got {actual}");
}
