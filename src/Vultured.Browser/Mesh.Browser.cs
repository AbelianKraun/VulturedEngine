using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// The browser half of <see cref="Mesh"/>. The geometry stays on the CPU; the player uploads it to WebGPU when a frame
/// first draws it and again, once per frame, after each edit. A mesh resolved from a Mesh Renderer key carries the key,
/// and the player draws it as it draws the key.
/// </summary>
public sealed partial class Mesh
{
    private readonly MeshData? _geometry;

    /// <summary>A read-only mesh over <paramref name="vertices"/> and <paramref name="indices"/>, as on desktop; it has no <see cref="Source"/>.</summary>
    public Mesh(GraphicsDevice gd, ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices)
        : this(gd, ToData(vertices, indices), source: false, assetKey: null) { }

    private Mesh(GraphicsDevice? gd, MeshData data, bool source, string? assetKey, IReadOnlyList<float>? morphWeights = null)
    {
        Morphs = MorphGeometry.Create(data.Vertices.Count, data.MorphTargets, morphWeights);
        _gd = gd;
        _geometry = data;
        if (source) Source = data;
        AssetKey = assetKey;
        var vertices = CollectionsMarshal.AsSpan(data.Vertices);
        Bounds = BoundingSphere.FromPoints(vertices);
        LocalBox = vertices.IsEmpty ? default : Aabb.FromVertices(vertices);
        VertexCount = vertices.Length;
        IndexCount = (uint)data.Indices.Count;
        Lods = [.. data.Lods];
    }

    /// <summary>A read-only mesh over <paramref name="data"/>, kept as <see cref="Source"/> for ray queries, as on desktop.</summary>
    public static Mesh Create(GraphicsDevice gd, MeshData data) => new(gd, data, source: true, assetKey: null);

    /// <summary>The shared read-only mesh a Mesh Renderer key names, such as <c>builtin:Cube</c> or <c>glb:Models/crate.glb#0</c>.</summary>
    /// <param name="morphWeights">What the file gives the morph targets where nothing else does.</param>
    internal static Mesh FromKey(string key, MeshData data, IReadOnlyList<float>? morphWeights = null) =>
        new(GraphicsDevice.Browser, data, source: true, assetKey: key, morphWeights);

    /// <summary>The Mesh Renderer key this mesh was resolved from; null for a mesh a script made.</summary>
    internal string? AssetKey { get; }

    /// <summary>The geometry to upload: <see cref="Source"/>, or the spans of a raw mesh.</summary>
    internal MeshData Geometry => Source ?? _geometry!;

    /// <summary>Where the vertices of a skinned mesh can be in a pose, worked out when a ray first asks.</summary>
    internal SkinBounds? SkinBounds => field ??= Geometry is { Vertices.Count: > 0 } data && data.SkinWeights.Count == data.Vertices.Count
        ? new(SkinSourceVertex.Pack(CollectionsMarshal.AsSpan(data.Vertices), CollectionsMarshal.AsSpan(data.SkinWeights))) : null;

    internal bool IsDisposed { get; private set; }

    /// <summary>The player uploaded the current geometry. Edits after this count toward turning a static mesh dynamic, as on desktop.</summary>
    internal void Uploaded() => _uploadedVersion = _version;

    /// <summary>Stops drawing the mesh; the player frees its GPU copy at the end of the frame.</summary>
    public void Dispose() => IsDisposed = true;
}
