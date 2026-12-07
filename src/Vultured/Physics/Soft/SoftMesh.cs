using System.Runtime.InteropServices;

namespace Vultured.Physics.Soft;

/// <summary>
/// The render mesh of a <see cref="SoftObject"/>: a dynamic <see cref="Vultured.Mesh"/> in world space (draw it with
/// an identity transform) refreshed by <see cref="Update"/> once per frame.
/// </summary>
public sealed class SoftMesh : IDisposable
{
    private readonly SoftObject _body;
    private readonly Vertex[] _vertices;

    public SoftMesh(GraphicsDevice gd, SoftObject body)
    {
        _body = body;
        var data = body.CreateMeshData();
        _vertices = data.Vertices.ToArray();
        Mesh = Mesh.CreateEditable(gd, _vertices, CollectionsMarshal.AsSpan(data.Indices), MeshUsage.Dynamic);
    }

    public Mesh Mesh { get; }

    /// <summary>Writes the current shape, blended between the last two steps by <paramref name="alpha"/>.</summary>
    public void Update(float alpha)
    {
        _body.WriteVertices(_vertices, alpha);
        Mesh.SetVertices(_vertices);
    }

    public void Dispose() => Mesh.Dispose();
}
