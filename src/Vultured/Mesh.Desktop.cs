using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>The Vulkan half of <see cref="Mesh"/>: its GPU buffers, one static copy or one copy per frame in flight.</summary>
public sealed partial class Mesh
{
    private sealed class FrameCopy
    {
        public GpuBuffer? Vertices;
        public GpuBuffer? Indices;
        public long Version = -1;
    }

    private GpuBuffer? _vertices;
    private GpuBuffer? _indices;
    private FrameCopy[]? _frames;

    /// <summary>The GPU vertices of a static mesh, uploaded on first use. A dynamic mesh has one copy per frame in flight instead.</summary>
    public GpuBuffer Vertices => StaticBuffers().Vertices;

    /// <summary>The GPU indices of a static mesh, uploaded on first use.</summary>
    public GpuBuffer Indices => StaticBuffers().Indices;

    private ulong? _bakeHash;
    internal ulong BakeHash => _bakeHash ??= Source is { } source ? BakeMesh.Hash(source) : 0;

    internal SkinGeometry? Skin { get; }
    private MorphBuffers? _morphBuffers;

    /// <summary>The GPU side of <see cref="Morphs"/>, uploaded when a frame first blends them and again after an edit.</summary>
    internal MorphBuffers MorphBuffers()
    {
        if (_morphBuffers is { } known && known.Version == _version && ReferenceEquals(known.Geometry, Morphs)) return known;
        _morphBuffers?.Dispose();
        return _morphBuffers = new(Device(), this, Morphs!);
    }

    /// <summary>Set by tests, which have no GPU for <see cref="Skin"/>.</summary>
    internal SkinBounds? SkinBounds { get => field ?? Skin?.Bounds; set; }
    internal ulong SortKey => (_vertices ?? _frames?[0].Vertices)?.Handle.Handle ?? 0;

    public Mesh(GraphicsDevice gd, ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices)
        : this(gd, vertices, indices, default) { }

    private Mesh(GraphicsDevice gd, ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices, ReadOnlySpan<SkinWeights> weights)
    {
        _gd = gd;
        Bounds = BoundingSphere.FromPoints(vertices);
        LocalBox = Aabb.FromVertices(vertices);
        Skin = weights.IsEmpty ? null : SkinGeometry.Upload(gd, vertices, weights);
        try
        {
            _vertices = GpuBuffer.CreateWithData(gd, vertices, BufferUsageFlags.VertexBufferBit | RayGeometry.Usage(gd));
            _indices = GpuBuffer.CreateWithData(gd, indices, BufferUsageFlags.IndexBufferBit | RayGeometry.Usage(gd));
        }
        catch
        {
            _vertices?.Dispose();
            Skin?.Source.Dispose();
            throw;
        }
        IndexCount = (uint)indices.Length;
        VertexCount = vertices.Length;
    }

    /// <summary>A read-only mesh over <paramref name="data"/>, uploaded now. The data is kept as <see cref="Source"/> for ray queries.</summary>
    public static Mesh Create(GraphicsDevice gd, MeshData data) => Create(gd, data, null);

    /// <param name="morphWeights">What the file gives the morph targets where nothing else does.</param>
    internal static Mesh Create(GraphicsDevice gd, MeshData data, IReadOnlyList<float>? morphWeights) =>
        new(gd, CollectionsMarshal.AsSpan(data.Vertices), WithLods(data),
            CollectionsMarshal.AsSpan(data.SkinWeights)) { Source = data, IndexCount = (uint)data.Indices.Count, Lods = data.Lods, Morphs = MorphGeometry.Create(data.Vertices.Count, data.MorphTargets, morphWeights) };

    partial void GeometryChanged() => _bakeHash = null;

    partial void ReleaseStaticCopy()
    {
        _vertices?.Dispose();
        _indices?.Dispose();
        (_vertices, _indices) = (null, null);
    }

