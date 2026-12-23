using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private sealed record PresetDraft(ComponentType Type, object Settings)
    {
        public string Name = "";
        public bool Default;
    }

    private const string PresetDialog = "Save preset";
    private ComponentPreset[] _presets = [];
    private PresetDraft? _presetDraft;

    private void DrawPresetMenu(IReadOnlyList<Node> nodes, ComponentType type)
    {
        ImGui.Separator();
        var presets = Array.FindAll(_presets, preset => preset.Type == type);
        if (EditorWidgets.BeginMenu("Apply preset", presets.Length > 0))
        {
            foreach (var preset in presets)
            {
                if (ImGui.MenuItem($"{DisplayName(preset.Name)}##{preset.Key}")) ApplyPreset(preset, nodes);
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(preset.Key);
            }
            ImGui.EndMenu();
        }
        if (EditorWidgets.BeginMenu("New components start with", presets.Length > 0))
        {
            if (ImGui.MenuItem("Built-in values", "", !presets.Any(preset => preset.Default))) SetDefaultPreset(type, null);
            foreach (var preset in presets)
                if (ImGui.MenuItem($"{DisplayName(preset.Name)}##{preset.Key}", "", preset.Default)) SetDefaultPreset(type, preset);
            ImGui.EndMenu();
        }
        if (ImGui.MenuItem("Save as preset…")) _presetDraft = new(type, type.Get(nodes[0])!);
    }

    private void ApplyPreset(ComponentPreset preset, IReadOnlyList<Node> nodes) => Try(() =>
    {
        if (nodes.Count == 0) throw new InvalidOperationException($"Select an object to apply {preset.Name}.");
        Mutate($"Apply preset {preset.Name} to {MixedValues.Subject(nodes)}", () =>
        {
            ComponentEditing.Apply(nodes, preset.Type, preset.Values, _assets);
            _graphics.Bind(_editScene);
        }, nodes: nodes);
        Report($"Applied {preset.Name} to {MixedValues.Subject(nodes)}");
    });

    private void SetDefaultPreset(ComponentType type, ComponentPreset? preset) => Try(() =>
    {
        using (_project.Lock()) ComponentPresets.SetDefault(_assets, type, preset);
        RefreshLists();
        Report($"A new {type.Label} starts with {preset?.Name ?? "the built-in values"}");
    });

    private void DrawPresetDialog()
    {
        if (_presetDraft is not { } draft) return;
        ImGui.OpenPopup(PresetDialog);
        if (!EditorWidgets.BeginDialog(PresetDialog, 400)) return;
        EditorWidgets.EmptyState($"{draft.Type.Label} preset in Assets/{ComponentPresets.Folder}");
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        var enter = EditorWidgets.InputTextWithHint("##presetName", "Name, such as Warm street lamp", ref draft.Name, 121, ImGuiInputTextFlags.EnterReturnsTrue);
        EditorWidgets.CheckProperty("Default for new ones", ref draft.Default);
        var name = draft.Name.Trim();
        var replaces = name.Length > 0 && _presets.Any(preset => preset.Key.Equals(ComponentPresets.KeyFor(name), StringComparison.OrdinalIgnoreCase));
        if (replaces) EditorWidgets.EmptyState($"Replaces the preset named {name}.");
        if ((EditorWidgets.Dialog(replaces ? "Replace" : "Save", EditorTone.Primary, name.Length > 0) || enter) && name.Length > 0) Try(() =>
        {
            using (_project.Lock())
            {
                var preset = ComponentPresets.Save(_assets, name, draft.Type, draft.Settings, overwrite: replaces);
                if (draft.Default) ComponentPresets.SetDefault(_assets, draft.Type, preset);
            }
            RefreshLists();
            Report($"Saved preset {name}");
            _presetDraft = null;
            ImGui.CloseCurrentPopup();
        });
        ImGui.SameLine();
        if (EditorWidgets.CancelDialog()) { _presetDraft = null; ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
    }

    /// <summary>What the Asset tab offers for a preset file.</summary>
    private void DrawPresetAsset(string key)
    {
        if (Array.Find(_presets, preset => preset.Key == key) is not { } preset) return;
        ImGui.BeginDisabled(_selection.Ids.Count == 0);
        if (EditorWidgets.Action("Apply to selection")) ApplyPreset(preset, InspectedNodes());
        ImGui.EndDisabled();
        if (_selection.Ids.Count == 0 && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            EditorWidgets.SetTooltip("Select objects to apply this preset.");
        if (EditorWidgets.Action(preset.Default ? "Use built-in values for new ones" : $"Start every new {preset.Type.Label} with this"))
            SetDefaultPreset(preset.Type, preset.Default ? null : preset);
    }
}
