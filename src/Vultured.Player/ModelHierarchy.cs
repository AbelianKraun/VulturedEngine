namespace Vultured.Player;

internal static class ModelHierarchy
{
    public static Node CreateHierarchy(ImportedModel data, string asset, Action<string, MeshData>? primitive = null,
        Action<string, ImportedPrimitive>? part = null)
    {
        var group = new Node(data.Name);
        for (var index = 0; index < data.Roots.Count; index++)
            group.Add(Convert(data.Roots[index], index.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return group;

        Node Convert(int id, string path)
        {
            var source = data.Nodes[id];
            var node = new Node(source.Name);
            node.Transform.Position = source.Translation;
            node.Transform.Rotation = source.Rotation;
            node.Transform.Scale = source.Scale;
            var parts = source.Mesh < 0 ? 0 : data.Meshes[source.Mesh].Primitives.Count;
            if (parts == 1) SetKeys(node, path, data.Meshes[source.Mesh].Primitives[0]);
            else
                for (var index = 0; index < parts; index++)
                    SetKeys(node.Add(new Node($"{node.Name} part {index}")), $"{path}/{index}", data.Meshes[source.Mesh].Primitives[index]);
            var firstChild = parts > 1 ? parts : 0;
            for (var index = 0; index < source.Children.Count; index++)
                node.Add(Convert(source.Children[index], $"{path}/{firstChild + index}"));
            return node;
        }

        void SetKeys(Node node, string path, ImportedPrimitive mesh)
        {
            var key = $"glb:{asset}#{path}";
            node.Components = (node.Components ?? new()) with { MeshRenderer = new() { Mesh = key, Material = key } };
            primitive?.Invoke(key, mesh.Data);
            part?.Invoke(key, mesh);
        }
    }
}
