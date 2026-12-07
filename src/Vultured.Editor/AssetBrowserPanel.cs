using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private readonly Dictionary<string, AssetPreview> _assetPreviews = new(StringComparer.Ordinal);
    private string[] _assetFiles = [];
    private string[] _assetFolders = [];
    private string _assetFolder = "";
    private string _assetSearch = "";
    private string _assetFile = "";
    private string _newAssetName = "";
    private string? _selectedAsset;
    private AssetImportSettings? _importDraft;
    private Guid? _selectedAssetGuid;
    private string _reimportSource = "";
    private JsonObject? _materialDraft;

    private void RefreshAssetBrowser()
    {
        _assetFiles = _assets.ListFiles();
        if (_assetFolder.Length != 0 && !Directory.Exists(_assets.TextureFile(_assetFolder))) _assetFolder = "";
        _assetFolders = _assets.ListFolders(_assetFolder);
        if (_selectedAsset is { } key && !_assetFiles.Contains(key)) _selectedAsset = null;
        _assetPreviews.Clear();
    }

    private void DrawAssetsWindow()
    {
        if (!_assetsOpen) { _assetsDockId = 0; return; }
        var visible = EditorWidgets.BeginPanel(EditorDock.Assets, ref _assetsOpen);
        _assetsDockId = ImGui.GetWindowDockID();
        if (visible)
        {
            ImGui.BeginDisabled(!Editing || _transformDrag is not null);
            DrawAssetBrowser();
            ImGui.EndDisabled();
        }
        ImGui.End();
    }

    private void DrawAssetBrowser()
    {
        ImGui.TextWrapped(_assetFolder.Length == 0 ? "Assets/" : "Assets/" + _assetFolder);
        if (_assetFolder.Length > 0)
        {
            if (EditorWidgets.IconButton(EditorIcon.ChevronUp, "Parent folder"))
                Try(() =>
                {
                    var slash = _assetFolder.LastIndexOf('/');
                    _assetFolder = slash < 0 ? "" : _assetFolder[..slash];
                    _assetFolders = _assets.ListFolders(_assetFolder);
                });
            ImGui.SameLine();
        }
        if (EditorWidgets.IconButton(EditorIcon.RotateCw, "Refresh assets")) Try(RefreshAssetResources);
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Plus, "New asset")) ImGui.OpenPopup("New asset");
        DrawCreateAsset();
        ImGui.SetNextItemWidth(-1);
        EditorWidgets.Search("##assetSearch", "Search assets", ref _assetSearch, 128);
        ImGui.SetNextItemWidth(-1);
        if (EditorWidgets.InputTextWithHint("##importFile", "File path", ref _assetFile, 1024, ImGuiInputTextFlags.EnterReturnsTrue))
            ImportFileFromField();
        if (EditorWidgets.Toolbar(EditorIcon.Upload, "Import file")) ImportFileFromField();
        ImGui.SameLine();
        ImGui.TextColored(Muted, "or drop files");

        if (ImGui.BeginChild("##assetEntries", new Vector2(0, MathF.Max(1, ImGui.GetContentRegionAvail().Y))))
        {
            var searching = !string.IsNullOrWhiteSpace(_assetSearch);
            if (searching && !_assetFiles.Any(asset => TextFilter.Matches(asset, _assetSearch)))
                EditorWidgets.EmptyState("No matches.");
            else if (!searching && AssetFolderEmpty)
                EditorWidgets.EmptyState(_assetFolder.Length == 0
                    ? "No assets yet. Drop files here, import a path, or use New asset to create a material."
                    : "This folder is empty.");
            if (!searching)
                foreach (var folder in _assetFolders)
                    if (EditorWidgets.SelectionRow(EditorWidgets.Label(EditorIcon.Folder, Path.GetFileName(folder))))
                        Try(() => { _assetFolder = folder; _assetFolders = _assets.ListFolders(folder); });

            foreach (var asset in _assetFiles)
            {
                var inFolder = (Path.GetDirectoryName(asset) ?? "").Replace('\\', '/') == _assetFolder;
                if (searching ? !TextFilter.Matches(asset, _assetSearch) : !inFolder) continue;
                ImGui.PushID(asset);
                var visible = ImGui.IsRectVisible(new Vector2(36 * Scale));
                var preview = visible ? Preview(asset) : null;
                if (preview is not null) preview.Draw(32 * Scale);
                else ImGui.Dummy(new Vector2(32 * Scale));
                ImGui.SameLine();
                var label = searching ? asset : Path.GetFileName(asset);
                var clicked = EditorWidgets.SelectionRow(GitBadge(_assets.TextureFile(asset)) + EditorWidgets.Label(AssetIcon(asset), DisplayName(label)), asset == _selectedAsset,
                    ImGuiSelectableFlags.AllowDoubleClick, height: 32);
                if (ImGui.IsItemHovered()) EditorWidgets.SetTooltip(asset);
                if (clicked)
                    Try(() =>
                    {
                        SelectAsset(asset);
                        if (_sourceControlOpen) SelectGitFile(_assets.TextureFile(asset), showHistory: false);
                        if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) UseAsset(asset);
                    });
                if (_gitRepository is not null && EditorWidgets.BeginPopupContextItem("Asset source control"))
                {
                    if (ImGui.MenuItem("Source control history")) SelectGitFile(_assets.TextureFile(asset));
                    ImGui.EndPopup();
                }
                ImGui.PopID();
            }
        }
        ImGui.EndChild();
    }

    private bool AssetFolderEmpty => _assetFolders.Length == 0
        && !_assetFiles.Any(asset => (Path.GetDirectoryName(asset) ?? "").Replace('\\', '/') == _assetFolder);

    private static EditorIcon AssetIcon(string asset)
    {
        if (ProjectAssets.IsModel(asset)) return EditorIcon.Box;
        if (ProjectAssets.IsPrefab(asset)) return EditorIcon.Package;
        if (ProjectAssets.IsMaterial(asset)) return EditorIcon.Layers;
        if (ProjectAssets.IsSkybox(asset)) return EditorIcon.Mountain;
        if (ProjectAssets.IsImage(asset)) return EditorIcon.Image;
        return Path.GetExtension(asset).ToLowerInvariant() switch
        {
            ".wav" or ".ogg" or ".mp3" or ".flac" => EditorIcon.Volume2,
            ".mp4" or ".webm" or ".mov" or ".mkv" => EditorIcon.Film,
            ".cs" or ".glsl" or ".vert" or ".frag" or ".comp" => EditorIcon.FileCode,
            ".json" => EditorIcon.FileJson,
            _ => EditorIcon.File,
        };
    }

    private void DrawCreateAsset()
    {
        if (!EditorWidgets.BeginPopup("New asset")) return;
        EditorWidgets.InputTextWithHint("##name", "Name", ref _newAssetName, 65);
        if (EditorWidgets.Action("Folder")) CreateAsset(name => _assets.NewFolder(_assetFolder, name), folder: true);
        if (EditorWidgets.Action("Material"))
            CreateAsset(name =>
            {
                var key = ProjectAssets.InFolder(_assetFolder, name + ProjectAssets.MaterialExtension);
                _assets.WriteMaterial(key, new SurfaceSettings(), overwrite: false);
                return key;
            });
        var selected = _selection.Ids.Count == 1 && _selection.Active is { } id ? SceneEditing.Find(_editScene, id) : null;
        ImGui.BeginDisabled(selected?.Parent is null);
        if (EditorWidgets.Action(selected?.Prefab is null ? "Prefab from selection" : "Variant from selection"))
            CreateAsset(name => _project.Prefabs.Create(ProjectAssets.InFolder(_assetFolder, name + PrefabAssets.Extension), selected!));
        ImGui.EndDisabled();
        ImGui.EndPopup();
    }

    private void CreateAsset(Func<string, string> create, bool folder = false) => Try(() =>
    {
        var name = _newAssetName.Trim();
        Workspace.CheckName(name);
        string key;
        using (_project.Lock()) key = create(name);
        if (folder) _assetFolder = key;
        RefreshLists();
        if (!folder) SelectAsset(key);
        _newAssetName = "";
        ImGui.CloseCurrentPopup();
        Report($"Created {key}");
    });

    private AssetPreview Preview(string key)
    {
        if (_assetPreviews.TryGetValue(key, out var preview)) return preview;
        if (_assetPreviews.Count >= 256) _assetPreviews.Clear();
        try { return _assetPreviews[key] = AssetPreview.Read(_assets, _project.Prefabs, key); }
        catch (Exception error) when (error is not OutOfMemoryException) { return _assetPreviews[key] = new(error.Message); }
    }

    private void SelectAsset(string key)
    {
        if (key == _selectedAsset) return;
        var settings = ProjectAssets.CanImport(key) ? _assets.ImportSettings(key) : null;
        var material = ProjectAssets.IsMaterial(key) ? JsonSerializer.SerializeToNode(_assets.ReadMaterial(key), Workspace.Json)!.AsObject() : null;
        _selectedAssetGuid = ProjectAssets.HasNativeAsset(key) ? _assets.Metadata(key).Guid : null;
        _selectedAsset = key;
        _importDraft = settings;
        _reimportSource = settings?.Source ?? "";
        _materialDraft = material;
    }

    private void ImportDroppedFiles(string[] paths)
    {
        if (!Editing) return;
        foreach (var path in paths) Try(() => ImportOneFile(path));
    }

    private void ImportFileFromField() => Try(() =>
    {
        ImportOneFile(_assetFile.Trim().Trim('"'));
        _assetFile = "";
    });

    private void ImportOneFile(string source)
    {
        string key;
        using (_project.Lock()) key = _assets.ImportFile(source, _assetFolder);
        RefreshLists();
        SelectAsset(key);
        Report($"Imported {key}");
    }

    private void UseAsset(string key)
    {
        if (ProjectAssets.IsMaterial(key))
        {
            var nodes = SceneEditing.Traverse(_editScene.Root).Where(node => _selection.Ids.Contains(node.Id)).ToArray();
            if (nodes.Length == 0)
            {
                Report($"Select a node to assign {DisplayName(Path.GetFileName(key))}.", error: true);
                return;
            }
            Mutate("Assign shared material", () =>
            {
                foreach (var node in nodes) _assets.AssignMaterial(node, key);
                _graphics.Bind(_editScene);
            }, nodes: nodes);
            // An open Mesh Renderer card would otherwise apply its stale material over the assignment.
            if (_componentNode is { } open && nodes.Contains(open) && _componentType is { Name: "meshRenderer" } renderer
                && renderer.Get(open) is { } settings)
                EditComponent(open, renderer, settings);
            Report(nodes.Length == 1 ? $"Assigned {DisplayName(Path.GetFileName(key))} to {nodes[0].Name}"
                : $"Assigned {DisplayName(Path.GetFileName(key))} to {nodes.Length} nodes");
        }
        else if (ProjectAssets.IsModel(key) || ProjectAssets.IsPrefab(key))
            Mutate("Add " + Path.GetFileName(key), () =>
            {
                var node = ProjectAssets.IsPrefab(key) ? _project.Prefabs.Instantiate(_editScene, key, _selection.Active)
                    : _assets.Instantiate(_editScene, key, _selection.Active);
                _graphics.Bind(_editScene);
                _selection.Replace(node.Id);
            });
    }

    private void DrawAssetInspector()
    {
        if (_selectedAsset is not { } key)
        {
            EditorWidgets.EmptyState("Select an item in Assets.");
            return;
        }
        ImGui.TextWrapped(key);
        if (_selectedAssetGuid is { } guid) ImGui.TextWrapped($"GUID {guid:D}");
        var preview = Preview(key);
        preview.Draw(MathF.Min(ImGui.GetContentRegionAvail().X, 158 * Scale));
        ImGui.TextWrapped(preview.Details);
        if (key.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) && EditorWidgets.Action("Play audio preview"))
            Try(() => PlayAudioPreview(key));
        if (_audioPreview is not null && EditorWidgets.Action("Stop audio preview")) StopAudioPreview();
        if (ProjectAssets.IsModel(key) || ProjectAssets.IsPrefab(key) || ProjectAssets.IsMaterial(key))
        {
            ImGui.BeginDisabled(ProjectAssets.IsMaterial(key) && _selection.Ids.Count == 0);
            if (EditorWidgets.Action(ProjectAssets.IsMaterial(key) ? "Assign to selection" : "Add to scene")) Try(() => UseAsset(key));
            ImGui.EndDisabled();
        }

        if (_materialDraft is { } material)
        {
            EditorWidgets.Section(EditorIcon.Settings, "Surface");
            foreach (var field in ComponentEditing.Types.Single(type => type.Name == "material").Fields)
                DrawComponentField(field, material);
            if (EditorWidgets.Action("Save material")) Try(() =>
            {
                using (_project.Lock()) _assets.WriteMaterial(key, material.Deserialize<SurfaceSettings>(Workspace.Json)!, overwrite: true);
                RefreshAssetResources();
                Report($"Saved {key}");
            });
        }
        if (_importDraft is not { } settings) return;
        EditorWidgets.Section(EditorIcon.Settings, "Import settings");
        if (ProjectAssets.IsModel(key))
        {
            var linked = settings.Linked;
            if (EditorWidgets.CheckProperty("Link new instances", ref linked)) _importDraft = _importDraft! with { Linked = linked };
        }
        if (ProjectAssets.IsRasterImage(key))
        {
            var choice = settings.Srgb switch { null => 0, true => 1, false => 2 };
            if (ImGui.Combo("Color space", ref choice, "Automatic\0sRGB\0Linear\0"))
                _importDraft = _importDraft! with { Srgb = choice switch { 0 => null, 1 => true, _ => false } };
            var lossless = settings.Lossless;
            if (EditorWidgets.CheckProperty("Store RGBA8", ref lossless)) _importDraft = _importDraft! with { Lossless = lossless };
            var normal = settings.NormalMap;
            if (EditorWidgets.CheckProperty("Normal map", ref normal)) _importDraft = _importDraft! with { NormalMap = normal };
        }
        if (_importDraft != settings || ProjectAssets.IsModel(key) || ProjectAssets.IsRasterImage(key))
            if (EditorWidgets.Action("Save import settings")) Try(() =>
            {
                using (_project.Lock()) _assets.SetImportSettings(key, _importDraft!);
                RefreshAssetResources();
                Report($"Saved import settings for {key}");
            });
        ImGui.SetNextItemWidth(-1);
        EditorWidgets.InputTextWithHint("##source", "Original source file", ref _reimportSource, 1024);
        ImGui.BeginDisabled(string.IsNullOrWhiteSpace(_reimportSource));
        if (EditorWidgets.Action("Reimport")) Try(() =>
        {
            using (_project.Lock()) _assets.Reimport(key, _reimportSource.Trim().Trim('"'));
            _importDraft = _assets.ImportSettings(key);
            RefreshAssetResources();
            Report($"Reimported {key}");
        });
        ImGui.EndDisabled();
    }

    private void DrawAssetLinks(Node node)
    {
        if (node.Prefab is not { } prefab) return;
        ImGui.TextWrapped($"Prefab  {prefab.Asset}");
        if (EditorWidgets.Action("Apply overrides")) Try(() =>
        {
            Mutate($"Apply prefab overrides to {node.Name}", () =>
            {
                using (_project.Lock()) _project.Prefabs.Apply(node);
                RebindAssets();
            });
            Report($"Updated {prefab.Asset}");
        });
        ImGui.SameLine();
        if (EditorWidgets.Action("Revert")) Try(() => Mutate($"Revert prefab {node.Name}", () =>
        {
            _project.Prefabs.Revert(node);
            _graphics.Bind(_editScene);
        }));
        ImGui.SameLine();
        if (EditorWidgets.Action("Unpack", EditorTone.Danger)) Try(() => MutateNode($"Unpack prefab {node.Name}", node, () => node.Prefab = null));
    }

    private void RefreshAssetResources()
    {
        var clean = !_dirty;
        Mutate("Refresh linked assets", RebindAssets);
        if (clean) _history.MarkSaved(_editScene);
    }

    private void RebindAssets()
    {
        RefreshLists();
        var snapshot = _project.Prefabs.Resolve(Workspace.Decode(SceneSerializer.Save(_editScene)));
        var replacement = new SceneGraphics(_assets, Device, Renderer);
        try
        {
            _project.LoadBakes(snapshot);
            replacement.Bind(snapshot);
            replacement.ApplyTerrain(snapshot);
        }
        catch
        {
            replacement.Dispose();
            throw;
        }
        ResetAnimationPreview();
        var previous = _graphics;
        ClearOverlays();
        _graphicsOwner.Current = replacement;
        _editScene = Scene = snapshot;
        PruneSelection();
        _inspected = null;
        _colliderEdit = null;
        _colliderMeshes.Clear();
        _transformDrag = null;
        Device.WaitIdle();
        previous.Dispose();
        RefreshOverlays();
    }
}
