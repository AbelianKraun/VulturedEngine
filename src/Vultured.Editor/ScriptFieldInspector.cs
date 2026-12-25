using System.Numerics;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    /// <summary>The fields of the last script build that compiled, so a broken script leaves the inspector as it was.</summary>
    private Dictionary<string, ScriptField[]> _scriptFields = [];
    private string? _scriptFieldGesture;

    /// <summary>
    /// The fields of one behaviour. Each change writes to every selected node at once; a drag or a typed value is one undo step.
    /// </summary>
    private void DrawScriptFields(IReadOnlyList<Node> nodes, string type)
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
            DrawScriptField(nodes, type, field);
            ImGui.PopID();
        }
        var unused = nodes.SelectMany(node => ScriptFieldEditing.Unused(node, type, fields)).Distinct().ToArray();
        if (unused.Length == 0) return;
        ImGui.Spacing();
        ImGui.TextColored(EditorPalette.Muted, "Saved values the script does not use");
        foreach (var (_, reason) in unused) EditorWidgets.WrappedText(reason);
        if (EditorWidgets.Action("Remove unused values"))
            Try(() => Mutate($"Remove unused values of {type} from {MixedValues.Subject(nodes)}", () =>
            {
                foreach (var node in nodes)
                    foreach (var (name, _) in ScriptFieldEditing.Unused(node, type, fields)) node.ClearBehaviourField(type, name);
            }, nodes: nodes));
    }

    private void DrawScriptField(IReadOnlyList<Node> nodes, string type, ScriptField field)
    {
        var label = ComponentEditing.FieldLabel(field.Name.TrimStart('_') is { Length: > 0 } name ? name : field.Name);
        var saved = nodes.Any(node => node.StoredBehaviourField(type, field.Name) is not null);
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var shown = ScriptFieldEditing.Value(nodes[0], type, field);
        var mixed = ScriptFieldEditing.Mixed(nodes, type, field);

        EditorWidgets.RowPicked = false;
        var edited = EditScriptValue(nodes[0], field, label, shown, out var value);
        if (mixed.Count > 0)
        {
            var axes = field.PerMember ? "xyzw"[..((JsonObject)shown!).Count] : "";
            if (axes.Length == 0) EditorWidgets.MarkMixed();
            else EditorWidgets.MarkMixed(Enumerable.Range(0, axes.Length).Where(axis => mixed.Contains($"{field.Name}.{axes[axis]}")).Sum(axis => 1 << axis), axes.Length);
        }
        if (edited) Write(value, whole: false);
        else if (mixed.Count > 0 && !field.PerMember && (EditorWidgets.RowPicked || EnteredValue())) Write(shown, whole: true);

        var end = new Vector2(start.X + width, ImGui.GetItemRectMax().Y);
        // A dot before the value marks one saved on a node, as opposed to the script's default.
        if (saved)
            ImGui.GetWindowDrawList().AddCircleFilled(new Vector2(ImGui.GetItemRectMin().X - 5 * Scale, end.Y - ImGui.GetFrameHeight() / 2),
                2 * Scale, ImGui.GetColorU32(Accent));
        if (field.Tooltip is { } tooltip && ImGui.IsWindowHovered() && !ImGui.IsAnyItemActive()
            && ImGui.IsMouseHoveringRect(start, new Vector2(ImGui.GetItemRectMin().X, end.Y)))
            EditorWidgets.SetTooltip(tooltip);
        MarkOverride(start, nodes, $"behaviourFields/{type}/{field.Name}");
        if (!BeginFieldMenu(start, width)) return;
        DrawFieldClipboard(ValueClip.FieldKind(type, field), shown, label.ToLowerInvariant(), copied => Once(copied));
        if (mixed.Count > 0 && ImGui.MenuItem($"Use the value of {nodes[0].Name}")) Once(shown);
        if (ImGui.MenuItem("Reset to script default", "", false, saved)) Once(null);
        DrawOverrideMenu(nodes, $"behaviourFields/{type}/{field.Name}");
        ImGui.EndPopup();

        void Once(JsonNode? next)
        {
            _scriptFieldGesture = null;
            Write(next, whole: true);
            _scriptFieldGesture = null;
        }

        void Write(JsonNode? next, bool whole)
        {
            var gesture = $"{string.Join(',', nodes.Select(node => node.Id))}:{type}.{field.Name}";
            if (Escaped(nodes))
            {
                _cancelEdit |= _scriptFieldGesture == gesture;
                _scriptFieldGesture = null;
                return;
            }
            Try(() => Mutate($"Change {label.ToLowerInvariant()} of {MixedValues.Subject(nodes)}",
                () => ScriptFieldEditing.Set(_editScene, nodes, type, field, next, _assets, whole), _scriptFieldGesture == gesture, nodes));
            _scriptFieldGesture = gesture;
        }
    }

    private void DrawBehaviourClipboard(IReadOnlyList<Node> nodes, string type)
    {
        var fields = _scriptFields.GetValueOrDefault(type);
        if (ImGui.MenuItem("Copy values", "", false, fields is not null))
            CopyValues(ClipKind.Behaviour, type, ScriptFieldEditing.Copy(nodes[0], type, fields!), $"{type} of {nodes[0].Name}");
        var offer = PasteOffer(ClipKind.Behaviour);
        if (ImGui.MenuItem("Paste values", "", false, fields is not null && offer?.Of == type)) PasteBehaviour(nodes, type, fields!, offer!);
    }

    private void DrawPasteBehaviourAsNew(IReadOnlyList<Node> nodes)
    {
        if (PasteOffer(ClipKind.Behaviour) is not { } offer || !_scriptFields.TryGetValue(offer.Of, out var fields)) return;
        var targets = nodes.Where(node => !node.Behaviours.Contains(offer.Of)).ToArray();
        if (ImGui.MenuItem(EditorWidgets.Label(EditorIcon.Copy, $"Paste {offer.Of} as new"), "", false, targets.Length > 0))
            PasteBehaviour(targets, offer.Of, fields, offer);
        ImGui.Separator();
    }

    private void PasteBehaviour(IReadOnlyList<Node> nodes, string type, ScriptField[] fields, ValueClip clip) => Try(() =>
    {
        Mutate($"Paste {type} to {MixedValues.Subject(nodes)}", () =>
        {
            foreach (var node in nodes) SceneEditing.Bind(_editScene, node.Id, type, true);
            ScriptFieldEditing.Paste(_editScene, nodes, type, fields, clip.Value.AsObject(), _assets);
        }, nodes: nodes);
        Report($"Pasted {type} to {MixedValues.Subject(nodes)}");
    });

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
                    AssetKind.Graph => _assetFiles.Where(ProjectAssets.IsGraph),
                    AssetKind.Dialogue => _assetFiles.Where(ProjectAssets.IsDialogue),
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
