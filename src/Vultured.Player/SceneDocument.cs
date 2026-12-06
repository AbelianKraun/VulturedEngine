namespace Vultured.Player;

internal static class SceneDocument
{
    public static Scene Decode(string json)
    {
#if VULTURED_BROWSER
        var scene = SceneSerializer.Load(json);
#else
        var scene = SceneSerializer.Load(json, _ => null, _ => null);
#endif
        var seen = new HashSet<Guid>();
        foreach (var node in Scene.AuthoredNodes(scene.Root))
            if (!seen.Add(node.Id)) throw new InvalidDataException($"Duplicate node ID '{node.Id}'.");
        return scene;
    }

    public static Scene ReadCooked(Stream stream) => Decode(System.Text.Encoding.UTF8.GetString(NativeDocument.Read(stream)));
}
