using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>Shows in the hierarchy and the inspector what prefab instances change, and reverts or applies it.</summary>
internal sealed partial class EditorApp
{
    private static readonly ConditionalWeakTable<PrefabLink, HashSet<Guid>> PrefabMembers = [];

    /// <summary>The overrides of the instances shown, by the ID of their root, as of <see cref="_overrideVersion"/>.</summary>
    private readonly Dictionary<Guid, PrefabOverride[]> _overrides = [];
    private (Scene? Scene, long Version) _overrideVersion;
    /// <summary>A revert or apply chosen while the inspector draws. It replaces nodes, so it runs before the next frame draws them.</summary>
    private Action? _prefabAction;

    private void RunPrefabAction()
    {
        if (_prefabAction is not { } action) return;
        _prefabAction = null;
        Try(action);
    }

    private PrefabOverride[] OverridesOf(Node instance)
    {
        // The running game does not follow its prefabs.
        if (_play is not null) return [];
        // A drag changes the scene every frame; the marks follow when it ends.
        var version = (_editScene, _history.Version);
        if (_overrideVersion != version && (!ReferenceEquals(_overrideVersion.Scene, _editScene) || !ImGui.IsAnyItemActive()))
        {
            _overrides.Clear();
            _overrideVersion = version;
        }
        if (!_overrides.TryGetValue(instance.Id, out var found)) _overrides[instance.Id] = found = PrefabAssets.Overrides(instance);
        return found;
    }

    /// <summary>The overrides of <paramref name="nodes"/> at <paramref name="path"/> and below it.</summary>
    private (Node Instance, PrefabOverride Item)[] OverridesAt(IReadOnlyList<Node> nodes, string path) =>
        [.. nodes.Select(node => (Node: node, Instance: PrefabAssets.InstanceOf(node))).Where(pair => pair.Instance is not null)
            .SelectMany(pair => OverridesOf(pair.Instance!).Where(item => item.Node == pair.Node.Id && item.At(path)).Select(item => (pair.Instance!, item)))];

    /// <summary>Puts a bar beside the row drawn since <paramref name="start"/> when a selected node overrides its prefab there.</summary>
    private void MarkOverride(Vector2 start, IReadOnlyList<Node> nodes, string path)
    {
        var tuned = _play is not null && nodes.Any(node => IsTuned(node, path));
        if (!tuned && OverridesAt(nodes, path).Length == 0) return;
        var end = ImGui.GetCursorScreenPos().Y - ImGui.GetStyle().ItemSpacing.Y;
        var left = start.X - 5 * Scale;
        var list = ImGui.GetWindowDrawList();
        var (top, bottom) = (list.GetClipRectMin().Y, list.GetClipRectMax().Y);
        // The rows reach the edge of the panel's scrolling area, so the bar lies in the margin beside it.
        list.PushClipRect(new(left, top), new(start.X, bottom), false);
        list.AddRectFilled(new(left, start.Y), new(left + 2 * Scale, MathF.Max(end, start.Y + 2)), ImGui.GetColorU32(tuned && !nodes.Any(node => IsPinned(node, path)) ? Warning : Accent));
        list.PopClipRect();
    }

    /// <summary>The revert and apply entries of an open menu, when a selected node overrides its prefab at <paramref name="path"/>.</summary>
    private void DrawOverrideMenu(IReadOnlyList<Node> nodes, string path)
    {
        if (_play is not null)
        {
            ImGui.Separator();
            DrawKeepItem(nodes, path);
            return;
        }
        var items = OverridesAt(nodes, path);
        if (items.Length == 0) return;
        ImGui.Separator();
        DrawOverrideItems(items);
    }

    private void DrawOverrideItems((Node Instance, PrefabOverride Item)[] items)
    {
        if (ImGui.MenuItem("Revert to prefab")) _prefabAction = () => RevertOverrides(items);
        var instances = items.Select(entry => entry.Instance).Distinct().ToArray();
        // An override of several instances has no one value to write.
        if (instances is not [var instance]) return;
        foreach (var asset in items.Select(entry => PrefabAssets.Targets(instance, entry.Item)).Aggregate<IEnumerable<string>>((all, more) => all.Intersect(more)))
            if (ImGui.MenuItem($"Apply to {DocumentTitle(asset)}")) _prefabAction = () => ApplyOverrides(instance, items.Select(entry => entry.Item), asset);
    }

    private void RevertOverrides(IEnumerable<(Node Instance, PrefabOverride Item)> items)
    {
        var groups = items.GroupBy(entry => entry.Instance.Id, entry => (entry.Item.Node, entry.Item.Path)).ToArray();
        Mutate(groups.Length == 1 ? $"Revert {SceneEditing.Find(_editScene, groups[0].Key).Name} to its prefab" : $"Revert {groups.Length} instances to their prefabs", () =>
        {
            foreach (var group in groups)
            {
                var chosen = group.ToHashSet();
                _project.Prefabs.Revert(SceneEditing.Find(_editScene, group.Key), item => chosen.Contains((item.Node, item.Path)));
            }
            _graphics.Bind(_editScene);
        });
    }

