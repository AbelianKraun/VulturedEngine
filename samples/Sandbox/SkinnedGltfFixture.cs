using System.Numerics;
using System.Runtime.InteropServices;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;

namespace Vultured;

internal static class SkinnedGltfFixture
{
    public static ImportedModel Import()
    {
        using var stream = new MemoryStream(Glb());
        return GltfImporter.Import(stream, "Two-joint ribbon");
    }

    public static byte[] Glb(bool includeMorph = false)
    {
        var model = ModelRoot.CreateModel();
        var scene = model.UseScene("Skinning");
        var root = scene.CreateNode("Base");
        var tip = root.CreateNode("Tip");
        tip.LocalMatrix = Matrix4x4.CreateTranslation(0, 1, 0);
        var skin = model.CreateSkin("Two joints");
        skin.BindJoints(Matrix4x4.Identity, root, tip);

        var mesh = model.CreateMesh("Ribbon");
        var primitive = mesh.CreatePrimitive();
        var node = scene.CreateNode("Ribbon");
        node.Mesh = mesh;
        node.Skin = skin;

        float[] positions =
        [
            -0.3f, 0, -0.105f, 0.3f, 0, 0.105f,
            -0.3f, 1, -0.105f, 0.3f, 1, 0.105f,
            -0.3f, 2, -0.105f, 0.3f, 2, 0.105f,
        ];
        primitive.SetVertexAccessor("POSITION", Attribute<float>(positions, 6, DimensionType.VEC3, EncodingType.FLOAT));
        primitive.SetVertexAccessor("TEXCOORD_0",
            Attribute<float>([0, 1, 1, 1, 0, .5f, 1, .5f, 0, 0, 1, 0], 6, DimensionType.VEC2, EncodingType.FLOAT));
        primitive.SetVertexAccessor("JOINTS_0", Attribute<ushort>(
            [0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0],
            6, DimensionType.VEC4, EncodingType.UNSIGNED_SHORT));
        primitive.SetVertexAccessor("WEIGHTS_0", Attribute<byte>(
            [255, 0, 0, 0, 255, 0, 0, 0, 96, 159, 0, 0, 96, 159, 0, 0, 255, 0, 0, 0, 255, 0, 0, 0],
            6, DimensionType.VEC4, EncodingType.UNSIGNED_BYTE, normalized: true));
        primitive.IndexAccessor = Attribute<ushort>([0, 1, 2, 1, 3, 2, 2, 3, 4, 3, 5, 4],
            12, DimensionType.SCALAR, EncodingType.UNSIGNED_SHORT, indices: true);

        var clip = model.CreateAnimation("Bend");
        clip.CreateRotationChannel(tip, new Dictionary<float, Quaternion>
        {
            [0] = Quaternion.Identity,
            [1] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.3f),
        });
        clip.CreateScaleChannel(tip, new Dictionary<float, Vector3> { [0] = Vector3.One, [1] = new(0.7f, 1.5f, 0.8f) });

        if (includeMorph)
        {
            primitive.SetMorphTargetAccessors(0, new Dictionary<string, Accessor>
            {
                ["POSITION"] = Attribute<float>(Enumerable.Repeat(new[] { 0.1f, 0, 0 }, 6).SelectMany(delta => delta).ToArray(),
                    6, DimensionType.VEC3, EncodingType.FLOAT),
            });
            mesh.SetMorphWeights([0.25f]);
            clip.CreateMorphChannel(node, new Dictionary<float, float[]> { [0] = [0.25f], [1] = [1] }, 1, true);
        }
        return model.WriteGLB().ToArray();

        Accessor Attribute<T>(ReadOnlySpan<T> data, int count, DimensionType dimension, EncodingType encoding,
            bool normalized = false, bool indices = false) where T : unmanaged
        {
            var view = model.UseBufferView(MemoryMarshal.AsBytes(data).ToArray(),
                target: indices ? BufferMode.ELEMENT_ARRAY_BUFFER : BufferMode.ARRAY_BUFFER);
            var accessor = model.CreateAccessor();
            accessor.SetData(view, 0, count, new AttributeFormat(dimension, encoding, normalized));
            return accessor;
        }
    }
}
