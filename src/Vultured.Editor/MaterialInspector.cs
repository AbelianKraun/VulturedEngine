using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    /// <summary>
    /// The settings of the selected material. An instance has a checkbox on each row: ticked where it overrides its parent,
    /// and unticking goes back to the parent's value.
    /// </summary>
    private void DrawMaterialAsset(string key, JsonObject material)
    {
        EditorWidgets.Section(EditorIcon.Settings, "Surface");
        var before = _play is null ? null : material.DeepClone().AsObject();
        if (_play is null) DrawMaterialParent(key, material);
        material = _materialDraft!;
        var instance = material["parent"] is not null;
        if (instance) ImGui.TextWrapped("Tick a setting to override the parent's.");
        DrawInherited(key, material, "shader", () => DrawShaderPicker("Custom shader", material));
        DrawSurfaceShaderParameters(material, instance);
        var surface = ComponentEditing.Find("material");
        foreach (var field in surface.Fields)
            if (field.Type != typeof(SurfaceGraph) && field.Type != typeof(ShaderValues) && field.Name != "shader" && ShowsMaterialField(field.Name, material))
                DrawInherited(key, material, field.Name, () => DrawComponentField(null, surface, field, material));
        if (material["shader"] is null) DrawInherited(key, material, "graph", () => DrawSurfaceGraph(material));
        if (before is not null)
        {
            if (!JsonNode.DeepEquals(before, material)) Try(() =>
            {
                // A value out of range leaves the last one that fits.
                _materialDraft = before;
                TuneMaterial(key, before, material);
                _materialDraft = material;
            });
            EditorWidgets.EmptyState("Every object of the game that uses this material shows the change. Stop asks whether to write it to the file.");
            return;
        }
        DrawSaveDraft("Save material", key, _material, static changed => ProjectAssets.ValidateValues(ProjectAssets.ParseMaterial(changed)),
            () => ProjectAssets.DescribeMaterial(_assets.ReadMaterial(key, out _)), changed =>
            {
                var settings = ProjectAssets.ParseMaterial(changed);
                _ = settings.Graph?.Compile();
                _assets.WriteMaterial(key, settings, overwrite: true);
            });
        ImGui.SameLine();
        if (EditorWidgets.Action("Create instance")) Try(() =>
        {
            string created;
            using (_project.Lock()) created = _assets.CreateMaterialInstance(key);
            RefreshLists();
            SelectAsset(created);
            Report($"Created {created}");
        });
        ImGui.SetItemTooltip("A new material that follows the saved values of this one until you override them.");
    }

    private void DrawMaterialParent(string key, JsonObject material)
    {
        var parent = material["parent"]?.GetValue<string>();
        var previous = parent;
        if (!PickAsset("Parent", "None", ref parent, _assetFiles.Where(file => ProjectAssets.IsMaterial(file) && file != key)) || parent == previous) return;
        Try(() => _materialDraft = ProjectAssets.DescribeMaterial(_assets.ChangeMaterialParent(key, ProjectAssets.ParseMaterial(material), parent)));
    }

    private void DrawInherited(string key, JsonObject material, string field, Action draw)
    {
        if (material["parent"] is null)
        {
            draw();
            return;
        }
        var property = ProjectAssets.MaterialFields[field];
        var overridden = Enum.Parse<MaterialProperties>(material["overridden"]!.GetValue<string>());
        var on = (overridden & property) != 0;
        ImGui.PushID(field);
        if (EditorWidgets.Toggle("##override", ref on)) Try(() =>
        {
            material["overridden"] = (overridden ^ property).ToString();
            // An instance with a shader of its own does not take values the parent set for another.
            if (property == MaterialProperties.Shader) material["inheritedShaderParameters"] = null;
            if (on) return;
            var inherited = ProjectAssets.DescribeMaterial(_assets.InheritMaterial(key, ProjectAssets.ParseMaterial(material)));
            material[field] = inherited[field]?.DeepClone();
            if (property == MaterialProperties.Shader) material["inheritedShaderParameters"] = inherited["inheritedShaderParameters"]?.DeepClone();
        });
        EditorWidgets.SetItemTooltip(on ? "Untick to follow the parent." : "Tick to override the parent's value.");
        ImGui.SameLine();
        ImGui.BeginDisabled(!on);
        draw();
        ImGui.EndDisabled();
        ImGui.PopID();
    }

    /// <summary>The values a Mesh Renderer draws in place of its material's: a checkbox each, and the value while it is ticked.</summary>
    private void DrawMaterialOverrides(Node? node, JsonObject settings, string name)
    {
        var count = (settings[name] as JsonObject)?.Count(entry => entry.Value is not null) ?? 0;
        if (!EditorWidgets.TreeSection(EditorIcon.Palette, count == 0 ? "Material overrides###overrides" : $"Material overrides ({count})###overrides")) return;
        ImGui.TextWrapped("Tick a value to change it on this object only. The material and the other objects that use it stay as they are.");
        var overrides = settings[name] as JsonObject ?? JsonSerializer.SerializeToNode(new MaterialOverrides(), Workspace.Json)!.AsObject();
        var surface = ComponentEditing.Find("material");
        JsonObject? drawn = null;
        foreach (var field in ComponentField.MaterialOverrideFields)
        {
            if (field.Type == typeof(ShaderValues))
            {
                if (node?.MeshRenderer?.SharedParameters is { } shared)
                    DrawShaderValues(shared.Definitions, overrides, field.Name, parameter => shared.Get(parameter.Name), "Untick to draw the material's value.", $"{name}.{field.Name}");
                continue;
            }
            ImGui.PushID(field.Name);
            var label = ComponentEditing.FieldLabel(surface, field.Name);
            if (field.Type == typeof(string))
            {
                var image = overrides[field.Name]?.GetValue<string>();
                if (AssetCombo(label, "Material's", ref image, hdr: false)) overrides[field.Name] = image;
            }
            else
            {
                var on = overrides[field.Name] is not null;
                if (EditorWidgets.Toggle(on ? "##override" : $"{label}##override", ref on))
                    overrides[field.Name] = on ? (drawn ??= MaterialEditing.DrawnValues(node))[field.Name]!.DeepClone() : null;
                else if (on)
                {
                    ImGui.SetItemTooltip("Untick to draw the material's value.");
                    ImGui.SameLine();
                    DrawComponentField(node, surface, field with { Type = field.Value }, overrides);
                }
            }
            MarkMixedField($"{name}.{field.Name}", field);
            ImGui.PopID();
        }
        if (count > 0 || overrides.Any(entry => entry.Value is not null)) settings[name] = overrides;
        ImGui.TreePop();
    }
}

internal static class MaterialEditing
{
    /// <summary>What <paramref name="node"/> draws now, by the names of the override fields.</summary>
    public static JsonObject DrawnValues(Node? node)
    {
        var values = node?.MeshRenderer?.Values;
        var defaults = new SurfaceSettings();
        var uv = values?.Uv ?? UvTransform.Identity;
        return JsonSerializer.SerializeToNode(values is not { } drawn ? defaults : defaults with
        {
            BaseColor = drawn.BaseColor, EmissiveColor = drawn.EmissiveColor, Metallic = drawn.Metallic, Roughness = drawn.Roughness,
            NormalStrength = drawn.NormalStrength, OcclusionStrength = drawn.OcclusionStrength, AlphaCutoff = drawn.AlphaCutoff,
            UvTiling = uv.Tiling, UvOffset = uv.Offset, UvRotation = uv.Rotation, UvScroll = uv.Scroll,
        }, Workspace.Json)!.AsObject();
    }
}
