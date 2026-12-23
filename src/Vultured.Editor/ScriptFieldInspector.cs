using System.Numerics;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    /// <summary>The fields of the last script build that compiled, so a broken script leaves the inspector as it was.</summary>
    private Dictionary<string, ScriptField[]> _scriptFields = [];
    private string? _scriptFieldGesture;

    /// <summary>The fields of one behaviour. Each change writes to the node at once; a drag or a typed value is one undo step.</summary>
    private void DrawScriptFields(Node node, string type)
    {
        if (!_scriptFields.TryGetValue(type, out var fields))
        {
            EditorWidgets.EmptyState(_scriptJob is null ? "Compile the scripts to edit this behaviour's fields." : "Compiling C#…");
            return;
        }
        if (!ImGui.IsAnyItemActive()) _scriptFieldGesture = null;
        foreach (var field in fields)
        {
            if (field.Hidden) continue;
            if (field.Header is { } header) EditorWidgets.MenuHeading(header);
            ImGui.PushID(field.Name);
            DrawScriptField(node, type, field);
            ImGui.PopID();
        }
        var unused = ScriptFieldEditing.Unused(node, type, fields);
        if (unused.Count == 0) return;
        ImGui.Spacing();
        ImGui.TextColored(EditorPalette.Muted, "Saved values the script does not use");
        foreach (var (_, reason) in unused) ImGui.TextWrapped(reason);
        if (EditorWidgets.Action("Remove unused values"))
            Try(() => MutateNode($"Remove unused values of {type} from {node.Name}", node, () =>
            {
                foreach (var (name, _) in unused) node.ClearBehaviourField(type, name);
            }));
    }

    private void DrawScriptField(Node node, string type, ScriptField field)
    {
        var label = ComponentEditing.FieldLabel(field.Name.TrimStart('_') is { Length: > 0 } name ? name : field.Name);
        var saved = node.StoredBehaviourField(type, field.Name) is not null;
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;

        if (EditScriptValue(node, field, label, ScriptFieldEditing.Value(node, type, field), out var value))
        {
            var gesture = $"{node.Id}:{type}.{field.Name}";
            Try(() => MutateNode($"Change {label.ToLowerInvariant()} of {node.Name}", node,
                () => ScriptFieldEditing.Set(_editScene, node, type, field, value, _assets), mergeUndo: _scriptFieldGesture == gesture));
            _scriptFieldGesture = gesture;
        }

        var end = new Vector2(start.X + width, ImGui.GetItemRectMax().Y);
        // A dot before the value marks one saved on this node, as opposed to the script's default.
        if (saved)
            ImGui.GetWindowDrawList().AddCircleFilled(new Vector2(ImGui.GetItemRectMin().X - 5 * Scale, end.Y - ImGui.GetFrameHeight() / 2),
                2 * Scale, ImGui.GetColorU32(Accent));
        if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(start, end))
        {
            if (field.Tooltip is { } tooltip && !ImGui.IsAnyItemActive() && ImGui.IsMouseHoveringRect(start, new Vector2(ImGui.GetItemRectMin().X, end.Y)))
                EditorWidgets.SetTooltip(tooltip);
            if (ImGui.IsMouseReleased(ImGuiMouseButton.Right)) ImGui.OpenPopup("Field actions");
        }
        if (!EditorWidgets.BeginPopup("Field actions")) return;
        if (ImGui.MenuItem("Reset to script default", "", false, saved))
            Try(() => MutateNode($"Reset {label.ToLowerInvariant()} of {node.Name}", node, () => node.ClearBehaviourField(type, field.Name)));
        ImGui.EndPopup();
    }

    /// <summary>Draws the editor for the field's type and returns the value the user just entered in its saved form, or null for none.</summary>
    private bool EditScriptValue(Node owner, ScriptField field, string label, JsonNode? current, out JsonNode? value)
    {
        value = null;
        var read = current is null ? null : ScriptValue.Read(field.Kind, current);
        object? edited = null;
        switch (field.Kind)
        {
            case ScriptFieldKind.Boolean:
                var flag = (bool)read!;
                if (EditorWidgets.CheckProperty(label, ref flag)) edited = flag;
                break;
            case ScriptFieldKind.Integer:
                var integer = (int)read!;
                if (field is { Min: { } from, Max: { } to } ? EditorWidgets.SliderInt(label, ref integer, (int)Math.Ceiling(from), (int)Math.Floor(to))
                    : EditorWidgets.DragInt(label, ref integer, 1)) edited = integer;
                break;
            case ScriptFieldKind.Float:
                var single = (float)read!;
                if (field is { Min: { } low, Max: { } high } ? EditorWidgets.SliderFloat(label, ref single, (float)low, (float)high)
                    : EditorWidgets.DragFloat(label, ref single, 0.02f)) edited = field.Min is null ? single : Math.Clamp(single, (float)field.Min, (float)field.Max!);
                break;
            case ScriptFieldKind.Double:
                var number = (double)read!;
                if (field is { Min: { } least, Max: { } most } ? EditorWidgets.SliderDouble(label, ref number, least, most)
                    : EditorWidgets.DragDouble(label, ref number, 0.02f)) edited = number;
                break;
            case ScriptFieldKind.Text:
                var text = (string)read!;
                if (EditorWidgets.InputText(label, ref text, 4096)) edited = text;
                break;
            case ScriptFieldKind.Enum:
                edited = EditScriptEnum(field, label, (string)read!);
                break;
            case ScriptFieldKind.Vector2:
                var vector2 = (Vector2)read!;
                if (EditorWidgets.DragFloat2(label, ref vector2, 0.025f)) edited = vector2;
                break;
            case ScriptFieldKind.Vector3:
                var vector3 = (Vector3)read!;
                if (EditorWidgets.DragFloat3(label, ref vector3, 0.025f)) edited = vector3;
                break;
            case ScriptFieldKind.Vector4:
                var vector4 = (Vector4)read!;
                if (EditorWidgets.DragFloat4(label, ref vector4, 0.025f)) edited = vector4;
                break;
            case ScriptFieldKind.Rotation:
                var rotation = (Quaternion)read!;
                if (EditorWidgets.RotationField(label + " (°)", ref rotation)) edited = rotation;
                break;
            case ScriptFieldKind.Color:
                var color = (Vector3)read!;
                if (EditorWidgets.ColorEdit3(label, ref color, ColorFlags)) edited = color;
                break;
            case ScriptFieldKind.ColorAlpha:
                var rgba = (Vector4)read!;
                if (EditorWidgets.ColorEdit4(label, ref rgba, ColorFlags)) edited = rgba;
                break;
            case ScriptFieldKind.Asset:
                var key = read is string { Length: > 0 } path ? path : null;
                var choices = field.Asset switch
                {
                    AssetKind.Texture => _images,
                    AssetKind.Material => _assetFiles.Where(ProjectAssets.IsMaterial),
                    AssetKind.Model => _models,
                    AssetKind.Prefab => _assetFiles.Where(ProjectAssets.IsPrefab),
                    _ => _audioClips,
                };
                if (!PickAsset(label, "None", ref key, choices)) return false;
                value = ScriptValue.Write(field.Kind, key ?? "");
                return true;
            case ScriptFieldKind.Node:
                return PickScriptNode(owner, field, label, (Guid?)read, out value);
        }
        if (edited is null) return false;
        value = ScriptValue.Write(field.Kind, edited);
        return true;
    }

    private static string? EditScriptEnum(ScriptField field, string label, string current)
    {
        var set = current.Split(',', StringSplitOptions.TrimEntries);
        if (!EditorWidgets.BeginCombo(label, string.Join(", ", set.Select(ComponentEditing.FieldLabel)))) return null;
        string? edited = null;
        foreach (var name in field.Values!)
        {
            var on = set.Contains(name);
            if (!field.Flags)
            {
                if (EditorWidgets.SelectionRow($"{ComponentEditing.FieldLabel(name)}##{name}", on)) edited = name;
            }
            else if (EditorWidgets.Toggle($"{ComponentEditing.FieldLabel(name)}##{name}", ref on))
            {
                var names = field.Values.Where(value => value == name ? on : set.Contains(value)).ToArray();
                edited = names.Length == 0 ? "0" : string.Join(", ", names);
            }
        }
        ImGui.EndCombo();
        return edited;
    }

    private bool PickScriptNode(Node owner, ScriptField field, string label, Guid? current, out JsonNode? value)
    {
        value = null;
        var nodes = SceneEditing.Traverse(_editScene.Root);
        var preview = current is null ? "None" : nodes.FirstOrDefault(node => node.Id == current)?.Name ?? $"Missing: {current}";
        if (!EditorWidgets.BeginCombo(label, preview)) return false;
        var picked = EditorWidgets.SelectionRow("None", current is null) && current is not null;
        foreach (var node in nodes)
            if (EditorWidgets.SelectionRow($"{node.Name}{(node == owner ? " (this node)" : "")}##{node.Id}", node.Id == current) && node.Id != current)
            {
                value = ScriptValue.Write(field.Kind, node);
                picked = true;
            }
        ImGui.EndCombo();
        return picked;
    }

    /// <summary>Lists in the console the saved values of the open scene that the new script build no longer uses.</summary>
    private void ReportUnusedScriptValues()
    {
        foreach (var node in SceneEditing.Traverse(_editScene.Root))
            foreach (var type in node.Behaviours)
                if (_scriptFields.TryGetValue(type, out var fields))
                    foreach (var (_, reason) in ScriptFieldEditing.Unused(node, type, fields))
                        Log.Warning($"{type} on '{node.Name}' has an unused saved value. {reason}");
    }
}
