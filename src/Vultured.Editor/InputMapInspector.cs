using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private InputActionMap? _inputMapDraft;
    private string _controlSearch = "";

    /// <summary>Edits the draft of the selected input actions asset. Nothing reaches the file before Save.</summary>
    private void DrawInputMap(string key)
    {
        var map = _inputMapDraft!;
        for (var index = 0; index < map.Sets.Length; index++)
        {
            ImGui.PushID(index);
            var set = map.Sets[index];
            EditorWidgets.Section(EditorIcon.Keyboard, set.Name);
            map = map with { Sets = Replace(map.Sets, index, DrawInputSet(set)) };
            ImGui.PopID();
        }
        if (EditorWidgets.Action("Add set")) map = map with { Sets = [.. map.Sets, new(FreeName("Set", map.Sets.Select(set => set.Name)))] };
        _inputMapDraft = map;

        string? problem = null;
        try { map.Validate(); }
        catch (ArgumentException error) { problem = error.Message; }
        if (problem is not null) EditorWidgets.ErrorText(problem);
        ImGui.BeginDisabled(problem is not null);
        if (EditorWidgets.Action("Save input actions", EditorTone.Primary)) Try(() =>
        {
            using (_project.Lock()) _assets.WriteInputMap(key, map, overwrite: true);
            RefreshAssetResources();
            Report($"Saved {key}");
        });
        ImGui.EndDisabled();
        if (EditorWidgets.Action("Use in this project")) Try(() =>
        {
            _projectHeader = _project.SetInputMap(key);
            _projectInputMap = key;
            Report($"App.Input starts with {key}");
        });
    }

    private InputActionSet? DrawInputSet(InputActionSet set)
    {
        var name = set.Name;
        if (EditorWidgets.InputText("Set name", ref name, 64)) set = set with { Name = name };
        var enabled = set.Enabled;
        if (EditorWidgets.CheckProperty("On when the game starts", ref enabled)) set = set with { Enabled = enabled };
        for (var index = 0; index < set.Actions.Length; index++)
        {
            ImGui.PushID(index);
            var action = set.Actions[index];
            // The label may change while its name is typed; the id after ### may not.
            if (EditorWidgets.TreeRow(EditorIcon.Keyboard, $"{action.Name}  ({action.Type})###action", ImGuiTreeNodeFlags.SpanAvailWidth))
            {
                set = set with { Actions = Replace(set.Actions, index, DrawInputAction(action)) };
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (EditorWidgets.Action("Add action"))
            set = set with { Actions = [.. set.Actions, new(FreeName("Action", _inputMapDraft!.Sets.SelectMany(other => other.Actions).Select(action => action.Name)))] };
        ImGui.SameLine();
        return EditorWidgets.Action("Remove set", EditorTone.Danger) ? null : set;
    }

    private InputActionSettings? DrawInputAction(InputActionSettings action)
    {
        var name = action.Name;
        if (EditorWidgets.InputText("Action name", ref name, 64)) action = action with { Name = name };
        if (EditorWidgets.BeginCombo("Type", action.Type.ToString()))
        {
            foreach (var type in Enum.GetValues<InputActionType>())
                if (EditorWidgets.SelectionRow(type.ToString(), type == action.Type)) action = action with { Type = type };
            ImGui.EndCombo();
        }
        var role = action.Role;
        if (EnumCombo("Role", ref role)) action = action with { Role = role };
        ImGui.SetItemTooltip("Look follows the player's sensitivity and inverted look. Hold is a button that the player may turn into a toggle.");
        for (var index = 0; index < action.Bindings.Length; index++)
        {
            ImGui.PushID(index);
            ImGui.Separator();
            action = action with { Bindings = Replace(action.Bindings, index, DrawInputBinding(action, action.Bindings[index])) };
            ImGui.PopID();
        }
        ImGui.Separator();
        var parts = InputActionMap.Parts(action.Type);
        if (EditorWidgets.Action("Add binding")) action = action with { Bindings = [.. action.Bindings, new()] };
        if (parts.Length > 0)
        {
            ImGui.SameLine();
            if (EditorWidgets.Action("Add composite"))
                action = action with { Bindings = [.. action.Bindings, parts.Aggregate(new InputBinding(), (binding, part) => binding.With(part, ""))] };
        }
        return EditorWidgets.Action("Remove action") ? null : action;
    }

    private InputBinding? DrawInputBinding(InputActionSettings action, InputBinding binding)
    {
        foreach (var part in binding.IsComposite ? InputActionMap.Parts(action.Type) : new string?[] { null })
        {
            var path = binding.Part(part);
            var label = part is null ? "Control" : char.ToUpperInvariant(part[0]) + part[1..];
            if (DrawControlPicker(label, action.Type, part, ref path)) binding = binding.With(part, path ?? (part is null ? null : ""));
        }
        var zone = binding.DeadZone ?? 0;
        var automatic = binding.DeadZone is null;
        if (EditorWidgets.CheckProperty("Default dead zone", ref automatic)) binding = binding with { DeadZone = automatic ? null : GamepadActions.StickDeadZone };
        if (!automatic && EditorWidgets.DragFloat("Dead zone", ref zone, 0.005f, 0, 0.95f)) binding = binding with { DeadZone = zone };
        var scale = binding.Scale;
        if (EditorWidgets.DragFloat("Scale", ref scale, 0.01f, -100, 100)) binding = binding with { Scale = scale };
        return EditorWidgets.Action("Remove binding") ? null : binding;
    }

    private bool DrawControlPicker(string label, InputActionType type, string? part, ref string? path)
    {
        var changed = false;
        if (EditorWidgets.BeginCombo(label, string.IsNullOrEmpty(path) ? "None" : path))
        {
            if (ImGui.IsWindowAppearing())
            {
                _controlSearch = "";
                ImGui.SetKeyboardFocusHere();
            }
            EditorWidgets.Search("##controlSearch", "Search, or type Touch/Button:Jump", ref _controlSearch, 96);
            if (EditorWidgets.SelectionRow("None", string.IsNullOrEmpty(path))) (path, changed) = (null, true);
            // On-screen controls are not in the list, since the game names them.
            var typed = _controlSearch.Trim();
            if (typed.StartsWith("Touch/", StringComparison.OrdinalIgnoreCase) && typed.Contains(':') && InputControl.TryParse(typed, out var own)
                && own.Suits(type, part) && EditorWidgets.SelectionRow(own.Path)) (path, changed) = (own.Path, true);
            foreach (var control in InputControl.All)
                if (control.Suits(type, part) && (TextFilter.Matches(control.Path, _controlSearch) || TextFilter.Matches(control.DisplayName(), _controlSearch))
                    && EditorWidgets.SelectionRow(control.Path, control.Path == path)) (path, changed) = (control.Path, true);
            ImGui.EndCombo();
        }
        return changed;
    }

    private static T[] Replace<T>(T[] items, int index, T? item) where T : class =>
        ReferenceEquals(items[index], item) ? items : item is null ? [.. items[..index], .. items[(index + 1)..]] : [.. items[..index], item, .. items[(index + 1)..]];

    private static string FreeName(string stem, IEnumerable<string> taken)
    {
        var names = taken.ToHashSet(StringComparer.Ordinal);
        for (var number = 1; ; number++)
            if (!names.Contains($"{stem} {number}")) return $"{stem} {number}";
    }
}
