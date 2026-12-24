using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private const string ModelSettingsHelp = "scale, unit (Meters, Centimeters, Millimeters, Inches, Feet), up and forward (PositiveX to NegativeZ), "
        + "hierarchy (Keep, Merge), normals and tangents (Import, Calculate), smoothingAngle, weld, optimizeOrder, generateLightmapUvs, "
        + "lodLevels (0 to 8 simplified versions of each mesh), lodReduction (share of triangles each level keeps, 0.1 to 0.9), "
        + "lodMaxDeviation (furthest a level may be from the mesh, as a share of its size), importAnimations, "
        + "clips (list of {name, source, start, end, loop, rootMotion, rootMotionVertical}), rootBone, materials (Import, UseExisting, None), "
        + "materialRemap (material name to material asset), collider (None, Box, Convex, Mesh), importCameras, importLights. Null restores a default.";

    private Operation[] ModelTools() =>
    [
        Sync("asset_model_report", "Report what a model holds and what importing it gives: triangles of each mesh and of its levels of detail, materials, textures, skeletons, clips, size in meters, "
            + "missing files, unsupported features and estimated memory. Reads a project asset, or a file outside the project before it is imported.", true, a =>
        {
            var key = a.TextOrNull("asset");
            if (key is null == a.TextOrNull("source") is null) throw new ArgumentException("Give either asset or source.");
            var settings = ModelSettings(a, key is null ? null : Assets.ImportSettings(key).Model ?? new());
            return key is null ? Assets.ReportModelFile(a.Text("source"), settings) : Assets.ReportModel(key, settings);
        }, [Value("asset", "Model path relative to Assets.", false), Value("source", "Local path of a model file outside the project.", false),
            new("settings", "object", "Import settings to report with, over the asset's own, without saving them: " + ModelSettingsHelp, false)]),
        Sync("asset_model_configure", "Change the import settings of a model and reimport it. Settings left out keep their value. Returns the settings and the new report.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var current = Assets.ImportSettings(key);
            var settings = ModelSettings(a, current.Model ?? new());
            Assets.SetImportSettings(key, current with { Model = settings });
            return new { settings, report = Assets.ReportModel(key) };
        }, [AssetPath(), new("settings", "object", ModelSettingsHelp)]),
        Change("model_variant", "Show a material variant of the model under a node. Variants are listed by asset_model_report.", (scene, a) =>
        {
            var node = SceneEditing.Find(scene, a.Id("nodeId"));
            ModelVariants.Set(node, a.TextOrNull("variant"), asset => Assets.Read(asset).Variants);
            return new { variant = ModelVariants.Current(node), variants = ModelVariants.List(node, asset => Assets.Read(asset).Variants) };
        }, [NodeId(), Value("variant", "Variant name. Omit for the model's own materials.", false)]),
    ];

    /// <summary>The settings of the call over <paramref name="current"/>, or over those of a new file.</summary>
    internal static ModelImportSettings ModelSettings(JsonElement a, ModelImportSettings? current)
    {
        current ??= ModelImportSettings.ForNewFiles;
        if (!a.TryGetProperty("settings", out var changes) || changes.ValueKind == JsonValueKind.Null) return current;
        if (changes.ValueKind != JsonValueKind.Object) throw new ArgumentException("Expected an object of model import settings.");
        var merged = JsonSerializer.SerializeToNode(current, Workspace.Json)!.AsObject();
        foreach (var change in changes.EnumerateObject())
        {
            if (!merged.ContainsKey(change.Name)) throw new ArgumentException($"Unknown model import setting '{change.Name}'. Use {string.Join(", ", merged.Select(field => field.Key))}.");
            if (change.Value.ValueKind == JsonValueKind.Null) merged.Remove(change.Name);
            else merged[change.Name] = JsonNode.Parse(change.Value.GetRawText());
        }
        var settings = merged.Deserialize<ModelImportSettings>(Workspace.Json)!;
        settings.Validate();
        return settings;
    }
}
