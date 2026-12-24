using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    /// <summary>
    /// The row of one override of a Post volume: a checkbox and, while it is ticked, the value. Ticking starts from the
    /// scene's value. False for the fields that are not overrides.
    /// </summary>
    private bool DrawPostOverride(Node node, ComponentType type, ComponentField field, JsonObject settings)
    {
        if (field.Type == field.Value && field.Type != typeof(string)) return false;
        var heading = field.Name switch
        {
            "exposure" => "Exposure",
            "toneMapping" => "Color grading",
            "bloomStrength" => "Bloom and finish",
            "depthOfField" => "Lens",
            "fogDensity" => "Fog",
            "transparency" => "Transparency",
            _ => null,
        };
        if (heading is not null) EditorWidgets.Section(EditorIcon.Settings, heading);

        var label = ComponentEditing.FieldLabel(type, field.Name);
        var on = settings[field.Name] is not null;
        if (!on)
        {
            if (EditorWidgets.Toggle($"{label}##override", ref on)) settings[field.Name] = PostVolumeEditing.SceneValue(_editScene.Rendering, field.Name);
            return true;
        }
        if (EditorWidgets.Toggle("##override", ref on))
        {
            settings[field.Name] = null;
            return true;
        }
        ImGui.SetItemTooltip("Untick to keep the value from below.");
        ImGui.SameLine();
        if (field.Name == "lut")
        {
            var key = settings["lut"]!.GetValue<string>() is { Length: > 0 } image ? image : null;
            if (AssetCombo(label, "None", ref key, hdr: false)) settings["lut"] = key ?? "";
        }
        else if (field.Value == typeof(bool))
        {
            var value = settings[field.Name]!.GetValue<bool>();
            if (!EditorWidgets.BeginCombo(label, value ? "On" : "Off")) return true;
            if (EditorWidgets.SelectionRow("On", value)) settings[field.Name] = true;
            if (EditorWidgets.SelectionRow("Off", !value)) settings[field.Name] = false;
            ImGui.EndCombo();
        }
        else DrawComponentField(node, type, field with { Type = field.Value }, settings);
        return true;
    }
}

internal static class PostVolumeEditing
{
    /// <summary>What the scene uses for the setting a Post volume field overrides, in the field's JSON form.</summary>
    public static JsonNode SceneValue(SceneRendering rendering, string field)
    {
        object? value = field switch
        {
            "exposure" => rendering.Exposure,
            "bloomStrength" => rendering.BloomStrength,
            "godRayStrength" => rendering.GodRayStrength,
            "lensFlareStrength" => rendering.LensFlareStrength,
            "fogDensity" => rendering.Fog.Density,
            "fogColor" => rendering.Fog.Albedo,
            "fogBeams" => rendering.Fog.BeamQuality,
            "transparency" => rendering.Transparency,
            "lut" => rendering.PostProcessing.Lut ?? "",
            _ => null,
        };
        // Every other override has the name of the post setting it replaces.
        return value is not null ? JsonSerializer.SerializeToNode(value, Workspace.Json)!
            : JsonSerializer.SerializeToNode(rendering.PostProcessing, Workspace.Json)![field]!.DeepClone();
    }
}
