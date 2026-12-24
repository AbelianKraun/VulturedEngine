using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;
using Vultured.Player;

namespace Vultured.Editor;

/// <summary>The Underwater settings inside the Water component: their fields, labels, units and section of the inspector.</summary>
internal static class UnderwaterEditing
{
    /// <summary>Names and draws the nested fields as those of a component would be. It is no component of a node.</summary>
    internal static readonly ComponentType Type = new("underwater", "Underwater", typeof(UnderwaterSettings), _ => null, (config, _) => config, (_, _, _) => { });

    internal static string? Label(string key) => key switch
    {
        "underwater.enabled" => "Underwater view",
        "underwater.density" => "Murkiness",
        "underwater.lightFade" => "Light lost with depth",
        "underwater.reach" => "Depth (m), 0 auto",
        "underwater.godRays" => "God rays",
        "underwater.distortion" => "Sway",
        "underwater.particles" => "Floating specks",
        "underwater.causticsScale" => "Cell size (m)",
        "underwater.causticsDepth" => "Fade depth (m)",
        "underwater.causticsAbove" => "Caustics above",
        "underwater.muffleSound" => "Muffle sound",
        _ => null,
    };

    /// <summary>Hides what the other settings leave without effect.</summary>
    internal static bool Shows(string name, JsonObject settings) =>
        !(name is "density" or "lightFade" or "godRays" or "distortion" or "particles" && settings["enabled"]?.GetValue<bool>() == false
            || name is "causticsScale" or "causticsDepth" or "causticsAbove" && settings["caustics"]?.GetValue<float>() is 0);
}

internal sealed partial class EditorApp
{
    private void DrawUnderwater(Node? node, JsonObject water, string name)
    {
        if (!EditorWidgets.TreeSection(EditorIcon.Waves, "Underwater view and caustics")) return;
        var settings = water[name]!.AsObject();
        foreach (var field in UnderwaterEditing.Type.Fields)
        {
            if (!UnderwaterEditing.Shows(field.Name, settings)) continue;
            DrawComponentField(node, UnderwaterEditing.Type, field, settings);
            MarkMixedField($"{name}.{field.Name}", field);
        }
        ImGui.TreePop();
    }
}
