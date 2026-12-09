namespace Vultured.Editor;

/// <summary>
/// Which component accordions the inspector shows open. The state belongs to the component type, not the node, so a
/// Mesh renderer folded on one node stays folded on every node until the editor closes. Every type starts open.
/// </summary>
internal sealed class ComponentAccordions
{
    private readonly HashSet<string> _folded = [];

    public bool IsOpen(ComponentType type) => !_folded.Contains(type.Name);

    public void Set(ComponentType type, bool open)
    {
        if (open) _folded.Remove(type.Name);
        else _folded.Add(type.Name);
    }
}
