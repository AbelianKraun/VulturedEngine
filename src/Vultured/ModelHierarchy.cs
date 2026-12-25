namespace Vultured;

/// <summary>
/// The scene form of an imported glTF: one node per glTF node, and a Mesh Renderer with
/// <c>glb:&lt;asset&gt;#&lt;path&gt;</c> mesh and material keys for each primitive. A node with several primitives gets one
/// child per primitive before its glTF children, so a path lists child positions from the asset's group node. The paths of a
/// merged model start with <c>merged/</c>: a scene made before the merge keeps the old ones, which then name no part.
/// </summary>
public static class ModelHierarchy
{
    /// <summary>Builds the group node for <paramref name="asset"/>. <paramref name="part"/> sees each primitive with its key.</summary>
    public static Node CreateHierarchy(ImportedModel data, string asset, Action<string, ImportedPrimitive>? part = null) =>
        CreateHierarchy(data, asset, (key, mesh, _) => part?.Invoke(key, mesh));

    /// <param name="part">Sees each primitive with its key and the glTF node that draws it.</param>
    internal static Node CreateHierarchy(ImportedModel data, string asset, Action<string, ImportedPrimitive, ImportedNode> part)
    {
        var group = new Node(data.Name);
        var prefix = data.Settings?.Hierarchy == ModelHierarchyMode.Merge ? "merged/" : "";
        for (var index = 0; index < data.Roots.Count; index++)
            group.Add(Convert(data.Roots[index], prefix + index.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return group;

        Node Convert(int id, string path)
        {
            var source = data.Nodes[id];
            var node = new Node(source.Name);
            node.Transform.Position = source.Translation;
            node.Transform.Rotation = source.Rotation;
            node.Transform.Scale = source.Scale;
            var parts = PartCount(data, id);
            if (parts == 1) SetKeys(node, path, data.Meshes[source.Mesh].Primitives[0], source);
            else
                for (var index = 0; index < parts; index++)
                    SetKeys(node.Add(new Node(PartName(source, index))), $"{path}/{index}", data.Meshes[source.Mesh].Primitives[index], source);
            var firstChild = parts > 1 ? parts : 0;
            for (var index = 0; index < source.Children.Count; index++)
                node.Add(Convert(source.Children[index], $"{path}/{firstChild + index}"));
            return node;
        }

        void SetKeys(Node node, string path, ImportedPrimitive mesh, ImportedNode source)
        {
            var key = $"glb:{asset}#{path}";
            node.Components = (node.Components ?? new()) with { MeshRenderer = new() { Mesh = key, Material = key } };
            part(key, mesh, source);
        }
    }

    /// <summary>
    /// Finds, under <paramref name="group"/>, the node <see cref="CreateHierarchy"/> made for each glTF node, by child
    /// position and name. An entry is null where the scene no longer has that node; nodes added after the asset's own
    /// children do not disturb the match.
    /// </summary>
    public static Node?[] Match(ImportedModel data, Node group)
    {
        var nodes = new Node?[data.Nodes.Count];
        Match(data, group, nodes);
        return nodes;
    }

    /// <summary>As <see cref="Match(ImportedModel, Node)"/>, into an array with a place for each node of the model.</summary>
    internal static void Match(ImportedModel data, Node group, Node?[] nodes)
    {
        Array.Clear(nodes);
        for (var index = 0; index < data.Roots.Count; index++) Visit(data.Roots[index], group, index);

        void Visit(int id, Node parent, int position)
        {
            var source = data.Nodes[id];
            // The bones of a sprite rig have names of their own, so what else hangs beside them does not matter.
            if (data.SpriteRig is not null)
                for (position = 0; position < parent.Children.Count && parent.Children[position].Name != source.Name; position++) { }
            if (position >= parent.Children.Count || parent.Children[position] is not { } node || node.Name != source.Name) return;
            nodes[id] = node;
            var firstChild = PartCount(data, id) is var parts && parts > 1 ? parts : 0;
            for (var index = 0; index < source.Children.Count; index++) Visit(source.Children[index], node, firstChild + index);
        }
    }

    /// <summary>The nodes that draw the primitives of glTF node <paramref name="id"/>, given the scene node matched to it.</summary>
    public static IEnumerable<Node> Parts(ImportedModel data, int id, Node node)
    {
        var source = data.Nodes[id];
        var parts = PartCount(data, id);
        if (parts == 1) yield return node;
        else
            for (var index = 0; index < Math.Min(parts, node.Children.Count); index++)
                if (node.Children[index].Name == PartName(source, index)) yield return node.Children[index];
    }

    /// <summary>Whether the import settings' collider goes on this node. A skinned mesh moves with its bones, which a body of its own would not follow.</summary>
    internal static bool TakesCollider(ImportedNode node) => node.Mesh >= 0 && node.Skin < 0;

    private static int PartCount(ImportedModel data, int id) =>
        data.Nodes[id].Mesh < 0 ? 0 : data.Meshes[data.Nodes[id].Mesh].Primitives.Count;

    private static string PartName(ImportedNode source, int index) => $"{source.Name} part {index}";
}
