using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

/// <summary>
/// Meshes scripts made (<c>App.CreateMesh</c>, <see cref="Mesh.Create"/>) in the browser. Each gets one pair of WebGPU
/// buffers, shared by every scene that draws it, uploaded at its first draw. After an edit the first draw of the frame
/// writes the new geometry into the buffers, which grow by doubling when it no longer fits, so a mesh edited every frame
/// costs one upload a frame however many nodes draw it. At the end of each frame the player frees disposed meshes, and those
/// a component hosts, such as a cable's tube, once nothing drew them for a while: they have no owner to dispose them.
/// A mesh whose morph targets have a weight draws from buffers of its Mesh Renderer, which the CPU fills when a weight changes.
/// </summary>
internal sealed partial class WebGpuRenderer
{
    private sealed class GpuMesh(int id, long version)
    {
        public int Id { get; } = id;
        public long Version { get; set; } = version;
        /// <summary>Frames since something drew it.</summary>
        public int Idle { get; set; }
    }

    private static readonly Dictionary<Mesh, GpuMesh> ScriptMeshes = new(ReferenceEqualityComparer.Instance);
    private static readonly List<Mesh> ReleasedMeshes = [];
    private static readonly Dictionary<MorphState, (GpuMesh Gpu, long MeshVersion)> MorphedMeshes = new(ReferenceEqualityComparer.Instance);
    private static readonly List<MorphState> ReleasedMorphs = [];
    private const int HostedIdleFrames = 60;

    /// <summary>The WebGPU mesh of a script's <paramref name="mesh"/>, with its latest edit uploaded.</summary>
    private static int ScriptMesh(Mesh mesh)
    {
        if (!ScriptMeshes.TryGetValue(mesh, out var gpu))
        {
            ScriptMeshes[mesh] = gpu = new GpuMesh(Upload(mesh.Geometry), mesh.VertexVersion);
            mesh.Uploaded();
        }
        else if (gpu.Version != mesh.VertexVersion)
        {
            var (vertices, indices) = Pack(mesh.Geometry);
            UpdateMesh(gpu.Id, vertices, indices);
            gpu.Version = mesh.VertexVersion;
            mesh.Uploaded();
        }
        gpu.Idle = 0;
        return gpu.Id;
    }

    /// <summary>The WebGPU mesh of one renderer in the shape its morph targets give it now.</summary>
    private static int MorphedMesh(MorphState morph, long meshVersion, MeshData data)
    {
        if (!MorphedMeshes.TryGetValue(morph, out var drawn) || drawn.MeshVersion != meshVersion)
        {
            var (vertices, indices) = Pack(data, morph);
            var gpu = drawn.Gpu ?? new GpuMesh(AddMesh(vertices, indices), morph.Version);
            if (drawn.Gpu is not null) UpdateMesh(gpu.Id, vertices, indices);
            gpu.Version = morph.Version;
            MorphedMeshes[morph] = drawn = (gpu, meshVersion);
        }
        else if (drawn.Gpu.Version != morph.Version)
        {
            UpdateMeshVertices(drawn.Gpu.Id, PackVertices(data, morph));
            drawn.Gpu.Version = morph.Version;
        }
        drawn.Gpu.Idle = 0;
        return drawn.Gpu.Id;
    }

    private static Aabb Reached(Aabb box, MorphState? morph) =>
        morph is null ? box : new(box.Min - new System.Numerics.Vector3(morph.Reach), box.Max + new System.Numerics.Vector3(morph.Reach));

    /// <summary>Once a frame, after every pass: frees the GPU copies of disposed meshes and of hosted ones that are gone.</summary>
    private static void ReleaseDisposedMeshes()
    {
        foreach (var (mesh, gpu) in ScriptMeshes)
            if (++gpu.Idle > HostedIdleFrames && mesh.IsHosted || mesh.IsDisposed) ReleasedMeshes.Add(mesh);
        foreach (var mesh in ReleasedMeshes)
            if (ScriptMeshes.Remove(mesh, out var released)) ReleaseMesh(released.Id);
        ReleasedMeshes.Clear();
        foreach (var (morph, (gpu, _)) in MorphedMeshes)
            if (++gpu.Idle > HostedIdleFrames) ReleasedMorphs.Add(morph);
        foreach (var morph in ReleasedMorphs)
            if (MorphedMeshes.Remove(morph, out var released)) ReleaseMesh(released.Gpu.Id);
        ReleasedMorphs.Clear();
    }

    /// <summary>The session ends: every script mesh's GPU copy goes with it.</summary>
    internal static void ReleaseScriptMeshes()
    {
        foreach (var gpu in ScriptMeshes.Values) ReleaseMesh(gpu.Id);
        ScriptMeshes.Clear();
        foreach (var (gpu, _) in MorphedMeshes.Values) ReleaseMesh(gpu.Id);
        MorphedMeshes.Clear();
    }

    private static int Upload(MeshData mesh)
    {
        var (vertices, indices) = Pack(mesh);
        return AddMesh(vertices, indices);
    }

    /// <summary>The vertex and index bytes the mesh shader reads: glTF ushort joint indices and float32 weights fill the last 24 bytes of each vertex.</summary>
    private static (byte[] Vertices, byte[] Indices) Pack(MeshData mesh, MorphState? morph = null) =>
        (PackVertices(mesh, morph), MemoryMarshal.AsBytes(Mesh.WithLods(mesh)).ToArray());

    private static byte[] PackVertices(MeshData mesh, MorphState? morph)
    {
        var shaped = CollectionsMarshal.AsSpan(mesh.Vertices);
        if (morph is not null)
        {
            shaped = shaped.ToArray();
            morph.Geometry.Deform(morph.Active, shaped);
        }
        var vertices = new SkinVertex[mesh.Vertices.Count];
        var skinned = mesh.SkinWeights.Count == vertices.Length;
        for (var i = 0; i < vertices.Length; i++)
            vertices[i] = new(shaped[i], skinned ? mesh.SkinWeights[i] : default);
        return MemoryMarshal.AsBytes(vertices.AsSpan()).ToArray();
    }

    /// <summary>The indices of a mesh's level of detail that a draw takes, and those of its shadows. An empty range is the whole mesh.</summary>
    /// <param name="Level">For the debug view: the level plus one, or 0 for a mesh without levels.</param>
    private readonly record struct LodRanges(int First, int Count, int ShadowFirst, int ShadowCount, int Level)
    {
        public static LodRanges Of(MeshRenderer renderer, Mesh mesh)
        {
            if (mesh.Lods.Count == 0) return default;
            var (drawn, shadow) = (mesh.Range(renderer.Lod), mesh.Range(renderer.ShadowLod));
            return new((int)drawn.First, (int)drawn.Count, (int)shadow.First, (int)shadow.Count, renderer.Lod + 1);
        }
    }

    [JSImport("updateMeshVertices", "vulturedWeb")]
    private static partial void UpdateMeshVertices(int mesh, byte[] vertices);

    [JSImport("updateMesh", "vulturedWeb")]
    private static partial void UpdateMesh(int mesh, byte[] vertices, byte[] indices);
}
