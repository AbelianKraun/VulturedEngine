using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private void DrawGroupInspector()
    {
        var nodes = SceneEditing.Traverse(_editScene.Root).Where(node => _selection.Ids.Contains(node.Id)).ToArray();
        var active = nodes.First(node => node.Id == _selection.Active);
        ImGui.TextUnformatted($"{nodes.Length} objects selected");
        ImGui.TextWrapped($"Active: {active.Name}");
        var visible = nodes.All(node => node.Visible);
        if (EditorWidgets.CheckProperty("Visible", ref visible)) Try(() => Mutate("Change group visibility", () =>
        {
            foreach (var node in nodes) node.Visible = visible;
        }, nodes: nodes));

        EditorWidgets.Section(EditorIcon.Move, "Transform");
        ImGui.TextWrapped("Changes use the active object's values as a reference.");
        var position = active.Transform.Position;
        var rotation = active.Transform.Rotation;
        var target = rotation;
        var scale = active.Transform.Scale;
        DragEdit("group position", EditorWidgets.DragFloat3("Position", ref position, 0.025f), () =>
        {
            var delta = position - active.Transform.Position;
            foreach (var node in nodes) node.Transform.Position += delta;
        }, nodes, $"Move {nodes.Length} objects");
        DragEdit("group rotation", EditorWidgets.RotationField("Rotation (°)", ref target), () =>
        {
            var delta = Quaternion.Conjugate(rotation) * target;
            foreach (var node in nodes) node.Transform.Rotation = Quaternion.Normalize(node.Transform.Rotation * delta);
        }, nodes, $"Rotate {nodes.Length} objects");
        DragEdit("group scale", EditorWidgets.DragFloat3("Scale", ref scale, 0.025f), () =>
        {
            var delta = scale - active.Transform.Scale;
            foreach (var node in nodes) node.Transform.Scale += delta;
        }, nodes, $"Scale {nodes.Length} objects");
        if (EditorWidgets.Action("Delete selection", EditorTone.Danger)) RequestGroupDelete();
    }
}