    private (GpuBuffer Vertices, GpuBuffer Indices) StaticBuffers()
    {
        if (Usage == MeshUsage.Dynamic)
            throw new InvalidOperationException("A dynamic mesh has one GPU copy per frame in flight; the renderer picks it.");
        if (_uploadedVersion != _version)
        {
            var gd = Device();
            var data = Source!;
            // Vulkan has no empty buffers: an empty mesh uploads one unused element.
            ReadOnlySpan<Vertex> vertices = data.Vertices.Count == 0 ? [default] : CollectionsMarshal.AsSpan(data.Vertices);
            var indices = data.Indices.Count == 0 ? [0u] : WithLods(data);
            var (oldVertices, oldIndices) = (_vertices, _indices);
            _vertices = GpuBuffer.CreateWithData(gd, vertices, BufferUsageFlags.VertexBufferBit | RayGeometry.Usage(gd), "Editable vertices");
            _indices = GpuBuffer.CreateWithData(gd, indices, BufferUsageFlags.IndexBufferBit | RayGeometry.Usage(gd), "Editable indices");
            oldVertices?.Dispose();
            oldIndices?.Dispose();
            _uploadedVersion = _version;
        }
        return (_vertices!, _indices!);
    }

    private GraphicsDevice Device() => _gd ?? throw new InvalidOperationException("This mesh was created without a graphics device.");

    /// <summary>The vertex buffer to bind for frame slot <paramref name="frameSlot"/>, refreshed if it is behind. Call only after that slot's fence wait.</summary>
    internal GpuBuffer VertexBufferFor(int frameSlot) => BuffersFor(frameSlot).Vertices;

    /// <summary>The index buffer that matches <see cref="VertexBufferFor"/> and <see cref="IndexCount"/> in that slot.</summary>
    internal GpuBuffer IndexBufferFor(int frameSlot) => BuffersFor(frameSlot).Indices;

    private (GpuBuffer Vertices, GpuBuffer Indices) BuffersFor(int frameSlot)
    {
        if (Usage == MeshUsage.Static) return StaticBuffers();
        var frame = (_frames ??= Enumerable.Range(0, Renderer.FramesInFlight).Select(_ => new FrameCopy()).ToArray())[frameSlot];
        if (frame.Version != _version)
        {
            var gd = Device();
            var data = Source!;
            Write(gd, ref frame.Vertices, CollectionsMarshal.AsSpan(data.Vertices), BufferUsageFlags.VertexBufferBit, "Dynamic vertices");
            Write(gd, ref frame.Indices, WithLods(data), BufferUsageFlags.IndexBufferBit, "Dynamic indices");
            frame.Version = _version;
        }
        return (frame.Vertices!, frame.Indices!);
    }

    /// <summary>Copies <paramref name="items"/> into a host-visible buffer, replacing it only when it is too small.</summary>
    private static void Write<T>(GraphicsDevice gd, ref GpuBuffer? buffer, ReadOnlySpan<T> items, BufferUsageFlags usage, string name)
        where T : unmanaged
    {
        var bytes = (ulong)MemoryMarshal.AsBytes(items).Length;
        if (buffer is null || buffer.Size < bytes)
        {
            // Doubling keeps a growing mesh from reallocating every frame; the slot's last frame has finished, so the
            // old buffer can go now.
            var size = Math.Max(Math.Max(bytes, 2 * (buffer?.Size ?? 0)), 256);
            buffer?.Dispose();
            buffer = new GpuBuffer(gd, size, usage | RayGeometry.Usage(gd),
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, name);
        }
        buffer.Write(items);
    }

    internal void Host(GraphicsDevice gd) => _gd = gd;

    /// <summary>Frees the GPU copy. Drawing the mesh uploads it again.</summary>
    internal void ReleaseCopies()
    {
        FreeBuffers();
        (_vertices, _indices, _frames, _uploadedVersion) = (null, null, null, -1);
    }

    public void Dispose()
    {
        // The renderer also lets go of a hosted mesh, a frame after its component did.
        if (IsHosted) ReleaseCopies();
        else FreeBuffers();
    }

    private void FreeBuffers()
    {
        _vertices?.Dispose();
        _indices?.Dispose();
        foreach (var frame in _frames ?? [])
        {
            frame.Vertices?.Dispose();
            frame.Indices?.Dispose();
        }
        Skin?.Source.Dispose();
        _morphBuffers?.Dispose();
        _morphBuffers = null;
    }
}
