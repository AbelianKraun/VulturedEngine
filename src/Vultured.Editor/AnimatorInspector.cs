using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private uint _textDraftId;
    private string _textDraft = "";
    private AnimationMarker[]? _eventDraft;
    private JsonObject? _animatorJson;
    private AnimatorSettings _animatorSettings = new();
    private AnimationClip? _eventDraftClip;

    /// <summary>The Animator fields that need the model's clips and bones. False leaves the field to the general code.</summary>
    private bool DrawAnimatorField(IReadOnlyList<Node> nodes, ComponentType type, string name, JsonObject settings)
    {
        var node = nodes[0];
        if (name == "clipIndex") return DrawClipChoice(nodes, type, settings);
        if (name == "updateRates")
        {
            DrawUpdateRates(settings, settings[name]?.Deserialize<AnimatorUpdateRate[]>(Workspace.Json) ?? []);
            return true;
        }
        if (name == "controller")
        {
            var controller = settings[name]?.GetValue<string>();
            if (PickAsset("Controller", "None", ref controller, _assetFiles.Where(ProjectAssets.IsAnimatorController))) settings[name] = string.IsNullOrEmpty(controller) ? null : controller;
            if (settings[name]?.GetValue<string>() is { } open && EditorWidgets.Action("Open in Animator")) Try(() => OpenAnimator(open));
            return true;
        }
        if (name is not ("blendSpace" or "parameters" or "blendSpaces" or "layers" or "rootBone" or "constraints")) return false;
        // The card gives another object when the settings changed.
        if (!ReferenceEquals(_animatorJson, settings)) (_animatorJson, _animatorSettings) = (settings, settings.Deserialize<AnimatorSettings>(Workspace.Json)!);
        var animator = _animatorSettings;
        var instance = MatchesPreviewModel(node, settings) ? _graphics.InstanceFor(node) : null;
        string[] clips = instance is null ? [] : [.. instance.Clips.Where((clip, index) => !instance.IsShared(index) && clip != ModelInstance.Removed).Select(clip => clip.Name).Distinct(), .. SharedClips(animator.Asset, instance.Data)];
        var bones = instance?.Bones.Where(bone => bone.Length > 0).Distinct().ToArray() ?? [];
        var spaces = animator.BlendSpaces ?? [];
        switch (name)
        {
            case "blendSpace":
                if (spaces.Length == 0 && animator.BlendSpace is null) break;
                var start = animator.BlendSpace;
                if (NameCombo("Plays", "Clip", ref start, spaces.Select(space => space.Name))) settings[name] = start;
                break;
            case "parameters":
                DrawAnimatorParameters(settings, animator, ControllerParameters(animator.Controller));
                break;
            case "blendSpaces":
                DrawBlendSpaces(nodes, type, settings, animator, clips);
                break;
            case "layers":
                DrawAnimatorLayers(settings, animator, [.. clips, .. spaces.Select(space => space.Name)], bones);
                break;
            case "constraints":
                DrawAnimatorConstraints(settings, animator, instance, bones);
                break;
            case "rootBone":
                var bone = animator.RootBone;
                if (NameCombo("Root bone", "Topmost joint", ref bone, bones)) settings[name] = bone;
                break;
        }
        return true;
    }

    private (string? Key, DateTime Stamp, AnimatorControllerParameter[] Parameters) _controllerParameters;

    /// <summary>The parameters of the controller a component names, which it can start with other values.</summary>
    private AnimatorControllerParameter[] ControllerParameters(string? key)
    {
        if (string.IsNullOrEmpty(key)) return [];
        var stamp = File.GetLastWriteTimeUtc(_assets.TextureFile(key));
        if (_controllerParameters.Key == key && _controllerParameters.Stamp == stamp) return _controllerParameters.Parameters;
        AnimatorControllerParameter[] parameters = [];
        // One that is missing or broken is listed in Problems.
        try { parameters = _assets.ReadAnimatorController(key).Parameters; }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException) { }
        _controllerParameters = (key, stamp, parameters);
        return parameters;
    }

    private static void DrawAnimatorParameters(JsonObject settings, AnimatorSettings animator, AnimatorControllerParameter[] controlled)
    {
        var authored = animator.Parameters ?? [];
        string[] used = [.. controlled.Select(parameter => parameter.Name).Union(ParameterNames(animator.BlendSpaces ?? []))];
        var names = used.Union(authored.Select(parameter => parameter.Name)).ToArray();
        if (names.Length == 0 || !EditorWidgets.TreeSection(EditorIcon.Settings, $"Parameters ({names.Length})###parameters")) return;
        foreach (var name in names)
        {
            ImGui.PushID(name);
            var others = authored.Where(parameter => parameter.Name != name);
            var known = controlled.FirstOrDefault(parameter => parameter.Name == name);
            var value = authored.FirstOrDefault(parameter => parameter.Name == name)?.Value ?? known?.Value ?? 0;
            if (DrawParameterValue(name, known?.Kind ?? AnimatorParameterKind.Float, ref value)) Write([.. others, new(name, value)]);
            if (!used.Contains(name) && EditorWidgets.Action("Remove unused parameter", EditorTone.Danger)) Write([.. others]);
            ImGui.PopID();
        }
        ImGui.TreePop();

        void Write(AnimatorParameter[] parameters) => WriteArray(settings, "parameters", parameters);
    }

    /// <summary>The start value of a parameter: a number, or a switch for a bool. A trigger has none.</summary>
    private static bool DrawParameterValue(string name, AnimatorParameterKind kind, ref float value)
    {
        switch (kind)
        {
            case AnimatorParameterKind.Float: return EditorWidgets.DragFloat($"{name}##value", ref value, 0.02f);
            case AnimatorParameterKind.Int:
                var whole = (int)value;
                if (!EditorWidgets.DragInt($"{name}##value", ref whole, 0.1f)) return false;
                value = whole;
                return true;
            case AnimatorParameterKind.Bool:
                var on = value != 0;
                if (!EditorWidgets.CheckProperty($"{name}##value", ref on)) return false;
                value = on ? 1 : 0;
                return true;
            default:
                EditorWidgets.PropertyValue(name);
                ImGui.TextColored(Muted, "Trigger");
                return false;
        }
    }

    private static string[] ParameterNames(IEnumerable<BlendSpaceSettings> spaces) => [.. spaces
        .SelectMany(space => new[] { space.ParameterX, space.ParameterY }).OfType<string>().Where(name => name.Length > 0).Distinct()];

    private void DrawBlendSpaces(IReadOnlyList<Node> nodes, ComponentType type, JsonObject settings, AnimatorSettings animator, string[] clips)
    {
        var spaces = animator.BlendSpaces ?? [];
        if (!EditorWidgets.TreeSection(EditorIcon.Move3d, $"Blend spaces ({spaces.Length})###blendSpaces")) return;
        for (var index = 0; index < spaces.Length; index++)
        {
            var space = spaces[index];
            ImGui.PushID(index);
            if (EditorWidgets.TreeSection(EditorIcon.Move3d, $"{space.Name}###space"))
            {
                var name = space.Name;
                var renamed = CommitText("Name", ref name);
                var edited = DrawBlendSpace(space, clips);
                if (renamed && NameFits("blend space", name, spaces.Select(other => other.Name)))
                    Replace(space.Name, name, [.. spaces[..index], space with { Name = name }, .. spaces[(index + 1)..]]);
                else if (EditorWidgets.Action("Remove blend space", EditorTone.Danger))
                    Replace(space.Name, null, [.. spaces[..index], .. spaces[(index + 1)..]]);
                else if (edited != space) WriteArray<BlendSpaceSettings>(settings, "blendSpaces", [.. spaces[..index], edited, .. spaces[(index + 1)..]]);
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        ImGui.BeginDisabled(clips.Length == 0);
        if (EditorWidgets.Action("Add blend space"))
            WriteArray<BlendSpaceSettings>(settings, "blendSpaces",
                [.. spaces, new() { Name = Unused("Locomotion", spaces.Select(space => space.Name)), Points = [new() { Clip = clips[0] }] }]);
        ImGui.EndDisabled();
        ImGui.TreePop();

        // What plays the blend space follows its new name, or loses it, in the same undo step.
        void Replace(string name, string? next, BlendSpaceSettings[] list) => Try(() => Mutate($"Change blend spaces of {MixedValues.Subject(nodes)}", () =>
        {
            foreach (var node in nodes)
            {
                var own = (AnimatorSettings)type.Get(node)!;
                var layers = (own.Layers ?? []).Select(layer => layer.Motion == name ? layer with { Motion = next } : layer).ToArray();
                var patch = new JsonObject { ["blendSpace"] = own.BlendSpace == name ? next : own.BlendSpace };
                WriteArray(patch, "blendSpaces", list);
                WriteArray(patch, "layers", layers);
                type.Set(node, patch, _assets);
            }
            _graphics.Bind(_editScene);
        }, nodes: nodes));
    }

    private BlendSpaceSettings DrawBlendSpace(BlendSpaceSettings space, string[] clips)
    {
        var edited = space;
        var x = space.ParameterX;
        if (CommitText("Parameter", ref x) && NameFits("parameter", x, [])) edited = edited with { ParameterX = x };
        var plane = !string.IsNullOrEmpty(space.ParameterY);
        if (EditorWidgets.CheckProperty("Two parameters", ref plane)) edited = edited with { ParameterY = plane ? "direction" : null };
        if (!string.IsNullOrEmpty(space.ParameterY))
        {
            var y = space.ParameterY;
            if (CommitText("Second parameter", ref y) && NameFits("second parameter", y, [])) edited = edited with { ParameterY = y };
        }
        var points = space.Points;
        for (var index = 0; index < points.Length; index++)
        {
            ImGui.PushID(index);
            var point = points[index];
            var clip = point.Clip;
            if (NameCombo("Clip", null, ref clip!, clips)) Write(index, [point with { Clip = clip }]);
            var at = new System.Numerics.Vector2(point.X, point.Y);
            if (string.IsNullOrEmpty(space.ParameterY)
                    ? EditorWidgets.DragFloat($"At {space.ParameterX}", ref at.X, 0.02f)
                    : EditorWidgets.DragFloat2($"At {space.ParameterX}, {space.ParameterY}", ref at, 0.02f))
                Write(index, [point with { X = at.X, Y = at.Y }]);
            if (points.Length > 1 && EditorWidgets.Action("Remove clip", EditorTone.Danger)) Write(index, []);
            ImGui.PopID();
        }
        if (clips.Length > 0 && EditorWidgets.Action("Add clip"))
            Write(points.Length, [new() { Clip = clips.Except(points.Select(point => point.Clip)).FirstOrDefault(clips[0]),
                X = points.Select(point => point.X).DefaultIfEmpty(-1).Max() + 1 }]);
        return edited;

        void Write(int index, BlendPoint[] replacement) => edited = edited with
        {
            Points = [.. points[..index], .. replacement, .. points[Math.Min(points.Length, index + 1)..]],
        };
    }

    private void DrawAnimatorLayers(JsonObject settings, AnimatorSettings animator, string[] motions, string[] bones)
    {
        var layers = animator.Layers ?? [];
        if (!EditorWidgets.TreeSection(EditorIcon.Layers, $"Layers ({layers.Length})###layers")) return;
        var next = layers;
        for (var index = 0; index < layers.Length; index++)
        {
            ImGui.PushID(index);
            if (EditorWidgets.TreeSection(EditorIcon.Layers, $"{index + 1}. {layers[index].Name}###layer"))
            {
                var layer = DrawAnimatorLayer(layers[index], layers, motions, bones);
                if (layer != layers[index]) next = [.. layers[..index], layer, .. layers[(index + 1)..]];
                if (EditorWidgets.IconButton(EditorIcon.ChevronUp, "Move up", index > 0))
                    next = [.. layers[..(index - 1)], layers[index], layers[index - 1], .. layers[(index + 1)..]];
                ImGui.SameLine();
                if (EditorWidgets.IconButton(EditorIcon.ChevronDown, "Move down", index < layers.Length - 1))
                    next = [.. layers[..index], layers[index + 1], layers[index], .. layers[(index + 2)..]];
                ImGui.SameLine();
                if (EditorWidgets.Action("Remove layer", EditorTone.Danger)) next = [.. layers[..index], .. layers[(index + 1)..]];
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (EditorWidgets.Action("Add layer")) next = [.. layers, new() { Name = Unused("Upper body", layers.Select(layer => layer.Name)) }];
        if (next != layers) WriteArray(settings, "layers", next);
        ImGui.TreePop();
    }

    private AnimatorLayerSettings DrawAnimatorLayer(AnimatorLayerSettings layer, AnimatorLayerSettings[] layers, string[] motions, string[] bones)
    {
        var edited = layer;
        var name = layer.Name;
        if (CommitText("Name", ref name) && NameFits("layer", name, layers.Select(other => other.Name))) edited = edited with { Name = name };
        var motion = layer.Motion;
        if (NameCombo("Motion", "None (played by script)", ref motion, motions)) edited = edited with { Motion = motion };
        var weight = layer.Weight;
        if (EditorWidgets.SliderFloat("Weight", ref weight, 0, 1)) edited = edited with { Weight = Math.Clamp(weight, 0, 1) };
        var additive = layer.Additive;
        if (EditorWidgets.CheckProperty("Additive", ref additive)) edited = edited with { Additive = additive };
        var loop = layer.Loop;
        if (EditorWidgets.CheckProperty("Loop", ref loop)) edited = edited with { Loop = loop };
        var speed = layer.Speed;
        if (EditorWidgets.DragFloat("Speed", ref speed, 0.02f, 0, 100)) edited = edited with { Speed = speed };
        var mask = layer.Mask ?? [];
        for (var index = 0; index < mask.Length; index++)
        {
            ImGui.PushID(index);
            var bone = mask[index];
            if (NameCombo("Bone and below", "Remove from mask", ref bone, bones))
                edited = edited with { Mask = [.. mask[..index], .. bone is null ? Array.Empty<string>() : [bone], .. mask[(index + 1)..]] };
            ImGui.PopID();
        }
        string? added = null;
        if (NameCombo(mask.Length == 0 ? "Mask" : "Add to mask", mask.Length == 0 ? "Whole body" : "Choose a bone", ref added, bones.Except(mask)) && added is not null)
            edited = edited with { Mask = [.. mask, added] };
        return edited;
    }

    /// <summary>The Animator that plays this node in Play mode: what it is doing, and sliders for its parameters.</summary>
    private void DrawLiveAnimator(Animator animator)
    {
        if (animator.StateMachine is { } machine)
        {
            EditorWidgets.WrappedText($"State {machine.State}{(machine.Transition is { } moving ? $", {moving.Progress:P0} from {moving.From}" : "")}");
            if (EditorWidgets.Action("Open in Animator")) OpenAnimator(null);
        }
        var clip = animator.BlendSpace?.Name ?? (animator.ClipIndex >= 0 ? animator.Model.Clips[animator.ClipIndex].Name : "Rest pose");
        EditorWidgets.WrappedText(FormattableString.Invariant($"Playing {clip} at {animator.Position:0.00} s{(animator.Base.Fading ? ", fading in" : "")}"));
        foreach (var name in ParameterNames(animator.BlendSpaces.Select(space => space.Settings)).Union(animator.Parameters.Keys).ToArray())
        {
            var positions = animator.BlendSpaces.Select(space => space.Settings).SelectMany(space => space.Points
                .Select(point => space.ParameterX == name ? point.X : space.ParameterY == name ? point.Y : 0)).Append(animator.GetFloat(name));
            var value = animator.GetFloat(name);
            if (EditorWidgets.SliderFloat($"{name}##live", ref value, positions.Min(), MathF.Max(positions.Max(), positions.Min() + 0.01f)))
                animator.SetFloat(name, value);
        }
        foreach (var layer in animator.Layers.Skip(1))
        {
            var weight = layer.Weight;
            if (EditorWidgets.SliderFloat($"{layer.Name} weight##live", ref weight, 0, 1)) layer.Weight = Math.Clamp(weight, 0, 1);
        }
        foreach (var constraint in animator.Constraints)
        {
            var weight = constraint.Weight;
            if (EditorWidgets.SliderFloat($"{constraint.Name} weight##constraint", ref weight, 0, 1)) constraint.Weight = Math.Clamp(weight, 0, 1);
        }
    }

    /// <summary>
    /// The events of the clip in the preview, kept in the model's import settings, so every Animator that plays the model
    /// raises them. An edit is saved once it is complete, because saving imports the model again.
    /// </summary>
    private void DrawClipEvents(string asset, AnimationClip clip)
    {
        if (!EditorWidgets.TreeSection(EditorIcon.Clock, $"Events of {clip.Name} ({clip.Events.Count})###events")) return;
        if (_eventDraftClip != clip) (_eventDraftClip, _eventDraft) = (clip, [.. clip.Events]);
        var draft = _eventDraft!;
        AnimationMarker[]? save = null;
        for (var index = 0; index < draft.Length; index++)
        {
            ImGui.PushID(index);
            var name = draft[index].Name;
            if (CommitText("Event", ref name) && !string.IsNullOrWhiteSpace(name))
            {
                draft[index] = draft[index] with { Name = name };
                save = draft;
            }
            var time = draft[index].Time;
            if (EditorWidgets.DragFloat("At (s)", ref time, 0.005f, 0, clip.Duration)) draft[index] = draft[index] with { Time = Math.Clamp(time, 0, clip.Duration) };
            if (ImGui.IsItemDeactivatedAfterEdit()) save = draft;
            if (EditorWidgets.Action("Remove event", EditorTone.Danger)) save = [.. draft[..index], .. draft[(index + 1)..]];
            ImGui.PopID();
        }
        if (EditorWidgets.Action(FormattableString.Invariant($"Add event at {_previewTime:0.00} s"))) save = [.. draft, new("event", Math.Clamp(_previewTime, 0, clip.Duration))];
        ImGui.TreePop();
        if (save is null) return;
        _eventDraftClip = null;
        _keptPreviewTime = _previewTime;
        Try(() =>
        {
            using (_project.Lock()) _assets.SetAnimationEvents(asset, clip.Name, save);
            RefreshAssetResources();
            Report($"Saved the events of {clip.Name}");
        });
    }

    /// <summary>A text field that reports its value when the user leaves it, for names other settings refer to.</summary>
    private bool CommitText(string label, ref string value)
    {
        var id = ImGui.GetID(label);
        var text = _textDraftId == id ? _textDraft : value;
        EditorWidgets.InputText(label, ref text, 128);
        if (ImGui.IsItemActive()) (_textDraftId, _textDraft) = (id, text);
        else if (_textDraftId == id) _textDraftId = 0;
        if (!ImGui.IsItemDeactivatedAfterEdit() || text == value) return false;
        value = text;
        return true;
    }

    /// <summary>Whether a typed name can be taken. When it cannot, the status bar says why.</summary>
    private bool NameFits(string what, string name, IEnumerable<string> taken)
    {
        if (TextDraft.Refusal(what, name, taken) is not { } refusal) return true;
        Report(refusal, error: true);
        return false;
    }

    /// <summary>A choice of names, with <paramref name="none"/> for null when given. A name that is no longer in the list stays shown.</summary>
    private static bool NameCombo(string label, string? none, ref string? value, IEnumerable<string> names)
    {
        if (!EditorWidgets.BeginCombo(label, value ?? none ?? "")) return false;
        var picked = value;
        if (none is not null && EditorWidgets.SelectionRow(none, value is null)) picked = null;
        foreach (var name in names)
            if (EditorWidgets.SelectionRow($"{name}##{name}", name == value)) picked = name;
        ImGui.EndCombo();
        if (picked == value) return false;
        value = picked;
        return true;
    }

    private static string Unused(string name, IEnumerable<string> taken)
    {
        var names = taken.ToHashSet();
        var candidate = name;
        for (var number = 2; names.Contains(candidate); number++) candidate = $"{name} {number}";
        return candidate;
    }

    /// <summary>Stores a list, or null for an empty one, as the settings have it before anything is authored.</summary>
    private static void WriteArray<T>(JsonObject settings, string name, T[] items) =>
        settings[name] = items.Length == 0 ? null : JsonSerializer.SerializeToNode(items, Workspace.Json);
}
