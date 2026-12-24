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

    /// <summary>The live values of a material a script made. Those of a shader asset are edited in the material and the overrides.</summary>
    private void DrawCustomMaterial(CustomMaterial material)
    {
        if (material.Pipelines.Asset is not null && _play is null)
        {
            if (material.ShaderError is null) return;
            EditorWidgets.Section(EditorIcon.FileCode, "Custom shader");
            DrawShaderProblems(Path.GetRelativePath(_project.Assets, material.ShaderPath).Replace('\\', '/'));
            return;
        }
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
        if (error is not null) EditorWidgets.ErrorText(error);
    }

    private void DrawShaderParameters(ShaderParameters parameters)
    {
        foreach (var parameter in parameters.Definitions)
        {
            ImGui.PushID(parameter.Name);
            var value = parameters.Get(parameter.Name);
            if (DrawShaderValue(parameter, ref value))
                Try(() => parameters.Set(parameter.Name, value.Image is { } key ? ShaderValue.FromTexture(_graphics.ResolveTexture(key, srgb: false)) : value));
            ImGui.PopID();
        }
    }
}
