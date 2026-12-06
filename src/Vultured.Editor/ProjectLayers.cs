using Vultured.Physics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private ProjectLayers? _layerDraft;
    private ProjectLayers? _projectLayers;
    private string _tagDraft = "";
    private int _collisionRow;
    private int _layerSlot;

    private ProjectLayers Layers => _projectLayers ??= _project.Settings.Layers ?? ProjectLayers.Default;

    private void DrawProjectLayers()
    {
        if (!EditorWidgets.SectionCard(EditorIcon.Layers, "Layers, tags and collision matrix")) return;
        if (_layerDraft is null)
        {
            _projectLayers = _project.Settings.Layers ?? ProjectLayers.Default;
            _layerDraft = Layers with { Names = Enumerable.Range(0, PhysicsLayers.Count)
                .Select(index => index < Layers.Names.Length ? Layers.Names[index] : "").ToArray() };
            _tagDraft = string.Join('\n', Layers.Tags);
        }

        SelectLayer("Layer slot", _layerDraft, ref _layerSlot);
        EditorWidgets.InputText("Layer name", ref _layerDraft.Names[_layerSlot], 65);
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
        if (EditorWidgets.Action("Save collision settings")) Try(() =>
        {
            var names = _layerDraft.Names.Select(name => name.Trim()).ToArray();
            var tags = _tagDraft.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            _projectLayers = _project.UpdateLayers(_layerDraft with { Names = names, Tags = tags }).Layers;
            _layerDraft = null;
            Report("Saved project layers, tags and collision settings");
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

    private void DrawNodeLabels(Node node)
    {
        if (EditorWidgets.BeginCombo("Tag", node.Tag ?? "Untagged"))
        {
            if (EditorWidgets.SelectionRow("Untagged##none", node.Tag is null))
                Try(() => MutateNode($"Clear tag of {node.Name}", node, () => node.Tag = null));
            foreach (var tag in Layers.Tags)
                if (EditorWidgets.SelectionRow($"{tag}##tag", tag == node.Tag))
                    Try(() => MutateNode($"Set tag of {node.Name} to {tag}", node, () => node.Tag = tag));
            ImGui.EndCombo();
        }
        if (EditorWidgets.BeginCombo("Render layers", $"0x{node.LayerMask:X8}"))
        {
            for (var index = 0; index < PhysicsLayers.Count; index++)
            {
                var bit = PhysicsLayers.Bit(index);
                if (EditorWidgets.SelectionRow($"{Layers.NameOf(index)}##render{index}", (node.LayerMask & bit) != 0))
                    Try(() => MutateNode($"Change render layers of {node.Name}", node, () => node.LayerMask ^= bit));
            }
            ImGui.EndCombo();
        }
    }
}
