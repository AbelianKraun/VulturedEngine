using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private bool _shaderPanelOpen = true;

    private void DrawPlayShaders()
    {
        if (!_shaderPanelOpen) return;
        if (Renderer.CustomMaterialCount == 0 && Scene.Rendering.CustomPostProcessing.Count == 0) return;
        if (EditorWidgets.BeginPanel("Custom shaders", ref _shaderPanelOpen))
        {
            foreach (var node in SceneEditing.Traverse(Scene.Root))
            {
                if (node.MeshRenderer?.Material is not CustomMaterial material) continue;
                ImGui.PushID(node.Id.ToString());
                if (EditorWidgets.TreeSection(EditorIcon.FileCode, node.Name))
                {
                    DrawCustomMaterial(material);
                    ImGui.TreePop();
                }
                ImGui.PopID();
            }
            for (var i = 0; i < Scene.Rendering.CustomPostProcessing.Count; i++)
            {
                if (Scene.Rendering.CustomPostProcessing[i] is not { } pass) continue;
                ImGui.PushID(i);
                if (EditorWidgets.TreeSection(EditorIcon.FileCode, Path.GetFileName(pass.ShaderPath)))
                {
                    DrawShaderStatus(pass.ShaderPath, pass.ShaderVersion, pass.ShaderError);
                    var enabled = pass.Enabled;
                    if (EditorWidgets.CheckProperty("Enabled", ref enabled)) pass.Enabled = enabled;
                    var stage = pass.Stage;
                    if (EnumCombo("Stage", ref stage)) pass.Stage = stage;
                    DrawShaderParameters(pass.Parameters);
                    ImGui.TreePop();
                }
                ImGui.PopID();
            }
        }
        EditorWidgets.EndPanel();
    }

    private void DrawCustomMaterial(CustomMaterial material)
    {
        EditorWidgets.Section(EditorIcon.Layers, "Custom material");
        DrawShaderStatus(material.ShaderPath, material.ShaderVersion, material.ShaderError);
        var padding = material.VertexBoundsPadding;
        if (EditorWidgets.DragFloat("Bounds padding (m)", ref padding, 0.01f, 0, float.MaxValue))
            material.VertexBoundsPadding = padding;
        DrawShaderParameters(material.Parameters);
    }

    private static void DrawShaderStatus(string path, int version, string? error)
    {
        ImGui.TextWrapped($"{path} (v{version})");
        if (error is not null) ImGui.TextWrapped(error);
    }

    private void DrawShaderParameters(ShaderParameters parameters)
    {
        foreach (var (name, type) in parameters.Definitions)
        {
            switch (type)
            {
                case ShaderParameterType.Float:
                    var scalar = parameters.GetFloat(name);
                    if (EditorWidgets.DragFloat(name, ref scalar, 0.02f)) parameters.SetFloat(name, scalar);
                    break;
                case ShaderParameterType.Vector2:
                    var pair = parameters.GetVector2(name);
                    if (EditorWidgets.DragFloat2(name, ref pair, 0.02f)) parameters.SetVector(name, pair);
                    break;
                case ShaderParameterType.Vector3:
                    var triple = parameters.GetVector3(name);
                    if (EditorWidgets.DragFloat3(name, ref triple, 0.02f)) parameters.SetVector(name, triple);
                    break;
                case ShaderParameterType.Vector4:
                    var vector = parameters.GetVector4(name);
                    if (EditorWidgets.DragFloat4(name, ref vector, 0.02f)) parameters.SetVector(name, vector);
                    break;
                case ShaderParameterType.Color:
                    var color = parameters.GetColor(name);
                    if (EditorWidgets.ColorEdit4(name, ref color, ImGuiColorEditFlags.HDR | ImGuiColorEditFlags.Float))
                        parameters.SetColor(name, color);
                    break;
                case ShaderParameterType.Texture:
                    var texture = parameters.GetTexture(name);
                    var key = texture?.Key;
                    if (AssetCombo(name, texture is null ? "Default" : "Runtime texture", ref key, hdr: false))
                        Try(() => parameters.SetTexture(name, key is null ? null : _graphics.ResolveTexture(key, srgb: false)));
                    if (texture is not null && EditorWidgets.Action($"Reset##{name}")) parameters.SetTexture(name, null);
                    break;
            }
        }
    }
}
