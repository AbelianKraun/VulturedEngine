using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>How often an editable mesh changes, which decides where its GPU copy lives.</summary>
public enum MeshUsage
{
    /// <summary>
    /// One copy in GPU memory, uploaded when the mesh is first drawn. Every later edit uploads a new copy and waits for
    /// the queue, so a static mesh edited on <see cref="Mesh.StaticEditsBeforeDynamic"/> separate frames turns dynamic.
    /// </summary>
    Static,

    /// <summary>
    /// Edited often (every frame, or while it grows). Each frame in flight reads its own host-visible copy, refreshed
    /// when that frame draws the mesh; the copies grow when the geometry outgrows them and never shrink.
    /// </summary>
    Dynamic,
}

/// <summary>
/// Indexed triangle list on the GPU. Front faces wind counter-clockwise. A mesh made with <see cref="CreateEditable(GraphicsDevice, MeshData, MeshUsage)"/>
/// (or <c>App.CreateMesh</c>) keeps its own CPU geometry in <see cref="Source"/> and can change its vertices, indices
/// and triangle count at any time; the GPU copy follows when a frame draws it.
/// </summary>
public sealed partial class Mesh : IDisposable
{
    /// <summary>Edits of a static mesh, each after its GPU copy was up to date, that turn it into a dynamic one.</summary>
    public const int StaticEditsBeforeDynamic = 3;

    private GraphicsDevice? _gd;
    private long _version;
    private long _uploadedVersion;
    private int _editsAfterUpload;

    // Editable meshes only: the edit buffer swapped with Source by Edit, and the indices of the last edit.
    private MeshData? _scratch;
    private uint[] _committedIndices = [];

    public uint IndexCount { get; private set; }
    public int VertexCount { get; private set; }

    /// <summary>Sphere enclosing the mesh in its own space, used for culling. Follows every edit.</summary>
    public BoundingSphere Bounds { get; private set; }

    /// <summary>Box enclosing the mesh in its own space, used by scene ray queries and the editor. Follows every edit.</summary>
    public Aabb LocalBox { get; private set; }

    /// <summary>Changes with every edit; consumers that cache GPU work on the geometry compare it.</summary>
    internal long VertexVersion => _version;

    /// <summary>Changes when the vertex count or the indices change, which needs a ray-tracing rebuild instead of a refit.</summary>
    internal long TopologyVersion { get; private set; }

    public MeshUsage Usage { get; private set; }
    public bool IsDynamic => Usage == MeshUsage.Dynamic;

    /// <summary>Whether scripts can change this mesh. Meshes loaded from assets are shared and read-only: copy one with <c>App.CreateMesh(mesh.Source)</c>.</summary>
    public bool IsEditable { get; }

    /// <summary>
    /// The CPU geometry: the asset data of an imported mesh, or the current geometry of an editable one. Treat it as
    /// read-only and change an editable mesh through its methods; an editable mesh may hand out a different instance
    /// after <see cref="Edit"/>. Null for meshes made from raw spans.
    /// </summary>
    public MeshData? Source { get; private set; }

    /// <param name="gd">Null keeps the mesh on the CPU (tests without a GPU); drawing it then throws.</param>
    internal Mesh(GraphicsDevice? gd, MeshData data, MeshUsage usage)
    {
        if (!Enum.IsDefined(usage)) throw new ArgumentOutOfRangeException(nameof(usage));
        if (data.SkinWeights.Count != 0) throw new ArgumentException("An editable mesh cannot be skinned.", nameof(data));
        Validate(CollectionsMarshal.AsSpan(data.Vertices).Length, CollectionsMarshal.AsSpan(data.Indices));
        _gd = gd;
        IsEditable = true;
        Usage = usage;
        _uploadedVersion = -1;
        var copy = new MeshData();
        copy.Vertices.AddRange(data.Vertices);
        copy.Indices.AddRange(data.Indices);
        Source = copy;
        Commit(indicesChanged: true);
    }

    /// <summary>
    /// A mesh scripts can change, starting from a copy of <paramref name="data"/>. It may start empty and grow. Nothing
    /// reaches the GPU until a frame draws it. The caller owns it; <c>App.CreateMesh</c> also releases it with the scene.
    /// </summary>
    public static Mesh CreateEditable(GraphicsDevice gd, MeshData data, MeshUsage usage = MeshUsage.Static) => new(gd, data, usage);

    /// <inheritdoc cref="CreateEditable(GraphicsDevice, MeshData, MeshUsage)"/>
    public static Mesh CreateEditable(GraphicsDevice gd, ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices,
        MeshUsage usage = MeshUsage.Static) => new(gd, ToData(vertices, indices), usage);

    /// <summary>
    /// An editable mesh of the engine that a component makes before anything draws it. The renderer gives it a device when it
    /// is first drawn and takes the GPU copy back when it is drawn no more.
    /// </summary>
    internal static Mesh CreateHosted(ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices, MeshUsage usage) =>
        new(null, ToData(vertices, indices), usage) { IsHosted = true };

    internal bool IsHosted { get; private init; }

    internal static MeshData ToData(ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices)
    {
        var data = new MeshData();
        data.Vertices.AddRange(vertices);
        data.Indices.AddRange(indices);
        return data;
    }

