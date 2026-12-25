namespace Vultured.Editor;

/// <summary>The nodes of a scene that a preview looks at every frame. The scene is walked again only when it was edited or replaced.</summary>
internal sealed class SceneNodeList(Func<Node, bool> includes)
{
    private (Scene Scene, long Version)? _source;
    private Node[] _nodes = [];

    /// <param name="version">Another number after each change to the scene; null while changes are not counted, which walks it each time.</param>
    public IReadOnlyList<Node> Of(Scene scene, long? version)
    {
        if (version is { } counted && _source == (scene, counted)) return _nodes;
        _source = version is { } now ? (scene, now) : null;
        return _nodes = [.. SceneEditing.Traverse(scene.Root).Where(includes)];
    }
}
