using System.Numerics;
using SharpGLTF.Schema2;

namespace Vultured.Tests;

public class SkeletalAnimationTests
{
    private const float Tolerance = 1e-4f;

    /// <summary>Two joints: j0 at the origin, j1 one unit above it. A 90 degree Z rotation of j1 over one second.</summary>
    private static ModelRoot TwoJointModel(bool viaGlb = false, AnimationInterpolationMode mode = AnimationInterpolationMode.LINEAR)
    {
        var root = ModelRoot.CreateModel();
        var scene = root.UseScene("scene");
        var j0 = scene.CreateNode("j0");
        var j1 = j0.CreateNode("j1");
        j1.LocalMatrix = Matrix4x4.CreateTranslation(0, 1, 0);

        var skin = root.CreateSkin("skin");
        skin.BindJoints(Matrix4x4.Identity, j0, j1);

        var clip = root.CreateAnimation("bend");
        var keys = new Dictionary<float, Quaternion>
        {
            [0f] = Quaternion.Identity,
            [1f] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2),
        };
        clip.CreateRotationChannel(j1, keys, linear: mode == AnimationInterpolationMode.LINEAR);

        if (!viaGlb) return root;
        using var stream = new MemoryStream(root.WriteGLB().ToArray());
        return ModelRoot.ReadGLB(stream);
    }

    private static Vector3 Apply(Matrix4x4 matrix, Vector3 point) => Vector3.Transform(point, matrix);

    private static void AssertNear(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < Tolerance, $"expected {expected}, got {actual}");

    [Fact]
    public void Importer_reads_skin_and_rotation_animation()
    {
        var model = GltfImporter.Import(TwoJointModel(), "two-joint");

        var skin = Assert.Single(model.Skins);
        Assert.Equal(2, skin.Joints.Count);
        Assert.Equal("j0", model.Nodes[skin.Joints[0]].Name);
        Assert.Equal("j1", model.Nodes[skin.Joints[1]].Name);
        Assert.Equal(Matrix4x4.Identity, skin.InverseBindMatrices[0]);
        AssertNear(new Vector3(0, -1, 0), skin.InverseBindMatrices[1].Translation);

        var clip = Assert.Single(model.Animations);
        var channel = Assert.IsType<RotationChannel>(Assert.Single(clip.Channels));
        Assert.Equal(skin.Joints[1], channel.TargetNode);
        Assert.Equal(AnimationInterpolation.Linear, channel.Interpolation);
        Assert.Equal([0f, 1f], channel.Times);
        Assert.Equal(1f, clip.Duration);
    }

    [Fact]
    public void Importer_reads_a_glb_stream()
    {
        using var stream = new MemoryStream(TwoJointModel().WriteGLB().ToArray());
        var model = GltfImporter.Import(stream, "from-glb");
        Assert.Equal("from-glb", model.Name);
        Assert.Single(model.Skins);
        Assert.Single(model.Animations);
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(0.5f, MathF.PI / 4)]
    [InlineData(1f, MathF.PI / 2)]
    [InlineData(5f, MathF.PI / 2)] // Past the end holds the last key when not looping.
    public void Joint_matrices_follow_the_rotation(float time, float angle)
    {
        var model = GltfImporter.Import(TwoJointModel(), "two-joint");
        var skeleton = new Skeleton(model, 0);
        Span<Matrix4x4> joints = stackalloc Matrix4x4[skeleton.JointCount];

        skeleton.Evaluate(model.Animations[0], time, joints, loop: false);

        // The root joint never moves. A vertex above j1 swings around j1's pivot at (0,1,0).
        AssertNear(new Vector3(3, 4, 0), Apply(joints[0], new Vector3(3, 4, 0)));
        var expected = new Vector3(-MathF.Sin(angle), MathF.Cos(angle), 0) + new Vector3(0, 1, 0);
        AssertNear(expected, Apply(joints[1], new Vector3(0, 2, 0)));
    }

    [Fact]
    public void Rest_pose_gives_identity_joint_matrices()
    {
        var model = GltfImporter.Import(TwoJointModel(viaGlb: true), "two-joint");
        var skeleton = new Skeleton(model, 0);
        var joints = new Matrix4x4[2];

        skeleton.Evaluate(null, 0, joints);

        foreach (var matrix in joints) AssertNear(new Vector3(1, 2, 3), Apply(matrix, new Vector3(1, 2, 3)));
    }

    [Fact]
    public void Looping_wraps_time_into_the_clip()
    {
        var model = GltfImporter.Import(TwoJointModel(), "two-joint");
        var skeleton = new Skeleton(model, 0);
        var wrapped = new Matrix4x4[2];
        var direct = new Matrix4x4[2];

        skeleton.Evaluate(model.Animations[0], 2.25f, wrapped, loop: true);
        skeleton.Evaluate(model.Animations[0], 0.25f, direct, loop: false);

        AssertNear(Apply(direct[1], new Vector3(0, 2, 0)), Apply(wrapped[1], new Vector3(0, 2, 0)));
    }

    [Fact]
    public void Evaluate_rejects_a_too_small_buffer()
    {
        var model = GltfImporter.Import(TwoJointModel(), "two-joint");
        var skeleton = new Skeleton(model, 0);
        Assert.Throws<ArgumentException>(() => skeleton.Evaluate(null, 0, new Matrix4x4[1]));
    }

    [Fact]
    public void Step_translation_jumps_at_the_key()
    {
        var channel = new VectorChannel(0, AnimationPath.Translation, AnimationInterpolation.Step,
            [0f, 1f], [Vector3.Zero, Vector3.UnitX]);

        Assert.Equal(Vector3.Zero, channel.Sample(0.99f));
        Assert.Equal(Vector3.UnitX, channel.Sample(1f));
    }

    [Fact]
    public void Linear_scale_interpolates_between_keys()
    {
        var channel = new VectorChannel(0, AnimationPath.Scale, AnimationInterpolation.Linear,
            [1f, 3f], [Vector3.One, new Vector3(3)]);

        AssertNear(new Vector3(2), channel.Sample(2f));
        AssertNear(Vector3.One, channel.Sample(-1f));
    }

    [Fact]
    public void Rotation_slerps_at_constant_speed()
    {
        var channel = new RotationChannel(0, AnimationInterpolation.Linear, [0f, 1f],
            [Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI * 2 / 3)]);

        var half = channel.Sample(0.5f);
        var expected = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 3);
        Assert.True(MathF.Abs(Quaternion.Dot(half, expected)) > 1 - Tolerance);
    }

    [Fact]
    public void Cubic_spline_with_zero_tangents_eases_through_the_midpoint()
    {
        var zero = Vector3.Zero;
        var channel = new VectorChannel(0, AnimationPath.Translation, AnimationInterpolation.CubicSpline, [0f, 1f],
            [zero, zero, zero, zero, Vector3.UnitX, zero]);

        AssertNear(new Vector3(0.5f, 0, 0), channel.Sample(0.5f));
        AssertNear(Vector3.UnitX, channel.Sample(1f));
    }

    [Fact]
    public void Cubic_spline_scales_tangents_by_the_key_span()
    {
        // Equal end values with an out-tangent of 1 per second over a 2 second span.
        var channel = new VectorChannel(0, AnimationPath.Translation, AnimationInterpolation.CubicSpline, [0f, 2f],
            [Vector3.Zero, Vector3.Zero, Vector3.UnitX, Vector3.Zero, Vector3.Zero, Vector3.Zero]);

        // Hermite basis h10(0.5) = 0.125, times tangent 1 and span 2.
        AssertNear(new Vector3(0.25f, 0, 0), channel.Sample(1f));
    }

    [Fact]
    public void Importer_reads_step_translation_channel()
    {
        var root = ModelRoot.CreateModel();
        var node = root.UseScene("scene").CreateNode("mover");
        var clip = root.CreateAnimation("move");
        clip.CreateTranslationChannel(node, new Dictionary<float, Vector3> { [0f] = Vector3.Zero, [2f] = Vector3.UnitY }, linear: false);

        var model = GltfImporter.Import(root, "step");

        var channel = Assert.IsType<VectorChannel>(Assert.Single(model.Animations[0].Channels));
        Assert.Equal(AnimationPath.Translation, channel.Path);
        Assert.Equal(AnimationInterpolation.Step, channel.Interpolation);
        Assert.Equal([Vector3.Zero, Vector3.UnitY], channel.Values);
        Assert.Equal(2f, model.Animations[0].Duration);
    }
}
