using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private readonly Dictionary<string, (DateTime Written, ShaderAsset? Asset)> _shaderAssets = new(StringComparer.Ordinal);
    private ILookup<string, Problem> _shaderProblems = Array.Empty<Problem>().ToLookup(problem => "");
    private long _shaderProblemVersion = -1;
    private ScriptChangeWatcher? _shaderWatcher;

    /// <summary>The declarations of a shader asset as its file has them now, or null when it cannot be read.</summary>
    private ShaderAsset? ShaderDeclarations(string key)
    {
        var written = File.GetLastWriteTimeUtc(Path.Combine(_project.Assets, key));
        if (_shaderAssets.TryGetValue(key, out var known) && known.Written == written) return known.Asset;
        ShaderAsset? asset = null;
        try { asset = _assets.ReadShader(key); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        _shaderAssets[key] = (written, asset);
        return asset;
    }

    /// <summary>The errors the last compile found in a shader, each with a link to its line.</summary>
    private void DrawShaderProblems(string key)
    {
        if (_shaderProblemVersion != _problems.Version)
        {
            _shaderProblemVersion = _problems.Version;
            _shaderProblems = _problems.Items().Where(problem => problem is { Source: ProblemSource.Shaders, File: not null }).ToLookup(problem => problem.File!, StringComparer.Ordinal);
        }
        foreach (var problem in _shaderProblems["Assets/" + key].Concat(_shaderProblems["Assets/" + ShaderAsset.WebTwin(key)]))
        {
            EditorWidgets.ErrorText(problem.Line > 0 ? $"{Path.GetFileName(problem.File)}:{problem.Line}: {problem.Message}" : problem.Message);
            if (ImGui.IsItemHovered()) EditorWidgets.SetTooltip("Click to open the line.");
            if (ImGui.IsItemClicked()) Try(() => OpenSource(problem.File!, problem.Line));
        }
    }

    /// <summary>Picks the shader of a surface. Values the new one does not declare go away.</summary>
    private void DrawShaderPicker(string label, JsonObject settings)
    {
        var shader = settings["shader"]?.GetValue<string>();
        if (PickAsset(label, "None", ref shader, _assetFiles.Where(ProjectAssets.IsShaderAsset)))
        {
            settings["shader"] = shader;
            var layout = shader is null ? null : ShaderDeclarations(shader)?.Layout;
            var kept = Values(settings, "shaderParameters")?.Where(entry => layout?.Find(entry.Key) is { } field && entry.Value.Fits(field.Parameter.Type));
            settings["shaderParameters"] = JsonSerializer.SerializeToNode(kept is null ? null : new ShaderValues(kept), Workspace.Json);
        }
        if (shader is not null) DrawShaderProblems(shader);
    }

    /// <summary>The parameters of the shader a surface picked, over what its parents set. An instance has a checkbox on each.</summary>
    private void DrawSurfaceShaderParameters(JsonObject settings, bool instance)
    {
        if (settings["shader"]?.GetValue<string>() is not { } shader || ShaderDeclarations(shader) is not { } asset) return;
        var parents = Values(settings, "inheritedShaderParameters");
        DrawShaderValues(asset.Layout.Definitions, settings, "shaderParameters",
            parameter => parents?.TryGetValue(parameter.Name, out var value) == true && value.Fits(parameter.Type) ? value : parameter.DefaultValue,
            instance ? "Untick to follow the parent." : null, "shaderParameters");
    }

    /// <summary>
    /// A row for each parameter, which edits the object of values in <paramref name="field"/>. A parameter without a value there
    /// shows <paramref name="under"/>. With <paramref name="untick"/>, each row has a checkbox that says whether it is set.
    /// </summary>
    private void DrawShaderValues(IReadOnlyList<ShaderParameter> definitions, JsonObject settings, string field, Func<ShaderParameter, ShaderValue> under,
        string? untick, string path)
    {
        var values = Values(settings, field);
        foreach (var parameter in definitions)
        {
            ImGui.PushID(parameter.Name);
            var own = default(ShaderValue);
            var set = values?.TryGetValue(parameter.Name, out own) == true && own.Fits(parameter.Type);
            var value = set ? own : under(parameter);
            if (untick is not null)
            {
                if (EditorWidgets.Toggle("##override", ref set)) Write(set ? value : null);
                EditorWidgets.SetItemTooltip(set ? untick : "Tick to change the value here only.");
                ImGui.SameLine();
            }
            ImGui.BeginDisabled(untick is not null && !set);
            if (DrawShaderValue(parameter, ref value)) Write(value);
            ImGui.EndDisabled();
            if (_mixedFields.Contains($"{path}.{parameter.Name}")) EditorWidgets.MarkMixed();
            ImGui.PopID();

            // Null takes the value away, also where an edit is merged into the settings of other objects.
            void Write(ShaderValue? changed)
            {
                if (settings[field] is not JsonObject document) settings[field] = document = new JsonObject();
                // A texture taken away here is white, not the parent's.
                if (changed is { Type: ShaderParameterType.Texture, Image: null }) changed = ShaderValue.FromImage(untick is null ? null : "");
                document[parameter.Name] = changed is null or { Type: ShaderParameterType.Texture, Image: null } ? null
                    : JsonSerializer.SerializeToNode(changed.Value, Workspace.Json);
            }
        }
    }

    private bool DrawShaderValue(ShaderParameter parameter, ref ShaderValue value)
    {
        var label = ComponentEditing.FieldLabel(parameter.Name.TrimStart('_') is { Length: > 0 } name ? name : parameter.Name);
        var vector = value.Vector;
        bool changed;
        switch (parameter.Type)
        {
            case ShaderParameterType.Float when parameter is { Minimum: { } minimum, Maximum: { } maximum }:
                changed = EditorWidgets.SliderFloat(label, ref vector.X, minimum, maximum);
                break;
            case ShaderParameterType.Float: changed = EditorWidgets.DragFloat(label, ref vector.X, 0.02f); break;
            case ShaderParameterType.Toggle:
                var on = vector.X != 0;
                changed = EditorWidgets.CheckProperty(label, ref on);
                vector.X = on ? 1 : 0;
                break;
            case ShaderParameterType.Vector2:
                var pair = new Vector2(vector.X, vector.Y);
                changed = EditorWidgets.DragFloat2(label, ref pair, 0.02f);
                vector = new(pair, 0, 0);
                break;
            case ShaderParameterType.Vector3:
                var triple = new Vector3(vector.X, vector.Y, vector.Z);
                changed = EditorWidgets.DragFloat3(label, ref triple, 0.02f);
                vector = new(triple, 0);
                break;
            case ShaderParameterType.Vector4: changed = EditorWidgets.DragFloat4(label, ref vector, 0.02f); break;
            case ShaderParameterType.Color:
                changed = EditorWidgets.ColorEdit4(label, ref vector, ImGuiColorEditFlags.HDR | ImGuiColorEditFlags.Float);
                break;
            default:
                var key = value.Image is { Length: > 0 } image ? image : value.Texture?.Key;
                if (!AssetCombo(label, value.Texture is { Key: null } ? "Runtime texture" : "White", ref key, hdr: false)) return false;
                value = ShaderValue.FromImage(key);
                return true;
        }
        if (changed) value = ShaderValue.Of(parameter.Type, vector);
        return changed;
    }

    /// <summary>What a shader declares, when its file is selected in the asset browser.</summary>
    private void DrawShaderAsset(string key)
    {
        EditorWidgets.Section(EditorIcon.FileCode, "Shader");
        DrawShaderProblems(key);
        if (ShaderDeclarations(key) is { } asset)
        {
            foreach (var parameter in asset.Layout.Definitions)
            {
                EditorWidgets.PropertyValue(parameter.Name);
                ImGui.TextUnformatted(parameter is { Minimum: { } minimum, Maximum: { } maximum } ? FormattableString.Invariant($"{parameter.Type}, {minimum:0.###} to {maximum:0.###}") : parameter.Type.ToString());
            }
            if (asset.Layout.Definitions.Count == 0) EditorWidgets.EmptyState("No parameters. Declare one with '#pragma parameter float amount = 0.5 range(0, 1)'.");
        }
        if (!_assets.Has(ShaderAsset.WebTwin(key)))
            EditorWidgets.WrappedText($"The browser draws the plain surface: {Path.GetFileName(ShaderAsset.WebTwin(key))} is missing beside this file.");
        if (EditorWidgets.Action("Open in IDE")) Try(() => OpenSource("Assets/" + key, 0));
        ImGui.SameLine();
        if (EditorWidgets.Action("Create material")) Try(() =>
        {
            var material = key[..^ShaderAsset.Extension.Length] + ProjectAssets.MaterialExtension;
            using (_project.Lock()) _assets.WriteMaterial(material, new SurfaceSettings { Shader = key }, overwrite: false);
            RefreshLists();
            SelectAsset(material);
            Report($"Created {material}");
        });
    }

    private static ShaderValues? Values(JsonObject settings, string field) => settings[field]?.Deserialize<ShaderValues>(Workspace.Json);
}
