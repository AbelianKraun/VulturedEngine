using System.Text.Json;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] PrefabTools() =>
    [
        Sync("prefab_open", "Edit a prefab on its own. An open editor shows it within a quarter of a second. Every operation that takes a scene also takes the prefab's Assets path, with or without an editor. Without an asset, reports the prefab the editor has open.", false, a =>
        {
            if (a.TextOrNull("asset") is not { } asset) return new { open = PrefabModeState.Read(project).Asset };
            if (!ProjectAssets.IsPrefab(asset)) throw new ArgumentException($"Expected an Assets path ending in {PrefabAssets.Extension}.");
            var file = project.Load(asset.Replace('\\', '/'));
            var node = a.IdOrNull("nodeId") is { } id ? SceneEditing.Find(file.Scene, id).Id : (Guid?)null;
            new PrefabModeState(file.Name, node).Write(project);
            return new { open = file.Name, prefab = Summary(file) };
        }, [Value("asset", "Prefab path relative to Assets, including the extension.", false), Value("nodeId", "Node of the prefab to select.", false)]),
        Sync("prefab_close", "Go back from the open prefab to its scene. Without 'save', the editor asks about unsaved changes.", false, a =>
        {
            var open = PrefabModeState.Read(project).Asset;
            new PrefabModeState(Save: a.Flag("save")).Write(project);
            return new { closed = open };
        }, [Flag("save", "True saves the changes in the editor, false drops them.", false)]),
        Sync("prefab_overrides", "List what a prefab instance changes, with the prefabs each change can be applied to. The name, position and rotation of the instance's root are marked as placement.", true, a =>
        {
            var scene = project.Load(a.Text("scene")).Scene;
            var id = a.Id("nodeId");
            var instance = PrefabAssets.FindInstance(scene, id);
            return new
            {
                instance = instance.Id, asset = instance.Prefab!.Asset,
                overrides = PrefabAssets.Overrides(instance).Where(Chosen(instance, id, a, placement: true))
                    .Select(item => new
                    {
                        nodeId = item.Node, node = item.Name, item.Path, item.Kind, item.Value, item.PrefabValue, item.Placement,
                        applyTo = PrefabAssets.Targets(instance, item),
                    }).ToArray(),
            };
        }, [Scene(), InstanceNode(), OverridePath()]),
        Change("prefab_apply", "Write overrides of an instance to its prefab asset, which updates every instance that does not override them. All of them except the placement, unless a path is given.", (scene, a) =>
        {
            var id = a.Id("nodeId");
            var instance = PrefabAssets.FindInstance(scene, id);
            var root = project.Prefabs.Apply(instance, Selection(instance, id, a), a.TextOrNull("asset")).Id;
            project.Prefabs.Resolve(scene);
            return SceneEditing.Describe(SceneEditing.Find(scene, root));
        }, [InstanceNode(), OverridePath(), Value("asset", "Nested or base prefab to write to, from applyTo of prefab_overrides. Defaults to the prefab of the instance.", false)], destructive: true),
        Change("prefab_revert", "Give an instance the values of its prefab again while keeping node IDs. All overrides except the placement, unless a path is given.", (scene, a) =>
        {
            var id = a.Id("nodeId");
            var instance = PrefabAssets.FindInstance(scene, id);
            return SceneEditing.Describe(project.Prefabs.Revert(instance, Selection(instance, id, a)));
        }, [InstanceNode(), OverridePath()], destructive: true),
    ];

    /// <summary>The overrides an operation names: null for the default of the whole instance.</summary>
    private static Func<PrefabOverride, bool>? Selection(Node instance, Guid id, JsonElement a)
    {
        var path = a.TextOrNull("path");
        if (path is null && id == instance.Id) return null;
        var chosen = Chosen(instance, id, a, placement: false);
        return PrefabAssets.Overrides(instance).Any(chosen) ? chosen
            : throw new ArgumentException(path is null ? "This node has no overrides." : $"'{path}' is not overridden on this node. List the overrides with prefab_overrides.");
    }

    // The root stands for the whole instance, another node for itself and what is below it.
    private static Func<PrefabOverride, bool> Chosen(Node instance, Guid id, JsonElement a, bool placement)
    {
        if (a.TextOrNull("path") is { } path) return item => item.Node == id && item.At(path);
        if (id == instance.Id) return item => placement || !item.Placement;
        var below = SceneEditing.Traverse(instance).FirstOrDefault(node => node.Id == id) is { } node
            ? SceneEditing.Traverse(node).Select(member => member.Id).ToHashSet() : [id];
        return item => below.Contains(item.Node);
    }

    private static Parameter InstanceNode() =>
        Value("nodeId", "Node of a prefab instance: its root for the whole instance, or one of its nodes, a removed one included.");

    private static Parameter OverridePath() =>
        Value("path", "Path from prefab_overrides on that node, such as position, components/pointLight or components/pointLight/intensity. 'node' stands for an added or removed node.", false);
}
