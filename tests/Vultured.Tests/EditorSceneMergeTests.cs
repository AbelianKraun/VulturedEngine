using System.Numerics;
using Vultured.Editor;

namespace Vultured.Tests;

public sealed class EditorSceneMergeTests
{
    [Fact]
    public void MergesDifferentPropertiesOnTheSameNodeAcrossAReparent()
    {
        var scene = new Scene();
        var original = scene.Root.Add(new Node { Name = "Prop" });
        var group = scene.Root.Add(new Node { Name = "Group" });
        var basis = SceneSerializer.Save(scene);
        var ours = Workspace.Decode(basis);
        var theirs = Workspace.Decode(basis);
        var left = SceneEditing.Find(ours, original.Id)!;
        left.Name = "Lamp";
        SceneEditing.Reparent(ours, original.Id, group.Id);
        SceneEditing.Find(theirs, original.Id)!.Transform.Position = new Vector3(1, 2, 3);
        var sibling = theirs.Root.Add(new Node { Name = "Chair" });

        var result = SceneMerge.Merge(basis, SceneSerializer.Save(ours), SceneSerializer.Save(theirs));

        Assert.Empty(result.Conflicts);
        var merged = Workspace.Decode(result.Json);
        var prop = SceneEditing.Find(merged, original.Id)!;
        Assert.Equal("Lamp", prop.Name);
        Assert.Equal(group.Id, prop.Parent!.Id);
        Assert.Equal(new Vector3(1, 2, 3), prop.Transform.Position);
        Assert.Equal("Chair", SceneEditing.Find(merged, sibling.Id)!.Name);
        Assert.Contains("Parent:", SceneMerge.Diff(basis, result.Json));
    }

    [Fact]
    public void ConflictingPropertyKeepsOursAndMergesIndependentChanges()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node { Name = "Original" });
        var basis = SceneSerializer.Save(scene);
        node.Name = "Our name";
        var ours = SceneSerializer.Save(scene);
        node.Name = "Their name";
        node.Transform.Position = Vector3.One;

        var result = SceneMerge.Merge(basis, ours, SceneSerializer.Save(scene));

        Assert.Contains(".name", Assert.Single(result.Conflicts));
        var merged = Workspace.Decode(result.Json).Root.Children[0];
        Assert.Equal("Our name", merged.Name);
        Assert.Equal(Vector3.One, merged.Transform.Position);
    }

    [Fact]
    public void DeletingAParentWhileItsChildChangesReportsConflictAndKeepsAValidScene()
    {
        var scene = new Scene();
        var group = scene.Root.Add(new Node { Name = "Group" });
        var child = group.Add(new Node { Name = "Child" });
        var basis = SceneSerializer.Save(scene);
        scene.Root.Remove(group);
        var ours = SceneSerializer.Save(scene);
        var theirs = Workspace.Decode(basis);
        SceneEditing.Find(theirs, child.Id)!.Name = "Edited child";

        var result = SceneMerge.Merge(basis, ours, SceneSerializer.Save(theirs));

        Assert.Contains("removed on one side", Assert.Single(result.Conflicts));
        Assert.Empty(Workspace.Decode(result.Json).Root.Children);
    }

    [Fact]
    public void RejectsReparentsThatTogetherFormACycle()
    {
        var scene = new Scene();
        var a = scene.Root.Add(new Node { Name = "A" });
        var b = scene.Root.Add(new Node { Name = "B" });
        var basis = SceneSerializer.Save(scene);
        var ours = Workspace.Decode(basis);
        var theirs = Workspace.Decode(basis);
        SceneEditing.Reparent(ours, a.Id, b.Id);
        SceneEditing.Reparent(theirs, b.Id, a.Id);
        var oursJson = SceneSerializer.Save(ours);

        var result = SceneMerge.Merge(basis, oursJson, SceneSerializer.Save(theirs));

        Assert.Contains("cycle", Assert.Single(result.Conflicts));
        Assert.Equal(oursJson, result.Json);
    }
}
