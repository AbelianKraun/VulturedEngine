using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Animation;
using Vultured.Splines;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private Node? _componentNode;
    private ComponentType? _componentType;
    private JsonObject? _componentDraft;

    private void DrawComponents(Node node)
    {
        EditorWidgets.Section(EditorIcon.Layers, "Components");
        if (!ReferenceEquals(node, _componentNode))
        {
            _componentNode = node;
            _componentType = null;
            _componentDraft = null;
        }
        if (EditorWidgets.Toolbar(EditorIcon.Plus, "Add component")) ImGui.OpenPopup("Components");
        if (EditorWidgets.BeginPopup("Components"))
        {
            foreach (var type in ComponentEditing.Types)
                if (ImGui.MenuItem(type.Label, "", false, type.Get(node) is null))
                    EditComponent(node, type, type.Default);
            ImGui.EndPopup();
        }
        foreach (var type in ComponentEditing.Types)
            if (type.Get(node) is { } settings && EditorWidgets.SelectionRow(EditorWidgets.Label(ComponentIcon(type), type.Label), _componentType == type))
                EditComponent(node, type, settings);
        if (node.Components?.Body is not null) DrawColliderTools();
        if (_componentType is not { } current || _componentDraft is not { } draft) return;

        ImGui.PushID(current.Name);
        var visible = ImGui.BeginChild("##component", Vector2.Zero,
            ImGuiChildFlags.Borders | ImGuiChildFlags.AlwaysUseWindowPadding | ImGuiChildFlags.AutoResizeY);
        if (!visible)
        {
            ImGui.EndChild();
            ImGui.PopID();
            return;
        }

        var attached = current.Get(node) is not null;
        if (EditorWidgets.IconButton(EditorIcon.Ellipsis, "Component actions")) ImGui.OpenPopup("Component actions");
        ImGui.SameLine();
        EditorWidgets.Section(ComponentIcon(current), current.Label);
        if (EditorWidgets.BeginPopup("Component actions"))
        {
            if (ImGui.MenuItem("Detach", "", false, attached)) Try(() => MutateNode($"Detach {current.Label} from {node.Name}", node, () =>
            {
                current.Remove(node);
                _graphics.Bind(_editScene);
                _componentType = null;
            }));
            ImGui.EndPopup();
        }
        if (draft["enabled"] is JsonValue active && active.TryGetValue<bool>(out var enabled) &&
            EditorWidgets.CheckProperty("Enabled", ref enabled)) draft["enabled"] = enabled;
        if (current.DataType == typeof(MirrorPlane))
            ImGui.TextWrapped("Use a Plane mesh facing local +Y. Distortion uses the Surface material's normal map.");
        if (current.DataType == typeof(DecalSettings))
            ImGui.TextWrapped("Local +Z faces the receiver normal. Use -1 to preserve roughness or metallic, and 0 for Fade end to disable distance fade.");
        if (current.DataType == typeof(MeshRendererSettings) && ComponentEditing.MeshDriver(node.Components) is { } driver)
            ImGui.TextWrapped(driver == "Spline path"
                ? "The Spline path generates this mesh; the material below still applies."
                : $"{driver} replaces this mesh with its simulated surface in Play mode. The material below still applies.");
        if (current.DataType == typeof(ProjectorSettings))
            ImGui.TextWrapped("Projects along local −Z. Aspect 0 uses the image dimensions. Intensity is in candela (perspective) or lux (orthographic). Add a Video player to this node for playback in Play mode.");
        foreach (var field in current.Fields)
        {
            if (field.Name == "enabled" && field.Type == typeof(bool)) continue;
            if (current.Name == "electricArc")
            {
                var path = draft["mode"]?.GetValue<string>() == nameof(ElectricArcMode.Path);
                if (path && field.Name is ("endNode" or "endOffset" or "endNodeOffset")
                    || !path && field.Name is ("pathNode" or "pathStart" or "pathEnd")) continue;
                if (field.Name == "endOffset" && draft["endNode"] is not null
                    || field.Name == "endNodeOffset" && draft["endNode"] is null) continue;
                if (field.Name == "color")
                {
                    var color = draft["color"].Deserialize<Vector3>(Workspace.Json);
                    if (EditorWidgets.ColorEdit3("Color", ref color)) draft["color"] = JsonSerializer.SerializeToNode(color, Workspace.Json);
                    continue;
                }
            }
            if (current.Name == "model" && node.Components?.Animator is not null && field.Name != "asset") continue;
            if (current.Name is "model" or "animator" && field.Name == "clipIndex" && DrawClipChoice(node, draft)) continue;
            if (current.Name == "body" && field.Name == "layer")
            {
                var layer = draft["layer"]!.GetValue<int>();
                if (SelectLayer("Collision layer", Layers, ref layer)) draft["layer"] = layer;
                continue;
            }
            if (current.Name == "body")
            {
                var shape = draft["shape"]?.GetValue<string>();
                if (field.Name == "boxSize" && shape != nameof(BodyShape.Box)
                    || field.Name == "radius" && shape is not (nameof(BodyShape.Sphere) or nameof(BodyShape.Capsule))
                    || field.Name == "height" && shape != nameof(BodyShape.Capsule)) continue;
            }
            DrawComponentField(field, draft);
        }
        if (current.Name == "animator" || current.Name == "model" && node.Components?.Animator is null)
            DrawAnimationPreview(node, draft);
        if (current.Name == "camera" && draft["outputWidth"]!.GetValue<int>() == 0 && draft["outputHeight"]!.GetValue<int>() == 0)
            ImGui.TextWrapped("This camera draws into a region of the game window.");
        if (current.Name == "audio" && draft["clip"]?.GetValue<string>() is { } clip)
        {
            if (EditorWidgets.Action("Preview audio"))
                Try(() => PlayAudioPreview(clip, draft["gain"]!.GetValue<float>(), draft["pitch"]!.GetValue<float>()));
            if (_audioPreview is not null)
            {
                ImGui.SameLine();
                if (EditorWidgets.Action("Stop preview")) StopAudioPreview();
            }
        }
        if (EditorWidgets.Dialog("Apply component", EditorTone.Primary)) Try(() => MutateNode($"Apply {current.Label} to {node.Name}", node, () =>
        {
            current.Set(node, draft, _assets);
            _graphics.Bind(_editScene);
            Report($"{current.Label} applied");
        }));
        if (ImGui.GetWindowWidth() >= 270 * Scale) ImGui.SameLine();
        if (EditorWidgets.Dialog("Cancel")) _componentType = null;
        ImGui.EndChild();
        ImGui.PopID();
    }

    private static EditorIcon ComponentIcon(ComponentType type) => type.Name switch
    {
        "camera" => EditorIcon.Camera,
        "projector" => EditorIcon.Projector,
        "decal" => EditorIcon.Sticker,
        "audio" => EditorIcon.Volume2,
        "particles" or "trail" => EditorIcon.Sparkles,
        "flame" => EditorIcon.Flame,
        "electricArc" => EditorIcon.Zap,
        "path" or "follower" => EditorIcon.Spline,
        "widget" => EditorIcon.PanelsTopLeft,
        "meshRenderer" or "model" or "body" => EditorIcon.Box,
        _ => EditorIcon.Layers,
    };

    private void EditComponent(Node node, ComponentType type, object settings)
    {
        ResetAnimationPreview();
        _curveKey = -1;
        _curveDragRange = null;
        _componentType = type;
        _componentNode = node;
        _componentDraft = JsonSerializer.SerializeToNode(settings, type.DataType, Workspace.Json)!.AsObject();
    }

    private void DrawComponentField(ComponentField field, JsonObject settings)
    {
        var type = field.Type;
        var name = field.Name;
        var label = string.Concat(name.Select((character, index) => char.IsUpper(character) && index != 0 ? $" {character}" : character.ToString()));
        label = char.ToUpperInvariant(label[0]) + label[1..];
        var current = settings[name];
        if (type == typeof(MaterialLayers))
        {
            if (!EditorWidgets.TreeSection(EditorIcon.Layers, "Advanced material layers")) return;
            var layers = current?.AsObject() ?? JsonSerializer.SerializeToNode(MaterialLayers.Default, Workspace.Json)!.AsObject();
            foreach (var layer in ComponentField.MaterialLayerFields) DrawComponentField(layer, layers);
            if (current is null && layers.Deserialize<MaterialLayers>(Workspace.Json) != MaterialLayers.Default)
                settings[name] = layers;
            ImGui.TreePop();
        }
        else if (type == typeof(float))
        {
            var value = current!.GetValue<float>();
            EditorWidgets.PropertyValue(label, 104);
            if (EditorWidgets.DragFloat("##" + name, ref value, 0.02f)) settings[name] = value;
        }
        else if (type == typeof(int))
        {
            var value = current!.GetValue<int>();
            EditorWidgets.PropertyValue(label, 104);
            if (EditorWidgets.DragInt("##" + name, ref value, 1)) settings[name] = value;
        }
        else if (type == typeof(uint))
        {
            var value = current!.GetValue<uint>().ToString("X8");
            if (EditorWidgets.InputText(label + " (hex)", ref value, 9, ImGuiInputTextFlags.CharsHexadecimal)
                && uint.TryParse(value, System.Globalization.NumberStyles.HexNumber, null, out var mask))
                settings[name] = mask;
        }
        else if (type == typeof(byte))
        {
            var value = current!.GetValue<byte>().ToString("X2");
            if (EditorWidgets.InputText(label + " (hex)", ref value, 3, ImGuiInputTextFlags.CharsHexadecimal)
                && byte.TryParse(value, System.Globalization.NumberStyles.HexNumber, null, out var mask))
                settings[name] = mask;
        }
        else if (type == typeof(bool))
        {
            var value = current!.GetValue<bool>();
            if (EditorWidgets.CheckProperty(label, ref value)) settings[name] = value;
        }
        else if (type == typeof(Vector3))
        {
            var value = current.Deserialize<Vector3>(Workspace.Json);
            EditorWidgets.PropertyValue(label, 104);
            if (EditorWidgets.DragFloat3("##" + name, ref value, 0.025f)) settings[name] = JsonSerializer.SerializeToNode(value, Workspace.Json);
        }
        else if (type == typeof(Vector2))
        {
            var value = current.Deserialize<Vector2>(Workspace.Json);
            EditorWidgets.PropertyValue(label, 104);
            if (EditorWidgets.DragFloat2("##" + name, ref value, 0.025f)) settings[name] = JsonSerializer.SerializeToNode(value, Workspace.Json);
        }
        else if (type == typeof(Vector4))
        {
            var value = current.Deserialize<Vector4>(Workspace.Json);
            EditorWidgets.PropertyValue(label, 104);
            if (EditorWidgets.DragFloat4("##" + name, ref value, 0.025f)) settings[name] = JsonSerializer.SerializeToNode(value, Workspace.Json);
        }
        else if (type == typeof(Quaternion))
        {
            var rotation = current.Deserialize<Quaternion>(Workspace.Json);
            var value = new Vector4(rotation.X, rotation.Y, rotation.Z, rotation.W);
            EditorWidgets.PropertyValue(label, 104);
            if (EditorWidgets.DragFloat4("##" + name, ref value, 0.01f))
                settings[name] = JsonSerializer.SerializeToNode(new Quaternion(value.X, value.Y, value.Z, value.W), Workspace.Json);
        }
        else if (type == typeof(SplinePoint[])) DrawSplinePoints(settings, name, current!.Deserialize<SplinePoint[]>(Workspace.Json)!);
        else if (type == typeof(Keyframe[]))
            DrawKeyframes(settings, name, name == "curve" ? "Easing curve" : label,
                current!.Deserialize<Keyframe[]>(Workspace.Json)!);
        else if (type == typeof(string[]))
        {
            var text = string.Join('\n', current!.Deserialize<string[]>(Workspace.Json)!);
            if (EditorWidgets.InputTextMultiline(label, ref text, 4096, new Vector2(ImGui.GetContentRegionAvail().X * 0.62f, 66 * Scale)))
                settings[name] = JsonSerializer.SerializeToNode(text.Split('\n', StringSplitOptions.RemoveEmptyEntries), Workspace.Json);
        }
        else if (type.IsEnum && EditorWidgets.BeginCombo(label, current!.GetValue<string>()))
        {
            foreach (var value in Enum.GetNames(type))
                if (EditorWidgets.SelectionRow(value, value == current.GetValue<string>())) settings[name] = value;
            ImGui.EndCombo();
        }
        else if (type == typeof(string))
        {
            var value = current?.GetValue<string>();
            if (_componentType?.Name == "meshRenderer")
            {
                string[] choices = name == "mesh"
                    ? [.. SceneEditing.Primitives.Skip(1).Select(primitive => $"builtin:{primitive}")]
                    : ["builtin:Default", "builtin:Ground", .. _assetFiles.Where(ProjectAssets.IsMaterial).Select(file => MaterialAssets.Prefix + file)];
                if (!EditorWidgets.BeginCombo(label, value ?? "None")) return;
                if (EditorWidgets.SelectionRow("None", value is null)) settings[name] = null;
                foreach (var choice in value is null || choices.Contains(value) ? choices : [value, .. choices])
                    if (EditorWidgets.SelectionRow(choice, value == choice)) settings[name] = choice;
                ImGui.EndCombo();
            }
            else if (name is "clip" or "asset" or "module")
            {
                if (!EditorWidgets.BeginCombo(label, value ?? "None")) return;
                if (EditorWidgets.SelectionRow("None", value is null)) settings[name] = null;
                foreach (var asset in name == "clip" ? _audioClips : _models)
                    if (EditorWidgets.SelectionRow(asset, value == asset)) settings[name] = asset;
                ImGui.EndCombo();
            }
            else if (name is "bodyA" or "bodyB")
            {
                var choice = SceneEditing.Traverse(_editScene.Root).FirstOrDefault(node => node.Id.ToString() == value)?.Name;
                if (!EditorWidgets.BeginCombo(label, choice ?? (name == "bodyA" ? "Owner or world" : "World"))) return;
                if (EditorWidgets.SelectionRow("Default", value is null)) settings[name] = null;
                foreach (var body in SceneEditing.Traverse(_editScene.Root).Where(node => node.Components?.Body is not null))
                    if (EditorWidgets.SelectionRow($"{body.Name}##{body.Id}", value == body.Id.ToString())) settings[name] = body.Id.ToString();
                ImGui.EndCombo();
            }
            else if (name is "riverNode" or "monitorNode")
            {
                var candidates = SceneEditing.Traverse(_editScene.Root).Where(node => name == "riverNode"
                    ? node.Components?.River is not null : node.MeshRenderer?.Mesh is not null).ToArray();
                var choice = candidates.FirstOrDefault(node => node.Id.ToString() == value)?.Name;
                if (!EditorWidgets.BeginCombo(label, choice ?? (name == "riverNode" ? "This node" : "None"))) return;
                if (EditorWidgets.SelectionRow(name == "riverNode" ? "This node" : "None", value is null)) settings[name] = null;
                foreach (var node in candidates)
                    if (EditorWidgets.SelectionRow($"{node.Name}##{node.Id}", value == node.Id.ToString())) settings[name] = node.Id.ToString();
                ImGui.EndCombo();
            }
            else if (_componentType?.Name == "electricArc" && name is ("endNode" or "pathNode"))
            {
                var path = name == "pathNode";
                var fallback = path ? "This node" : "Local offset";
                var target = value is null ? null : ElectricArcState.ResolveNode(_editScene.Root, value);
                if (!EditorWidgets.BeginCombo(label, target?.Name ?? (value is null ? fallback : $"Missing: {value}"))) return;
                if (EditorWidgets.SelectionRow(fallback, value is null)) settings[name] = null;
                foreach (var candidate in SceneEditing.Traverse(_editScene.Root))
                    if (candidate != _componentNode && (!path || candidate.Components?.Path is not null)
                        && EditorWidgets.SelectionRow($"{candidate.Name}##{candidate.Id}", candidate == target))
                        settings[name] = candidate.Id.ToString();
                ImGui.EndCombo();
            }
            else if (name == "pathNode")
            {
                var target = SceneEditing.Traverse(_editScene.Root).FirstOrDefault(node => node.Id.ToString() == value)?.Name;
                if (!EditorWidgets.BeginCombo(label, target ?? "Choose a spline")) return;
                foreach (var path in SceneEditing.Traverse(_editScene.Root).Where(node => node.Components?.Path is not null))
                    if (EditorWidgets.SelectionRow($"{path.Name}##{path.Id}", value == path.Id.ToString())) settings[name] = path.Id.ToString();
                ImGui.EndCombo();
            }
            else if (name is "text" or "tooltip" or "placeholder" or "file")
            {
                var text = value ?? "";
                if (_componentType?.Name == "worldText" && name == "text")
                {
                    if (EditorWidgets.InputTextMultiline(label, ref text, 4096, new Vector2(-1, 70 * Scale))) settings[name] = text;
                }
                else if (EditorWidgets.InputText(label, ref text, 1024)) settings[name] = text.Length == 0 ? null : text;
            }
            else if (AssetCombo(label, "Default", ref value, hdr: false)) settings[name] = value;
        }
    }

    private static bool EnumCombo<T>(string label, ref T current) where T : struct, Enum
    {
        if (!EditorWidgets.BeginCombo(label, current.ToString())) return false;
        var previous = current;
        foreach (var value in Enum.GetValues<T>())
            if (EditorWidgets.SelectionRow(value.ToString(), value.Equals(current))) current = value;
        ImGui.EndCombo();
        return !previous.Equals(current);
    }

    private static void DrawSplinePoints(JsonObject settings, string name, SplinePoint[] points)
    {
        if (!EditorWidgets.TreeSection(EditorIcon.Layers, $"Control points ({points.Length})")) return;
        var changed = false;
        var remove = -1;
        for (var index = 0; index < points.Length; index++)
        {
            ImGui.PushID(index);
            if (EditorWidgets.TreeSection(EditorIcon.Layers, $"Point {index + 1}"))
            {
                var (position, roll, scale, handleIn, handleOut) = points[index];
                var edited = EditorWidgets.DragFloat3("Position", ref position, 0.05f);
                edited |= EditorWidgets.DragFloat("Roll (rad)", ref roll, 0.02f);
                edited |= EditorWidgets.DragFloat("Scale", ref scale, 0.02f, 0.001f, 1000);
                edited |= EditorWidgets.DragFloat3("Incoming handle", ref handleIn, 0.025f);
                edited |= EditorWidgets.DragFloat3("Outgoing handle", ref handleOut, 0.025f);
                if (edited)
                {
                    points[index] = new SplinePoint(position, roll, scale, handleIn, handleOut);
                    changed = true;
                }
                if (points.Length > 2 && EditorWidgets.Action("Remove point", EditorTone.Danger)) remove = index;
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (remove >= 0)
        {
            points = [.. points[..remove], .. points[(remove + 1)..]];
            changed = true;
        }
        if (points.Length < 256 && EditorWidgets.Action("Add control point"))
        {
            points = [.. points, new SplinePoint(points[^1].Position + Vector3.UnitX)];
            changed = true;
        }
        if (changed) settings[name] = JsonSerializer.SerializeToNode(points, Workspace.Json);
        ImGui.TreePop();
    }
}
