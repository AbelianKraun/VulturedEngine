using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured.Tests;

public class GpuSkinningTests
{
    [Fact]
    public void Glb_imports_indices_and_normalized_integer_weights()
    {
        var data = SkinnedGltfFixture.Import();
        var mesh = data.Meshes[0].Primitives[0].Data;

        Assert.Equal(0, data.Nodes.Single(n => n.Name == "Ribbon").Skin);
        Assert.Equal(6, mesh.SkinWeights.Count);
        Assert.Equal(new SkinWeights(1, 0, 0, 0, Vector4.UnitX), mesh.SkinWeights[5]);
        var mixed = mesh.SkinWeights[2];
        Assert.Equal((ushort)1, mixed.J1);
        Assert.Equal(96f / 255, mixed.Weights.X, 6);
        Assert.Equal(159f / 255, mixed.Weights.Y, 6);
    }

    [Fact]
    public void Vertex_packing_matches_std430_and_skips_unused_joint_indices()
    {
        var vertex = new Vertex(new(1, 2, 3), new(4, 5, 6), new(7, 8), new(9, 10, 11, -1)) { Color = new(1, 0, 1, 0.2f) };
        var packed = SkinSourceVertex.Pack([vertex], [new(5, 9, ushort.MaxValue, 0, new(2, 6, 0, 0))]);
        Assert.Equal(52, Marshal.SizeOf<Vertex>());
        Assert.Equal(84, Marshal.SizeOf<SkinSourceVertex>());
        var bytes = MemoryMarshal.AsBytes(packed.AsSpan());
        Assert.Equal(new Vector4(1, 2, 3, 4), MemoryMarshal.Read<Vector4>(bytes));
        Assert.Equal(new Vector4(5, 6, 7, 8), MemoryMarshal.Read<Vector4>(bytes[16..]));
        Assert.Equal(vertex.Tangent, MemoryMarshal.Read<Vector4>(bytes[32..]));
        Assert.Equal([0, 255, 0, 204], bytes[48..52].ToArray());
        Assert.Equal([5u, 9u, 0u, 0u], MemoryMarshal.Cast<byte, uint>(bytes[52..68]).ToArray());
        Assert.Equal(new Vector4(.25f, .75f, 0, 0), MemoryMarshal.Read<Vector4>(bytes[68..]));
        Assert.Throws<ArgumentOutOfRangeException>(() => SkinSourceVertex.Pack([vertex], [new(256, 0, 0, 0, Vector4.UnitX)]));
        Assert.Throws<ArgumentException>(() => SkinSourceVertex.Pack([vertex], [new(0, 0, 0, 0, Vector4.Zero)]));
    }

    [Fact]
    public void Palettes_pack_distinct_poses_once_with_glsl_column_layout()
    {
        var model = SkinnedGltfFixture.Import();
        var skeleton = new Skeleton(model, 0);
        var rest = new SkinPose(skeleton);
        var bent = new SkinPose(skeleton);
        bent.Sample(model.Animations[0], .75f);
        var packing = new SkinFramePacking(16);

        Assert.Equal(0, packing.AddPose(rest));
        var paletteStart = packing.AddPose(bent);
        Assert.Equal(2, paletteStart);
        Assert.Equal(0, packing.AddPose(rest));
        var destination = new Matrix4x4[packing.JointCount];
        packing.WritePalettes(destination);

        Assert.Equal(4, destination.Length);
        Assert.Equal(rest.JointMatrices.ToArray(), destination[..2]);
        Assert.Equal(bent.JointMatrices.ToArray(), destination[2..]);
        var point = new Vector3(.3f, 2, .105f);
        var columns = MemoryMarshal.Cast<Matrix4x4, Vector4>(destination.AsSpan());
        Near(Vector3.Transform(point, bent.JointMatrices[1]), GlTransform(columns, paletteStart + 1, new Vector4(point, 1)));
        packing.Clear();
        Assert.Equal(0, packing.AddPose(bent));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(.37f)]
    [InlineData(1)]
    public void Shader_formula_agrees_with_cpu_reference_for_position_normal_and_tangent(float seconds)
    {
        var (model, pose, vertices) = Load();
        pose.Sample(model.Animations[0], seconds, loop: false);
        var joints = pose.JointMatrices;
        foreach (var vertex in vertices)
        {
            var position = vertex.Vertex.Position;
            var reference = ReferencePosition(position, vertex, joints);
            var matrix = joints[(int)vertex.J0] * vertex.Weights.X + joints[(int)vertex.J1] * vertex.Weights.Y
                       + joints[(int)vertex.J2] * vertex.Weights.Z + joints[(int)vertex.J3] * vertex.Weights.W;
            Assert.True(Matrix4x4.Invert(matrix, out var inverse));

            var palette = MemoryMarshal.Cast<Matrix4x4, Vector4>(joints);
            var a = BlendColumn(palette, vertex, 0);
            var b = BlendColumn(palette, vertex, 1);
            var c = BlendColumn(palette, vertex, 2);
            var d = BlendColumn(palette, vertex, 3);
            Near(reference, a * position.X + b * position.Y + c * position.Z + d);
            var n = vertex.Vertex.Normal;
            var orientation = MathF.Sign(Vector3.Dot(a, Vector3.Cross(b, c)));
            var glNormal = Vector3.Normalize(orientation *
                (n.X * Vector3.Cross(b, c) + n.Y * Vector3.Cross(c, a) + n.Z * Vector3.Cross(a, b)));
            var cpuNormal = Vector3.Normalize(Vector3.TransformNormal(n, Matrix4x4.Transpose(inverse)));
            Near(cpuNormal, glNormal);
            var tangent = Xyz(vertex.Vertex.Tangent);
            var linearTangent = a * tangent.X + b * tangent.Y + c * tangent.Z;
            var glTangent = Vector3.Normalize(linearTangent - glNormal * Vector3.Dot(glNormal, linearTangent));
            Near(Vector3.Normalize(Vector3.TransformNormal(tangent, matrix)), glTangent);
            Assert.True(MathF.Abs(Vector3.Dot(glNormal, glTangent)) < 1e-5f);
        }
    }

