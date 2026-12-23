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

    /// <summary>Reads what the export stored at <see cref="PlayerPackage.PrefabEntry"/>.</summary>
    public static Node ReadPrefab(Stream stream)
    {
        var scene = ReadCooked(stream);
        var prefab = scene.Root.Children.Single();
        scene.Root.Remove(prefab);
        return prefab;
    }

    public static Scene ReadCooked(Stream stream) => Decode(System.Text.Encoding.UTF8.GetString(NativeDocument.Read(stream)));
}
