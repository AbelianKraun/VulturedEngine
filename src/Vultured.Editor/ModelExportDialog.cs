using ImGuiNET;

namespace Vultured.Editor;

// File > Export as glTF, and the same command on nodes and prefabs.
internal sealed partial class EditorApp
{
    private const string ExportDialog = "Export as glTF";
    private bool _showExport;
    private bool _exportSelection;
    /// <summary>The prefab the dialog was opened on; null for the scene that is open.</summary>
    private string? _exportPrefab;
    private string _exportPath = "";
    private GltfExportSettings _exportSettings = new();

    private void ShowExportDialog(string? prefab = null, bool selection = false)
    {
        _exportPrefab = prefab;
        var nodes = SelectedSubtrees();
        _exportSelection = selection && nodes.Length > 0;
        var name = prefab is not null ? Path.GetFileName(prefab)[..^PrefabAssets.Extension.Length] : _exportSelection ? nodes[0].Name : Path.GetFileName(_sceneName);
        name = string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim();
        _exportPath = $"Exports/{(name.Length > 0 ? name : "Model")}{_exportSettings.Extension}";
        _showExport = true;
    }

    private void DrawExportDialog()
    {
        if (_showExport)
        {
            ImGui.OpenPopup(ExportDialog);
            _showExport = false;
        }
        if (!EditorWidgets.BeginDialog(ExportDialog, 460)) return;
        var settings = _exportSettings;
        if (_exportPrefab is null)
        {
            ImGui.BeginDisabled(SelectedSubtrees().Length == 0);
            EditorWidgets.Toggle("Only the selection", ref _exportSelection);
            ImGui.EndDisabled();
        }
        else EditorWidgets.EmptyState(_exportPrefab);

        Label("File");
        ImGui.SetNextItemWidth(-1);
        EditorWidgets.InputTextWithHint("##exportPath", "A path, or one relative to the project folder", ref _exportPath, 2048, ImGuiInputTextFlags.None);
        var container = settings.Container;
        if (Path.GetExtension(_exportPath.Trim().Trim('"')).ToLowerInvariant() is ".glb" or ".gltf") container = ModelExport.ContainerOf(_exportPath.Trim().Trim('"'));
        if (EnumCombo("Format", ref container)) _exportPath = Path.ChangeExtension(_exportPath.Trim().Trim('"'), container == GltfContainer.Glb ? ".glb" : ".gltf");
        // Another format goes back to what that format usually does with its images.
        settings = settings with { Container = container, EmbedTextures = container == settings.Container ? settings.EmbedTextures : null };
        if (ImGui.CollapsingHeader("Textures", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var (embed, format, quality, largest) = (settings.Embeds, settings.TextureFormat, settings.JpegQuality, settings.MaxTextureSize);
            if (EditorWidgets.Toggle("Inside the file", ref embed)) settings = settings with { EmbedTextures = embed };
            EnumCombo("Image format", ref format);
            if (format == GltfTextureFormat.Jpeg) EditorWidgets.SliderInt("JPEG quality", ref quality, 1, 100);
            EditorWidgets.DragInt("Largest side (0 = any)", ref largest, 8, 0, 16384);
            settings = settings with { TextureFormat = format, JpegQuality = Math.Clamp(quality, 1, 100), MaxTextureSize = Math.Clamp(largest, 0, 16384) };
        }
        if (ImGui.CollapsingHeader("Placement", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var (scale, axes, origin) = (settings.Scale, settings.Axes, settings.AtOrigin);
            EditorWidgets.DragFloat("Units per metre", ref scale, 0.1f, 1e-4f, 1e4f, "%.4g");
            EnumCombo("Axes", ref axes);
            EditorWidgets.Toggle("Move the first object to the origin", ref origin);
            settings = settings with { Scale = Math.Clamp(scale, 1e-4f, 1e4f), Axes = axes, AtOrigin = origin };
        }
        if (ImGui.CollapsingHeader("Contents", ImGuiTreeNodeFlags.DefaultOpen))
        {
            var (hidden, skins, animations, cameras, lights, modifiers) =
                (settings.IncludeHidden, settings.Skins, settings.Animations, settings.Cameras, settings.Lights, settings.ApplyModifiers);
            EditorWidgets.Toggle("Skeletons", ref skins);
            EditorWidgets.Toggle("Animation clips", ref animations);
            EditorWidgets.Toggle("Cameras", ref cameras);
            EditorWidgets.Toggle("Lights", ref lights);
            EditorWidgets.Toggle("Hidden objects", ref hidden);
            EditorWidgets.Toggle("Splines, cables and terrain as meshes", ref modifiers);
            settings = settings with { IncludeHidden = hidden, Skins = skins, Animations = animations, Cameras = cameras, Lights = lights, ApplyModifiers = modifiers };
            if (modifiers && _exportPrefab is null && !_exportSelection && _editScene.Landscape is not null)
            {
                var (cells, texture) = (settings.TerrainResolution, settings.TerrainTextureSize);
                EditorWidgets.DragInt("Terrain cells per side", ref cells, 4, 1, 2048);
                EditorWidgets.DragInt("Terrain texture size", ref texture, 8, 0, 8192);
                settings = settings with { TerrainResolution = Math.Clamp(cells, 1, 2048), TerrainTextureSize = Math.Clamp(texture, 0, 8192) };
            }
        }
        _exportSettings = settings;

        var file = _exportPath.Trim().Trim('"');
        var named = Path.GetExtension(file).ToLowerInvariant() is ".glb" or ".gltf" && Path.GetFileNameWithoutExtension(file).Length > 0;
        if (!named) EditorWidgets.ErrorText("The file ends in .glb or .gltf.");
        else if (File.Exists(Path.Combine(_project.PathOnDisk, file))) EditorWidgets.EmptyState("This replaces the file that is there.");
        if (EditorWidgets.Dialog("Export", EditorTone.Primary, Editing && named))
        {
            Try(() => StartExport(Path.Combine(_project.PathOnDisk, file)));
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (EditorWidgets.CancelDialog()) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();

        static void Label(string text) => ImGui.TextColored(EditorPalette.Muted, text);
    }

    /// <summary>Exports a copy of what is on screen, saved or not, while the editor stays usable.</summary>
    private void StartExport(string path)
    {
        var (prefab, settings) = (_exportPrefab, _exportSettings);
        var ids = _exportSelection && prefab is null ? SelectedSubtrees().Select(node => node.Id).ToArray() : null;
        var json = prefab is null ? SceneSerializer.Save(_editScene) : null;
        BeginJob(() =>
        {
            var scene = json is null ? _project.Load(prefab!).Scene : Workspace.Decode(json);
            return Task.FromResult(ModelExport.Write(scene, ids?.Select(id => SceneEditing.Find(scene, id)).ToArray(), new(_project.Assets), path, settings, overwrite: true));
        }, exported =>
        {
            var (export, files) = exported;
            var notes = export.Report.Notes;
            Report($"Exported {Path.GetFileName(files[0])}: {ModelExport.Summary(export.Report)}{(notes.Count > 0 ? $". {notes.Count} {(notes.Count == 1 ? "note" : "notes")} in the console" : "")}",
                details: string.Join("\n", notes.Select(note => $"  {note}").Prepend($"Exported {string.Join(", ", files)}: {ModelExport.Summary(export.Report)}")));
        }, "Exporting…");
    }
}
