using Vultured.Physics;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private ProjectLayers? _layerDraft;
    private ProjectLayers? _layerBasis;
    private ProjectSettings? _followedLayers;
    private string _tagDraft = "";
    private int _collisionRow;
    private int _layerSlot;

    private ProjectLayers Layers => _projectHeader.Layers ?? ProjectLayers.Default;

    private bool LayerDraftUnsaved => _layerDraft is not null && !DraftMerge.Same(_layerBasis, CurrentLayerDraft());

    private ProjectLayers CurrentLayerDraft() => Tidy(_layerDraft! with
    {
        Tags = _tagDraft.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
    });

    /// <summary>With a name for each slot, so that two versions compare slot by slot.</summary>
    private static ProjectLayers Tidy(ProjectLayers layers)
    {
        var sorting = layers.SortingLayers?.Select(name => name.Trim()).ToArray();
        return layers with
        {
            Names = [.. Enumerable.Range(0, PhysicsLayers.Count).Select(index => index < layers.Names.Length ? layers.Names[index].Trim() : "")],
            SortingLayers = sorting is [SortingLayers.Default] ? null : sorting,
        };
    }

    private void ShowLayerDraft(ProjectLayers layers)
    {
        // The names are edited in place.
        _layerDraft = layers with { Names = [.. layers.Names] };
        _tagDraft = string.Join('\n', layers.Tags);
    }

    /// <summary>Takes in what another program saved in the layers. What is edited here stays.</summary>
    private void FollowLayers()
    {
        if (_layerDraft is not null && ReferenceEquals(_followedLayers, _projectHeader)) return;
        _followedLayers = _projectHeader;
        var file = Tidy(Layers);
        if (_layerDraft is null) ShowLayerDraft(file);
        else if (!DraftMerge.Same(_layerBasis, file)) ShowLayerDraft(DraftMerge.Onto(_layerBasis!, CurrentLayerDraft(), file));
        _layerBasis = file;
    }

    private void SaveLayerDraft()
    {
        _projectHeader = _project.UpdateLayers(file => DraftMerge.Onto(_layerBasis!, CurrentLayerDraft(), Tidy(file)));
        _layerDraft = null;
    }

    private void DrawProjectLayers()
    {
        if (!EditorWidgets.SectionCard(EditorIcon.Layers, "Layers, tags, collision matrix and sprite sorting")) return;
        FollowLayers();
        SelectLayer("Layer slot", _layerDraft!, ref _layerSlot);
        EditorWidgets.InputText("Layer name", ref _layerDraft!.Names[_layerSlot], 65);
        EditorWidgets.InputTextMultiline("Tags", ref _tagDraft, 8192, new System.Numerics.Vector2(-1, 80 * Scale));
        EditorWidgets.Section(EditorIcon.Settings, "Collision matrix");
        SelectLayer("Collision layer", _layerDraft, ref _collisionRow);
        var matrix = _layerDraft.Matrix();
        var edited = false;
        if (EditorWidgets.TreeSection(EditorIcon.Layers, "Allowed pairs"))
        {
            for (var layer = 0; layer < PhysicsLayers.Count; layer++)
            {
                var allowed = matrix.Allows(_collisionRow, layer);
                if (EditorWidgets.Toggle($"{_layerDraft.NameOf(layer)}##pair{layer}", ref allowed))
                {
                    matrix.Set(_collisionRow, layer, allowed);
                    edited = true;
                }
            }
            ImGui.TreePop();
        }
        if (edited) _layerDraft = _layerDraft with { CollisionMasks = matrix.ToArray() };
        DrawSortingLayers();
        if (EditorWidgets.Action("Save layer settings")) Try(() =>
        {
            SaveLayerDraft();
            Report("Saved project layers, tags, collision settings and sorting layers");
        });
    }

    private static bool SelectLayer(string label, ProjectLayers layers, ref int slot)
    {
        if (!EditorWidgets.BeginCombo(label, layers.NameOf(slot))) return false;
        var before = slot;
        for (var index = 0; index < PhysicsLayers.Count; index++)
            if (EditorWidgets.SelectionRow($"{layers.NameOf(index)}##layer{index}", slot == index)) slot = index;
        ImGui.EndCombo();
        return slot != before;
    }

    private void DrawNodeLabels(IReadOnlyList<Node> nodes)
    {
        var active = nodes[0];
        var subject = MixedValues.Subject(nodes);
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        if (EditorWidgets.BeginCombo("Tag", active.Tag ?? "Untagged"))
        {
            if (EditorWidgets.SelectionRow("Untagged##none", active.Tag is null))
                Change($"Clear tag of {subject}", node => node.Tag = null);
            foreach (var tag in Layers.Tags)
                if (EditorWidgets.SelectionRow($"{tag}##tag", tag == active.Tag))
                    Change($"Set tag of {subject} to {tag}", node => node.Tag = tag);
            ImGui.EndCombo();
        }
        if (nodes.Any(node => node.Tag != active.Tag)) EditorWidgets.MarkMixed();
        Menu("tag", active.Tag, mixed: nodes.Any(node => node.Tag != active.Tag), "tag", (node, value) => node.Tag = value?.GetValue<string>());
        start = ImGui.GetCursorScreenPos();
        var mask = active.LayerMask;
        var mixed = nodes.Any(node => node.LayerMask != active.LayerMask);
        if (EditorWidgets.MaskCombo("Render layers", ref mask, PhysicsLayers.Count, Layers.NameOf))
            Change($"Change render layers of {subject}", node => node.LayerMask = mask);
        if (mixed) EditorWidgets.MarkMixed();
        Menu("layerMask", active.LayerMask, mixed, "render layers", (node, value) => node.LayerMask = value!.GetValue<uint>());

        void Menu(string path, JsonNode? value, bool mixed, string label, Action<Node, JsonNode?> write)
        {
            MarkOverride(start, nodes, path);
            ImGui.PushID(path);
            if (BeginFieldMenu(start, width))
            {
                DrawFieldClipboard(path, value, label, copied => Change($"Paste {label} to {subject}", node => write(node, copied)));
                if (mixed && ImGui.MenuItem($"Use the value of {active.Name}")) Change($"Match {label} of {subject}", node => write(node, value));
                DrawOverrideMenu(nodes, path);
                ImGui.EndPopup();
            }
            ImGui.PopID();
        }

        void Change(string name, Action<Node> change) => Try(() => Mutate(name, () =>
        {
            foreach (var node in nodes) change(node);
        }, nodes: nodes));
    }
}
