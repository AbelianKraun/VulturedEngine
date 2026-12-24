using System.Numerics;
using System.Runtime.InteropServices;
using SharpGLTF.Memory;
using SharpGLTF.Schema2;

namespace Vultured;

/// <summary>Writes CPU geometry as a self-contained binary glTF with one node, one mesh and one primitive, which imports back as <c>glb:&lt;file&gt;#0</c>.</summary>
public static class MeshGlb
{
    public static byte[] Write(MeshData data, string name)
    {
        if (data.Indices.Count < 3) throw new ArgumentException("A mesh asset needs at least one triangle.", nameof(data));
        var vertices = CollectionsMarshal.AsSpan(data.Vertices);
        var model = ModelRoot.CreateModel();
        var mesh = model.CreateMesh(name);
        var primitive = mesh.CreatePrimitive();
        model.UseScene(name).CreateNode(name).Mesh = mesh;

        var positions = new Vector3[vertices.Length];
        var normals = new Vector3[vertices.Length];
        var texCoords = new Vector2[vertices.Length];
        var tangents = new Vector4[vertices.Length];
        var validTangents = true;
        for (var i = 0; i < vertices.Length; i++)
        {
            ref readonly var vertex = ref vertices[i];
            positions[i] = vertex.Position;
            normals[i] = vertex.Normal.LengthSquared() > 1e-12f ? Vector3.Normalize(vertex.Normal) : Vector3.UnitY;
            texCoords[i] = vertex.TexCoord;
            var direction = new Vector3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z);
            validTangents &= direction.LengthSquared() > 1e-12f && MathF.Abs(vertex.Tangent.W) == 1;
            tangents[i] = validTangents ? new Vector4(Vector3.Normalize(direction), vertex.Tangent.W) : default;
        }

        var position = Accessor<Vector3>(positions, DimensionType.VEC3);
        position.UpdateBounds();
        primitive.SetVertexAccessor("POSITION", position);
        primitive.SetVertexAccessor("NORMAL", Accessor<Vector3>(normals, DimensionType.VEC3));
        primitive.SetVertexAccessor("TEXCOORD_0", Accessor<Vector2>(texCoords, DimensionType.VEC2));
        if (data.Vertices.Any(vertex => vertex.HasColor))
            primitive.SetVertexAccessor("COLOR_0", Accessor<Vector4>(data.Vertices.Select(vertex => vertex.Color).ToArray(), DimensionType.VEC4));
        // The importer derives tangents again when the file has none, so incomplete ones are left out.
        if (validTangents) primitive.SetVertexAccessor("TANGENT", Accessor<Vector4>(tangents, DimensionType.VEC4));
        primitive.IndexAccessor = Accessor<uint>(CollectionsMarshal.AsSpan(data.Indices), DimensionType.SCALAR,
            EncodingType.UNSIGNED_INT, indices: true);
        return model.WriteGLB().ToArray();

        Accessor Accessor<T>(ReadOnlySpan<T> items, DimensionType dimension, EncodingType encoding = EncodingType.FLOAT,
            bool indices = false) where T : unmanaged
        {
            var view = model.UseBufferView(MemoryMarshal.AsBytes(items).ToArray(),
                target: indices ? BufferMode.ELEMENT_ARRAY_BUFFER : BufferMode.ARRAY_BUFFER);
            var accessor = model.CreateAccessor();
            accessor.SetData(view, 0, items.Length, new AttributeFormat(dimension, encoding, false));
            return accessor;
        }
    }
}