    private void ApplyOverrides(Node instance, IEnumerable<PrefabOverride> items, string asset)
    {
        var chosen = items.Select(item => (item.Node, item.Path)).ToHashSet();
        Mutate($"Apply {instance.Name} to {DocumentTitle(asset)}", () =>
        {
            using (_project.Lock())
                _project.Prefabs.Apply(SceneEditing.Find(_editScene, instance.Id), item => chosen.Contains((item.Node, item.Path)), asset);
            RebindAssets();
        });
        Report($"Updated {asset}");
    }

    /// <summary>The prefab an instance follows, what it changes, and the actions on all of it.</summary>
    private void DrawAssetLinks(Node node)
    {
        if (PrefabAssets.InstanceOf(node) is not { } instance) return;
        var asset = instance.Prefab!.Asset;
        EditorWidgets.WrappedText($"Prefab  {asset}");
        if (_play is not null) return;
        if (EditorWidgets.Action("Open prefab")) _prefabAction = () => OpenPrefab(asset, PrefabNode(instance.Prefab, node.Id));
        if (instance != node)
        {
            ImGui.SameLine();
            if (EditorWidgets.Action("Select instance")) _selection.Replace(instance.Id);
            if (node.Prefab is { } nested) EditorWidgets.WrappedText($"Nested prefab  {nested.Asset}");
            return;
        }
        ImGui.SameLine();
        if (EditorWidgets.Action("Unpack", EditorTone.Danger)) Try(() => MutateNode($"Unpack prefab {node.Name}", node, () => node.Prefab = null));

        var overrides = OverridesOf(instance);
        var shared = overrides.Where(item => !item.Placement).ToArray();
        if (shared.Length == 0) EditorWidgets.EmptyState("No overrides: this instance follows its prefab.");
        else
        {
            if (EditorWidgets.TreeSection(EditorIcon.Package, $"Overrides ({shared.Length})###overrides"))
            {
                foreach (var item in shared) DrawOverrideRow(instance, item);
                ImGui.TreePop();
            }
            if (EditorWidgets.Action("Apply all")) _prefabAction = () => ApplyOverrides(instance, shared, asset);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip($"Write every override to {asset}. Its other instances follow.");
            ImGui.SameLine();
            if (EditorWidgets.Action("Revert all")) _prefabAction = () => RevertOverrides(shared.Select(item => (instance, item)));
        }
        ImGui.Spacing();
    }

    private void DrawOverrideRow(Node instance, PrefabOverride item)
    {
        ImGui.PushID($"{item.Node}/{item.Path}");
        var label = (item.Node == instance.Id ? "" : item.Name + ": ") + OverrideLabel(item);
        if (EditorWidgets.SelectionRow(EditorWidgets.FitLabel(DisplayName(label), ImGui.GetContentRegionAvail().X) + "###row")
            && SceneEditing.Traverse(instance).Any(node => node.Id == item.Node)) _selection.Replace(item.Node);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort))
            EditorWidgets.SetTooltip(item.Path == PrefabTree.Node ? $"{label}\nRight-click to revert or apply."
                : $"{label}\nHere: {Text(item.Value)}\nPrefab: {Text(item.PrefabValue)}\nRight-click to revert or apply.");
        if (EditorWidgets.BeginPopupContextItem("Override"))
        {
            DrawOverrideItems([(instance, item)]);
            ImGui.EndPopup();
        }
        ImGui.PopID();

        static string Text(JsonNode? value)
        {
            var text = value?.ToJsonString() ?? "none";
            return text.Length <= 200 ? text : text[..200] + "…";
        }
    }

    internal static string OverrideLabel(PrefabOverride item)
    {
        var parts = item.Path.Split('/');
        var name = parts switch
        {
            [PrefabTree.Node] => "node",
            [PrefabTree.Parent] => "Parent",
            [PrefabTree.Order] => "Order of children",
            ["prefab"] => "Prefab link",
            ["components", var section, ..] when Array.Find(ComponentEditing.Types, type => type.Section == section) is { } type =>
                parts.Length == 2 ? type.Label : $"{type.Label}, {ComponentEditing.InSentence(ComponentEditing.FieldLabel(type, parts[2]))}",
            ["behaviours", var type] => type,
            ["behaviourFields", var type, var field] => $"{type}, {ComponentEditing.InSentence(ComponentEditing.FieldLabel(field))}",
            _ => ComponentEditing.FieldLabel(parts[^1]),
        };
        return item.Kind == PrefabOverrideKind.Changed ? name : $"{item.Kind} {name}";
    }

    /// <summary>The ID within its prefab of a node of an instance; null for one the instance added.</summary>
    private static Guid? PrefabNode(PrefabLink link, Guid id) =>
        link.Ids.Where(pair => pair.Value == id).Select(pair => (Guid?)pair.Key).FirstOrDefault();

    internal static HashSet<Guid> MembersOf(PrefabLink link) => PrefabMembers.GetValue(link, item => [.. item.Ids.Values]);
}