    /// <summary>Replaces the whole geometry. Any vertex and triangle counts, including none.</summary>
    public void SetGeometry(ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices)
    {
        var data = EditableData();
        Validate(vertices.Length, indices);
        Replace(data.Vertices, vertices);
        Replace(data.Indices, indices);
        Commit(indicesChanged: true);
    }

    /// <summary>
    /// Replaces the vertices and keeps the indices. The count may change as long as every index stays in range. With
    /// the same count only positions move, which ray tracing refits instead of rebuilding.
    /// </summary>
    public void SetVertices(ReadOnlySpan<Vertex> vertices)
    {
        var data = EditableData();
        Validate(vertices.Length, CollectionsMarshal.AsSpan(data.Indices));
        Replace(data.Vertices, vertices);
        Commit(indicesChanged: false);
    }

    /// <summary>Replaces the triangles and keeps the vertices.</summary>
    public void SetIndices(ReadOnlySpan<uint> indices)
    {
        var data = EditableData();
        Validate(data.Vertices.Count, indices);
        Replace(data.Indices, indices);
        Commit(indicesChanged: true);
    }

    /// <summary>
    /// Changes the geometry in place: <paramref name="edit"/> receives a copy of the current vertices and indices to
    /// add, remove or change, such as appending triangles. The result is checked and only then replaces the mesh, so a
    /// failed edit leaves the mesh as it was. Normals and tangents stay as written; see <see cref="RecalculateNormals"/>.
    /// </summary>
    public void Edit(Action<MeshData> edit)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var current = EditableData();
        var scratch = _scratch ??= new MeshData();
        Replace(scratch.Vertices, CollectionsMarshal.AsSpan(current.Vertices));
        Replace(scratch.Indices, CollectionsMarshal.AsSpan(current.Indices));
        scratch.SkinWeights.Clear();
        scratch.LightmapUvs = null;
        edit(scratch);
        if (scratch.SkinWeights.Count != 0) throw new ArgumentException("An editable mesh cannot be skinned.", nameof(edit));
        Validate(scratch.Vertices.Count, CollectionsMarshal.AsSpan(scratch.Indices));
        (Source, _scratch) = (scratch, current);
        Commit(indicesChanged: true);
    }

    /// <summary>Recomputes every normal as the area-weighted average of the faces around its vertex.</summary>
    public void RecalculateNormals()
    {
        EditableData().ComputeNormals();
        Commit(indicesChanged: false);
    }

    /// <summary>Recomputes every tangent from positions, normals and texture coordinates. Call after <see cref="RecalculateNormals"/>.</summary>
    public void RecalculateTangents()
    {
        EditableData().ComputeTangents();
        Commit(indicesChanged: false);
    }

    private MeshData EditableData() => IsEditable ? Source!
        : throw new InvalidOperationException("This mesh is read-only. Create an editable copy with App.CreateMesh(mesh.Source).");

    private static void Replace<T>(List<T> list, ReadOnlySpan<T> items)
    {
        list.Clear();
        list.AddRange(items);
    }

    private static void Validate(int vertexCount, ReadOnlySpan<uint> indices)
    {
        if (indices.Length % 3 != 0)
            throw new ArgumentException($"The index count must be a multiple of 3 (a triangle list), got {indices.Length}.", nameof(indices));
        foreach (var index in indices)
            if (index >= (uint)vertexCount)
                throw new ArgumentException($"Index {index} is out of range for {vertexCount} vertices.", nameof(indices));
    }

    /// <summary>Brings bounds, counts and versions in line with <see cref="Source"/> after an edit.</summary>
    private void Commit(bool indicesChanged)
    {
        var data = Source!;
        var vertices = CollectionsMarshal.AsSpan(data.Vertices);
        var indices = CollectionsMarshal.AsSpan(data.Indices);
        Bounds = BoundingSphere.FromPoints(vertices);
        LocalBox = vertices.IsEmpty ? default : Aabb.FromVertices(vertices);
        var topology = vertices.Length != VertexCount
            || indicesChanged && !indices.SequenceEqual(_committedIndices.AsSpan(0, (int)IndexCount));
        if (topology)
        {
            TopologyVersion++;
            if (_committedIndices.Length < indices.Length) _committedIndices = new uint[indices.Length];
            indices.CopyTo(_committedIndices);
        }
        VertexCount = vertices.Length;
        IndexCount = (uint)indices.Length;
        GeometryChanged();
        MeshBvh.Invalidate(data);
        if (Usage == MeshUsage.Static && _uploadedVersion == _version && ++_editsAfterUpload >= StaticEditsBeforeDynamic)
        {
            Usage = MeshUsage.Dynamic;
            ReleaseStaticCopy();
            Log.Info($"A static mesh ({VertexCount} vertices) was edited on {StaticEditsBeforeDynamic} frames and now uses the dynamic path.");
        }
        _version++;
    }

    /// <summary>Drops what the platform derived from the previous geometry.</summary>
    partial void GeometryChanged();

    /// <summary>The mesh turned dynamic: the platform frees its single static GPU copy.</summary>
    partial void ReleaseStaticCopy();
}
