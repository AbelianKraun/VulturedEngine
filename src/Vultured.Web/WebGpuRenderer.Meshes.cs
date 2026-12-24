using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

/// <summary>
/// Meshes scripts made (<c>App.CreateMesh</c>, <see cref="Mesh.Create"/>) in the browser. Each gets one pair of WebGPU
/// buffers, shared by every scene that draws it, uploaded at its first draw. After an edit the first draw of the frame
/// writes the new geometry into the buffers, which grow by doubling when it no longer fits, so a mesh edited every frame
/// costs one upload a frame however many nodes draw it. At the end of each frame the player frees disposed meshes, and those
/// a component hosts, such as a cable's tube, once nothing drew them for a while: they have no owner to dispose them.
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

    /// <summary>Once a frame, after every pass: frees the GPU copies of disposed meshes and of hosted ones that are gone.</summary>
    private static void ReleaseDisposedMeshes()
    {
        foreach (var (mesh, gpu) in ScriptMeshes)
            if (++gpu.Idle > HostedIdleFrames && mesh.IsHosted || mesh.IsDisposed) ReleasedMeshes.Add(mesh);
        foreach (var mesh in ReleasedMeshes)
            if (ScriptMeshes.Remove(mesh, out var released)) ReleaseMesh(released.Id);
        ReleasedMeshes.Clear();
    }

    /// <summary>The session ends: every script mesh's GPU copy goes with it.</summary>
    internal static void ReleaseScriptMeshes()
    {
        foreach (var gpu in ScriptMeshes.Values) ReleaseMesh(gpu.Id);
        ScriptMeshes.Clear();
    }

    private static int Upload(MeshData mesh)
    {
        var (vertices, indices) = Pack(mesh);
        return AddMesh(vertices, indices);
    }

    /// <summary>The vertex and index bytes the mesh shader reads: glTF ushort joint indices and float32 weights fill the last 24 bytes of each vertex.</summary>
    private static (byte[] Vertices, byte[] Indices) Pack(MeshData mesh)
    {
        var vertices = new SkinVertex[mesh.Vertices.Count];
        var skinned = mesh.SkinWeights.Count == vertices.Length;
        for (var i = 0; i < vertices.Length; i++)
            vertices[i] = new(mesh.Vertices[i], skinned ? mesh.SkinWeights[i] : default);
        return (MemoryMarshal.AsBytes(vertices.AsSpan()).ToArray(), MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(mesh.Indices)).ToArray());
    }

    [JSImport("updateMesh", "vulturedWeb")]
    private static partial void UpdateMesh(int mesh, byte[] vertices, byte[] indices);
}
