using System.Numerics;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private string? _valueClipboard;
    private ValueClip? _pasteOffer;

    private void CopyValues(ClipKind kind, string of, JsonNode value, string description)
    {
        _valueClipboard = new ValueClip(kind, of, value).Write();
        // A scripted run leaves the clipboard of the person at the computer alone.
        if (!_automated) ImGui.SetClipboardText(_valueClipboard);
        Report($"Copied {description}");
    }

    /// <summary>
    /// The copied values when they are of this kind, from this or another editor. Call it inside an open menu: the clipboard is
    /// read once, as the menu appears.
    /// </summary>
    private ValueClip? PasteOffer(ClipKind kind)
    {
        if (ImGui.IsWindowAppearing())
            _pasteOffer = (_automated ? null : ValueClip.Parse(SystemClipboard())) ?? ValueClip.Parse(_valueClipboard);
        return _pasteOffer?.Kind == kind ? _pasteOffer : null;
    }

    private void DrawComponentClipboard(IReadOnlyList<Node> nodes, ComponentType type)
    {
        if (ImGui.MenuItem("Copy values"))
            Try(() => CopyValues(ClipKind.Component, type.Name, type.Serialize(type.Get(nodes[0])!), $"{type.Label} of {nodes[0].Name}"));
        var offer = PasteOffer(ClipKind.Component);
        if (ImGui.MenuItem("Paste values", "", false, offer?.Of == type.Name)) PasteComponent(nodes, type, offer!);
    }

    /// <summary>The entry on top of the Add component menu while a copied component fits nodes that lack it.</summary>
    private void DrawPasteAsNew(IReadOnlyList<Node> nodes)
    {
        if (PasteOffer(ClipKind.Component) is not { } offer
            || Array.Find(ComponentEditing.Types, candidate => candidate.Name == offer.Of) is not { } type) return;
        var targets = ComponentEditing.Lacking(nodes, type);
        if (ImGui.MenuItem(EditorWidgets.Label(EditorIcon.Copy, $"Paste {type.Label} as new"), "", false, targets.Length > 0))
            PasteComponent(targets, type, offer);
        ImGui.Separator();
    }

    private void PasteComponent(IReadOnlyList<Node> nodes, ComponentType type, ValueClip clip) => Try(() =>
    {
        Mutate($"Paste {type.Label} to {MixedValues.Subject(nodes)}", () =>
        {
            ComponentEditing.Apply(nodes, type, clip.Value.AsObject(), _assets);
            BindEdited();
        }, nodes: nodes);
        _componentAccordions.Set(type, true);
        Report($"Pasted {type.Label} to {MixedValues.Subject(nodes)}");
    });

    /// <summary>Opens the menu of the field drawn since <paramref name="start"/> on a right-click anywhere on its row. True while it is open.</summary>
    private static bool BeginFieldMenu(Vector2 start, float width)
    {
        var end = new Vector2(start.X + width, MathF.Max(start.Y, ImGui.GetCursorScreenPos().Y - ImGui.GetStyle().ItemSpacing.Y));
        if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(start, end) && ImGui.IsMouseReleased(ImGuiMouseButton.Right))
            ImGui.OpenPopup("Field actions");
        return EditorWidgets.BeginPopup("Field actions");
    }

    private void DrawFieldClipboard(string kind, JsonNode? value, string label, Action<JsonNode> paste)
    {
        if (ImGui.MenuItem("Copy value", "", false, value is not null)) CopyValues(ClipKind.Field, kind, value!, label);
        var offer = PasteOffer(ClipKind.Field);
        if (ImGui.MenuItem("Paste value", "", false, offer?.Of == kind)) paste(offer!.Value);
    }

    private void DrawComponentFieldMenu(Vector2 start, float width, IReadOnlyList<Node> nodes, ComponentCard card, ComponentField field,
        JsonNode? value, bool mixed)
    {
        if (!BeginFieldMenu(start, width)) return;
        DrawFieldClipboard(ValueClip.FieldKind(card.Type, field), value, ComponentEditing.FieldLabel(field.Name).ToLowerInvariant(), Write);
        if (mixed && ImGui.MenuItem($"Use the value of {nodes[0].Name}")) Write(value);
        DrawOverrideMenu(nodes, $"components/{card.Type.Section}/{field.Name}");
        ImGui.EndPopup();

        void Write(JsonNode? next)
        {
            _history.EndGesture();
            EditComponentField(nodes, card, field.Name, next, whole: true);
            card.EndGesture();
        }
    }

    private void DrawTransformMenu(IReadOnlyList<Node> nodes)
    {
        if (!EditorWidgets.BeginPopup("Transform actions")) return;
        if (ImGui.MenuItem("Copy transform")) CopyValues(ClipKind.Transform, "", TransformEditing.Copy(nodes[0]), $"the transform of {nodes[0].Name}");
        var offer = PasteOffer(ClipKind.Transform);
        if (ImGui.MenuItem("Paste transform", "", false, offer is not null))
            Try(() => Mutate($"Paste transform to {MixedValues.Subject(nodes)}", () => TransformEditing.Paste(nodes, offer!.Value.AsObject()), nodes: nodes));
        ImGui.Separator();
        if (ImGui.MenuItem("Reset local transform"))
            Try(() => Mutate($"Reset transform of {MixedValues.Subject(nodes)}", () =>
            {
                foreach (var node in nodes)
                    (node.Transform.Position, node.Transform.Rotation, node.Transform.Scale) = (Vector3.Zero, Quaternion.Identity, Vector3.One);
            }, nodes: nodes));
        ImGui.EndPopup();
    }

    /// <summary>One transform field. A drag changes every node by the same amount, and a typed number becomes the value on every node.</summary>
    private void DrawTransformField(IReadOnlyList<Node> nodes, TransformPart part, string label, float speed, string verb)
    {
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.PushID(label);
        var field = ImGui.GetID("angles");
        var before = part == TransformPart.Rotation ? EditorWidgets.ShownEuler(field, nodes[0].Transform.Rotation) : TransformEditing.Read(nodes[0], part);
        var value = before;
        var changed = EditorWidgets.DragFloat3(label, ref value, speed);
        if (changed && part == TransformPart.Rotation) EditorWidgets.KeepEuler(field, value);
        var mixed = TransformEditing.Mixed(nodes, part);
        EditorWidgets.MarkMixed(mixed, 3);
        DragEdit(part.ToString(), changed, () => TransformEditing.Change(nodes, part, value, typed: ImGui.GetIO().WantTextInput, before), nodes,
            $"{verb} {MixedValues.Subject(nodes)}");
        MarkOverride(start, nodes, part.ToString().ToLowerInvariant());
        if (BeginFieldMenu(start, width))
        {
            var name = part.ToString().ToLowerInvariant();
            var active = TransformEditing.Copy(nodes[0])[name]!;
            DrawFieldClipboard(part == TransformPart.Rotation ? "rotation" : "vector3", active, name, copied => Write($"Paste {name} to", copied));
            if (mixed != 0 && ImGui.MenuItem($"Use the value of {nodes[0].Name}")) Write($"Match {name} of", active);
            DrawOverrideMenu(nodes, name);
            ImGui.EndPopup();

            void Write(string action, JsonNode copied) => Try(() => Mutate($"{action} {MixedValues.Subject(nodes)}", () =>
            {
                foreach (var node in nodes)
                {
                    var transform = TransformEditing.Copy(node);
                    transform[name] = copied.DeepClone();
                    TransformEditing.Paste([node], transform);
                }
            }, nodes: nodes));
        }
        ImGui.PopID();
    }
}
