using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>What the skinning shader needs to blend the targets of a mesh: their offsets, and the vertices of a mesh without a skin.</summary>
internal sealed class MorphBuffers : IDisposable
{
    private readonly GpuBuffer? _ownVertices;

    public MorphBuffers(GraphicsDevice gd, Mesh mesh, MorphGeometry geometry)
    {
        (Geometry, Version) = (geometry, mesh.VertexVersion);
        // Without a skin every vertex follows one joint, which stands still.
        if (mesh.Skin is null)
        {
            var vertices = CollectionsMarshal.AsSpan(mesh.Source!.Vertices);
            var weights = new SkinWeights[vertices.Length];
            Array.Fill(weights, new SkinWeights(0, 0, 0, 0, Vector4.UnitX));
            _ownVertices = GpuBuffer.CreateWithData<SkinSourceVertex>(gd, SkinSourceVertex.Pack(vertices, weights), BufferUsageFlags.StorageBufferBit, "Morph vertices");
        }
        Vertices = _ownVertices ?? mesh.Skin!.Source;
        Offsets = GpuBuffer.CreateWithData<float>(gd, geometry.PackOffsets(), BufferUsageFlags.StorageBufferBit, "Morph offsets");
    }

    public MorphGeometry Geometry { get; }
    public long Version { get; }
    public GpuBuffer Vertices { get; }
    public GpuBuffer Offsets { get; }

    public void Dispose()
    {
        _ownVertices?.Dispose();
        Offsets.Dispose();
    }
}