    [Fact]
    public void Joint_spheres_enclose_every_skinned_vertex_across_the_clip_with_world_shear()
    {
        var (model, pose, vertices) = Load();
        var bounds = new SkinBounds(vertices);
        var world = Matrix4x4.CreateRotationX(.6f) * Matrix4x4.CreateScale(1.7f, .3f, 2.4f);
        world.Translation = new Vector3(3, -1, 5);
        Assert.Equal(2, bounds.RequiredJoints);
        Assert.Throws<ArgumentException>(() => bounds.Evaluate([Matrix4x4.Identity], world));
        for (var frame = 0; frame <= 120; frame++)
        {
            pose.Sample(model.Animations[0], frame / 120f, loop: false);
            var joints = pose.JointMatrices;
            var sphere = bounds.Evaluate(joints, world);
            foreach (var vertex in vertices)
            {
                var skinned = ReferencePosition(vertex.Vertex.Position, vertex, joints);
                Assert.True(Vector3.Distance(Vector3.Transform(skinned, world), sphere.Center) <= sphere.Radius);
            }
        }
    }

    private static (ImportedModel Model, SkinPose Pose, SkinSourceVertex[] Vertices) Load()
    {
        var model = SkinnedGltfFixture.Import();
        var mesh = model.Meshes[0].Primitives[0].Data;
        return (model, new SkinPose(new Skeleton(model, 0)), SkinSourceVertex.Pack(
            CollectionsMarshal.AsSpan(mesh.Vertices), CollectionsMarshal.AsSpan(mesh.SkinWeights)));
    }

    private static Vector3 GlTransform(ReadOnlySpan<Vector4> columns, int joint, Vector4 value)
    {
        var start = joint * 4;
        return Xyz(columns[start] * value.X + columns[start + 1] * value.Y
                 + columns[start + 2] * value.Z + columns[start + 3] * value.W);
    }

    private static Vector3 BlendColumn(ReadOnlySpan<Vector4> palette, SkinSourceVertex vertex, int column) =>
        Xyz(palette[(int)vertex.J0 * 4 + column] * vertex.Weights.X
          + palette[(int)vertex.J1 * 4 + column] * vertex.Weights.Y
          + palette[(int)vertex.J2 * 4 + column] * vertex.Weights.Z
          + palette[(int)vertex.J3 * 4 + column] * vertex.Weights.W);

    private static Vector3 ReferencePosition(Vector3 position, SkinSourceVertex vertex, ReadOnlySpan<Matrix4x4> joints) =>
        Vector3.Transform(position, joints[(int)vertex.J0]) * vertex.Weights.X
      + Vector3.Transform(position, joints[(int)vertex.J1]) * vertex.Weights.Y
      + Vector3.Transform(position, joints[(int)vertex.J2]) * vertex.Weights.Z
      + Vector3.Transform(position, joints[(int)vertex.J3]) * vertex.Weights.W;

    private static Vector3 Xyz(Vector4 value) => new(value.X, value.Y, value.Z);

    private static void Near(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 1e-5f, $"Expected {expected}, got {actual}");
}
