using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// Indexed triangle list on the GPU. Front faces wind counter-clockwise. A mesh made with
/// <see cref="CreateDynamic"/> takes new vertex data every frame through <see cref="UpdateVertices"/>.
/// </summary>
public sealed class Mesh : IDisposable
{
    // Dynamic meshes only: one host-visible copy per frame in flight, the latest data, and which version each copy holds.
    private readonly GpuBuffer[]? _frameVertices;
    private readonly Vertex[]? _latest;
    private readonly long[]? _uploadedVersion;
    private long _version;

    /// <summary>The vertex buffer. For a dynamic mesh, the copy of the first frame in flight.</summary>
    public GpuBuffer Vertices { get; }
    public GpuBuffer Indices { get; }
    public uint IndexCount { get; }
    public int VertexCount { get; }

    /// <summary>Sphere enclosing the mesh in its own space, used for culling.</summary>
    public BoundingSphere Bounds { get; private set; }

    internal long VertexVersion => _version;

    public bool IsDynamic => _latest is not null;

    /// <summary>Box enclosing the mesh in its own space, used by scene ray queries.</summary>
    public Aabb LocalBox { get; private set; }

    /// <summary>The CPU geometry this mesh was created from by <see cref="Create"/>, kept for ray queries; null for meshes made from raw spans.</summary>
    public MeshData? Source { get; private init; }
    private ulong? _bakeHash;
    internal ulong BakeHash => _bakeHash ??= Source is { } source ? BakeMesh.Hash(source) : 0;

    internal SkinGeometry? Skin { get; }
    internal ulong SortKey => Vertices.Handle.Handle;

    public Mesh(GraphicsDevice gd, ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices)
        : this(gd, vertices, indices, default) { }

    private Mesh(GraphicsDevice gd, ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices, ReadOnlySpan<SkinWeights> weights)
    {
        Bounds = BoundingSphere.FromPoints(vertices);
        LocalBox = Aabb.FromVertices(vertices);
        Skin = weights.IsEmpty ? null : SkinGeometry.Upload(gd, vertices, weights);
        try
        {
            Vertices = GpuBuffer.CreateWithData(gd, vertices, BufferUsageFlags.VertexBufferBit | RayGeometry.Usage(gd));
            Indices = GpuBuffer.CreateWithData(gd, indices, BufferUsageFlags.IndexBufferBit | RayGeometry.Usage(gd));
        }
        catch
        {
            Vertices?.Dispose();
            Skin?.Source.Dispose();
            throw;
        }
        IndexCount = (uint)indices.Length;
        VertexCount = vertices.Length;
    }

    /// <param name="vertices">Becomes the mesh's own copy of the latest data.</param>
    private Mesh(GraphicsDevice gd, Vertex[] vertices, ReadOnlySpan<uint> indices)
    {
        Bounds = BoundingSphere.FromPoints(vertices);
        LocalBox = Aabb.FromVertices(vertices);
        _latest = vertices;
        _uploadedVersion = new long[Renderer.FramesInFlight];
        _frameVertices = new GpuBuffer[Renderer.FramesInFlight];
        var size = (ulong)MemoryMarshal.AsBytes(vertices.AsSpan()).Length;
        try
        {
            for (var i = 0; i < _frameVertices.Length; i++)
            {
                _frameVertices[i] = new GpuBuffer(gd, size, BufferUsageFlags.VertexBufferBit | RayGeometry.Usage(gd),
                    MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "Dynamic vertices");
                _frameVertices[i].Write<Vertex>(_latest);
            }
            Indices = GpuBuffer.CreateWithData(gd, indices, BufferUsageFlags.IndexBufferBit | RayGeometry.Usage(gd));
        }
        catch
        {
            foreach (var buffer in _frameVertices) buffer?.Dispose();
            throw;
        }
        Vertices = _frameVertices[0];
        IndexCount = (uint)indices.Length;
        VertexCount = vertices.Length;
    }

    public static Mesh Create(GraphicsDevice gd, MeshData data) =>
        new(gd, CollectionsMarshal.AsSpan(data.Vertices), CollectionsMarshal.AsSpan(data.Indices),
            CollectionsMarshal.AsSpan(data.SkinWeights)) { Source = data };

    /// <summary>
    /// A mesh whose vertices change every frame (cloth, soft bodies). The indices are fixed. Each frame in flight
    /// reads its own persistently mapped copy, so an update never races the GPU.
    /// </summary>
    public static Mesh CreateDynamic(GraphicsDevice gd, ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices)
    {
        if (vertices.IsEmpty) throw new ArgumentException("At least one vertex is required.", nameof(vertices));
        if (indices.IsEmpty) throw new ArgumentException("At least one triangle is required.", nameof(indices));
        return new Mesh(gd, vertices.ToArray(), indices);
    }

    public static Mesh CreateDynamic(GraphicsDevice gd, MeshData data) =>
        CreateDynamic(gd, CollectionsMarshal.AsSpan(data.Vertices), CollectionsMarshal.AsSpan(data.Indices));

    /// <summary>
    /// Replaces every vertex of a dynamic mesh. Frames drawn from now on show the new data; the copy to the GPU
    /// happens when a frame draws the mesh, after that frame's previous use of its buffer has finished.
    /// </summary>
    public void UpdateVertices(ReadOnlySpan<Vertex> vertices)
    {
        if (_latest is null) throw new InvalidOperationException("Only a mesh made with Mesh.CreateDynamic can change its vertices.");
        if (vertices.Length != _latest.Length)
            throw new ArgumentException($"Expected {_latest.Length} vertices, got {vertices.Length}.", nameof(vertices));
        vertices.CopyTo(_latest);
        Bounds = BoundingSphere.FromPoints(vertices);
        LocalBox = Aabb.FromVertices(vertices);
        _version++;
    }

    /// <summary>The buffer to bind for frame slot <paramref name="frameSlot"/>, refreshed if it is behind. Call only after that slot's fence wait.</summary>
    internal GpuBuffer VertexBufferFor(int frameSlot)
    {
        if (_frameVertices is null) return Vertices;
        if (_uploadedVersion![frameSlot] != _version)
        {
            _frameVertices[frameSlot].Write<Vertex>(_latest);
            _uploadedVersion[frameSlot] = _version;
        }
        return _frameVertices[frameSlot];
    }

    public void Dispose()
    {
        if (_frameVertices is not null)
            foreach (var buffer in _frameVertices) buffer.Dispose();
        else
            Vertices.Dispose();
        Indices.Dispose();
        Skin?.Source.Dispose();
    }
}
