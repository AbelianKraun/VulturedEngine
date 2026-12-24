namespace Vultured;

public sealed unsafe partial class Renderer
{
    private readonly HashSet<Mesh> _hostedMeshes = new(ReferenceEqualityComparer.Instance), _drawnHosted = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Gives the meshes components made for themselves, such as the tube of a cable, their GPU copy, and frees those of meshes
    /// that are drawn no more: their node may be gone without a word, as after an undo in the editor.
    /// </summary>
    internal void PrepareHostedMeshes(List<RenderItem> items)
    {
        _drawnHosted.Clear();
        foreach (var item in items)
        {
            if (!item.Mesh.IsHosted) continue;
            _drawnHosted.Add(item.Mesh);
            if (_hostedMeshes.Add(item.Mesh)) item.Mesh.Host(_gd);
        }
        if (_hostedMeshes.Count > _drawnHosted.Count) _hostedMeshes.RemoveWhere(DropHosted);
    }

    private bool DropHosted(Mesh mesh)
    {
        if (_drawnHosted.Contains(mesh)) return false;
        mesh.ReleaseCopies();
        return true;
    }
}
