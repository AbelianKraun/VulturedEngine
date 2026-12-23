using System.Collections;
using System.Reflection;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>A component that names another node must follow it when both are copied, pasted or made from a prefab.</summary>
public sealed class NodeReferenceTests
{
    /// <summary>Every place in the component settings that holds a node's ID, found by its name, so that a new one cannot be forgotten.</summary>
    public static TheoryData<string> References()
    {
        var data = new TheoryData<string>();
        foreach (var component in typeof(NodeComponents).GetProperties().Where(property => property.PropertyType.Namespace?.StartsWith("Vultured", StringComparison.Ordinal) == true))
            foreach (var path in Paths(component.PropertyType)) data.Add($"{component.Name}.{path}");
        return data;
    }

    private static IEnumerable<string> Paths(Type type)
    {
        foreach (var property in type.GetProperties())
        {
            if (property.PropertyType == typeof(string) && (property.Name.EndsWith("Node", StringComparison.Ordinal) || property.Name is "BodyA" or "BodyB"))
                yield return property.Name;
            else if (Element(property.PropertyType) is { } element)
                foreach (var path in Paths(element)) yield return $"{property.Name}.{path}";
        }
    }

    private static Type? Element(Type type) => type.IsArray && type.GetElementType() is { IsClass: true } element && element != typeof(string)
        && element.GetConstructor(Type.EmptyTypes) is not null ? element : null;

    [Fact]
    public void The_search_finds_the_known_ones()
    {
        var found = Enumerable.ToArray(References().Cast<object[]>().Select(row => (string)row[0]));
        Assert.Contains("Camera2D.TargetNode", found);
        Assert.Contains("Joint.BodyB", found);
        Assert.Contains("Animator.Constraints.PoleNode", found);
    }

    [Theory]
    [MemberData(nameof(References))]
    public void A_copy_and_a_prefab_refer_to_their_own_node(string reference)
    {
        var root = new Node("Rig");
        var target = root.Add(new Node("Target"));
        var components = new NodeComponents();
        Write(components, reference.Split('.'), target.Id.ToString());
        root.Add(new Node("Holder")).Components = components;

        var copy = new NodeCopy(root).Root;
        Assert.Equal(copy.Children[0].Id.ToString(), Read(copy.Children[1].Components!, reference.Split('.')));

        var renamed = SceneSerializer.LoadSubtree(PrefabAssets.RenameIds(SceneSerializer.SaveSubtree(root), id => id == target.Id ? Fresh : id));
        Assert.Equal(Fresh, renamed.Children[0].Id);
        Assert.Equal(Fresh.ToString(), Read(renamed.Children[1].Components!, reference.Split('.')));
    }

    private static readonly Guid Fresh = Guid.NewGuid();

    private static void Write(object owner, ReadOnlySpan<string> path, string id)
    {
        var property = owner.GetType().GetProperty(path[0])!;
        if (path.Length == 1)
        {
            property.SetValue(owner, id);
            return;
        }
        var element = Element(property.PropertyType);
        var value = Activator.CreateInstance(element ?? property.PropertyType)!;
        Write(value, path[1..], id);
        if (element is not null)
        {
            var list = Array.CreateInstance(element, 1);
            list.SetValue(value, 0);
            value = list;
        }
        property.SetValue(owner, value);
    }

    private static string? Read(object owner, ReadOnlySpan<string> path)
    {
        var value = owner.GetType().GetProperty(path[0])!.GetValue(owner);
        if (value is Array list) value = list.GetValue(0);
        return path.Length == 1 ? (string?)value : Read(value!, path[1..]);
    }
}
