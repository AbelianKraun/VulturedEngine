using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    /// <summary>
    /// The layer list of a Dynamic layers card, edited like spline control points: one folding section per layer, with
    /// buttons to move it in the blend order or remove it, and Add layer below. Any change writes the whole list back.
    /// </summary>
    private void DrawDynamicLayers(JsonObject settings, string name, DynamicLayer[] layers)
    {
        if (!EditorWidgets.TreeSection(EditorIcon.Layers, $"Layers ({layers.Length} of {DynamicLayersSettings.MaxLayers})")) return;
        var next = layers;
        for (var index = 0; index < layers.Length; index++)
        {
            ImGui.PushID(index);
            if (EditorWidgets.TreeSection(EditorIcon.Layers, $"{index + 1}. {layers[index].Name}###layer"))
            {
                if (DrawDynamicLayer(layers[index]) is { } edited) next = [.. layers[..index], edited, .. layers[(index + 1)..]];
                if (index > 0 && EditorWidgets.Action("Move up")) next = Swapped(layers, index, index - 1);
                if (index > 0) ImGui.SameLine();
                if (index < layers.Length - 1 && EditorWidgets.Action("Move down")) next = Swapped(layers, index, index + 1);
                if (index < layers.Length - 1) ImGui.SameLine();
                if (EditorWidgets.Action("Remove layer", EditorTone.Danger)) next = [.. layers[..index], .. layers[(index + 1)..]];
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (layers.Length < DynamicLayersSettings.MaxLayers && EditorWidgets.Action("Add layer"))
            next = [.. layers, new DynamicLayer { Name = $"Layer {layers.Length + 1}" }];
        if (next != layers) settings[name] = JsonSerializer.SerializeToNode(next, Workspace.Json);
        ImGui.TreePop();

        static DynamicLayer[] Swapped(DynamicLayer[] layers, int a, int b)
        {
            var copy = layers.ToArray();
            (copy[a], copy[b]) = (copy[b], copy[a]);
            return copy;
        }
    }

    /// <summary>The fields of one layer; Tiling shows only with a texture, Seed and Pattern scale only for Splotches.</summary>
    private DynamicLayer? DrawDynamicLayer(DynamicLayer layer)
    {
        var edited = layer;
        var text = layer.Name;
        if (EditorWidgets.InputText("Name", ref text, 128)) edited = edited with { Name = text };
        var color = new Vector3(layer.Color.X, layer.Color.Y, layer.Color.Z);
        if (EditorWidgets.ColorEdit3("Color", ref color, ColorFlags)) edited = edited with { Color = new Vector4(color, 1) };
        var texture = layer.Texture;
        if (AssetCombo("Texture", "None", ref texture, hdr: false)) edited = edited with { Texture = texture };
        if (layer.Texture is not null)
        {
            var tiling = layer.Tiling;
            if (EditorWidgets.DragFloat("Tiling", ref tiling, 0.05f, 0.01f, 1024)) edited = edited with { Tiling = tiling };
        }
        var roughness = layer.Roughness;
        if (EditorWidgets.DragFloat("Roughness", ref roughness, 0.01f, 0, 1)) edited = edited with { Roughness = roughness };
        var metallic = layer.Metallic;
        if (EditorWidgets.DragFloat("Metallic", ref metallic, 0.01f, 0, 1)) edited = edited with { Metallic = metallic };
        var opacity = layer.Opacity;
        if (EditorWidgets.DragFloat("Opacity", ref opacity, 0.01f, 0, 1)) edited = edited with { Opacity = opacity };
        var coverage = layer.Coverage;
        if (EditorWidgets.DragFloat("Coverage", ref coverage, 0.01f, 0, 1)) edited = edited with { Coverage = coverage };
        var pattern = layer.Pattern;
        if (EnumCombo("Pattern", ref pattern)) edited = edited with { Pattern = pattern };
        if (layer.Pattern == LayerPattern.Splotches)
        {
            var seed = layer.Seed;
            if (EditorWidgets.DragInt("Seed", ref seed, 1)) edited = edited with { Seed = seed };
            var scale = layer.Scale;
            if (EditorWidgets.DragFloat("Pattern scale", ref scale, 0.05f, 0.01f, 1000)) edited = edited with { Scale = scale };
        }
        return edited == layer ? null : edited;
    }
}
