using Silk.NET.Vulkan;

namespace Vultured;

internal sealed class SkinGeometry(GpuBuffer source, SkinBounds bounds, int vertexCount)
{
    public GpuBuffer Source { get; } = source;
    public SkinBounds Bounds { get; } = bounds;
    public int VertexCount { get; } = vertexCount;

    public static SkinGeometry Upload(GraphicsDevice gd, ReadOnlySpan<Vertex> vertices, ReadOnlySpan<SkinWeights> weights)
    {
        var source = SkinSourceVertex.Pack(vertices, weights);
        var bounds = new SkinBounds(source);
        var buffer = GpuBuffer.CreateWithData<SkinSourceVertex>(gd, source, BufferUsageFlags.StorageBufferBit, "Skin bind vertices");
        return new SkinGeometry(buffer, bounds, vertices.Length);
    }
}
