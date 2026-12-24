namespace Vultured;

/// <summary>The values of one attribute, with the value that each point has.</summary>
/// <param name="Id">What the extension's attribute list refers to.</param>
/// <param name="Values">Its components one after the other. Integers keep their value: every type of glTF fits.</param>
internal sealed record DracoAttribute(int Id, int Components, double[] Values, int[] ValueOfPoint);

/// <summary>
/// Decodes the triangle meshes of KHR_draco_mesh_compression: bitstream 2.2, which encoders have written since 2018. The format is
/// that of the Draco bitstream specification.
/// </summary>
internal sealed class DracoMesh
{
    private const int MeshGeometry = 1;
    private const int MetadataFlag = 0x8000;

    public int[] Indices { get; private set; } = [];
    public int PointCount { get; private set; }
    public IReadOnlyList<DracoAttribute> Attributes { get; private set; } = [];

    public static DracoMesh Decode(ReadOnlyMemory<byte> data)
    {
        var reader = new DracoReader(data);
        if (!reader.Take(5).Span.SequenceEqual("DRACO"u8)) throw DracoReader.Invalid();
        var (major, minor, geometry, method) = (reader.Byte(), reader.Byte(), reader.Byte(), reader.Byte());
        if ((major, minor) != (2, 2)) throw new NotSupportedException($"The file has Draco data of version {major}.{minor}. Vultured reads version 2.2: compress it again with a current encoder.");
        if (geometry != MeshGeometry) throw new NotSupportedException("The file has a Draco point cloud, which is not drawn.");
        if (method > 1) throw DracoReader.Invalid();
        var flags = reader.Byte() | reader.Byte() << 8;
        if ((flags & MetadataFlag) != 0)
        {
            for (var left = reader.Count(); left > 0; left--)
            {
                reader.Count();
                SkipMetadata(reader, 0);
            }
            SkipMetadata(reader, 0);
        }
        var mesh = new DracoMesh();
        var edgebreaker = method == 1 ? new DracoEdgebreaker(reader) : null;
        if (edgebreaker is not null) (mesh.Indices, mesh.PointCount) = edgebreaker.AssignPoints();
        else mesh.ReadIndices(reader);
        mesh.Attributes = new DracoAttributes(reader, mesh.Indices, mesh.PointCount, edgebreaker).Decode();
        foreach (var index in mesh.Indices)
            if ((uint)index >= (uint)mesh.PointCount) throw DracoReader.Invalid();
        return mesh;
    }

    private static void SkipMetadata(DracoReader reader, int depth)
    {
        if (depth > 32) throw DracoReader.Invalid();
        for (var left = reader.Count(); left > 0; left--)
        {
            reader.Take(reader.Byte());
            reader.Take(reader.Count());
        }
        for (var left = reader.Count(); left > 0; left--)
        {
            reader.Take(reader.Byte());
            SkipMetadata(reader, depth + 1);
        }
    }

    /// <summary>The indices of a mesh that keeps the order of its triangles and vertices.</summary>
    private void ReadIndices(DracoReader reader)
    {
        var count = reader.Count(int.MaxValue / 48) * 3;
        PointCount = reader.Count();
        var compressed = reader.Byte() == 0;
        if (compressed)
        {
            Indices = reader.Symbols(count, 1);
            var last = 0;
            foreach (ref var index in Indices.AsSpan()) index = last += (index & 1) != 0 ? -(index >> 1) : index >> 1;
            return;
        }
        if (count > reader.Left) throw DracoReader.Invalid();
        Indices = new int[count];
        foreach (ref var index in Indices.AsSpan())
            index = PointCount < 1 << 8 ? reader.Byte() : PointCount < 1 << 16 ? reader.Byte() | reader.Byte() << 8 : PointCount < 1 << 21 ? reader.Count() : reader.Int();
    }
}
