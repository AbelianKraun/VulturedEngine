using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>The two project folders the asset browser shows. C# behaviours live under either, as in Unity.</summary>
internal enum AssetRoot { Assets, Scripts }

internal sealed partial class EditorApp
{
    private const string ScriptPayload = "VULTURED_SCRIPT";
    private readonly Dictionary<string, AssetPreview> _assetPreviews = new(StringComparer.Ordinal);
    private string[] _assetFiles = [];
    private string[] _scriptFiles = [];
    private string[] _assetFolderTree = [];
    private string[] _scriptFolders = [];
    private AssetRoot _assetRoot;
    private string _assetFolder = "";
    private bool _revealAssetFolder;
    private float _assetTreeWidth = 220;
    private string _assetSearch = "";
    private string _assetFile = "";
    private string _newAssetName = "";
    private string? _selectedAsset;
    private string? _selectedScript;
    private string? _draggedScript;
    private string? _renamingScript;
    private string _scriptRename = "";
    private string? _deletingScript;
    private AssetImportSettings? _importDraft;
    private Guid? _selectedAssetGuid;
    private string _reimportSource = "";
    private JsonObject? _materialDraft;

    private void RefreshAssetBrowser()
    {
        _assetFiles = _assets.ListFiles();
        _assetFolderTree = Directory.EnumerateDirectories(_project.Assets, "*", ProjectAssets.Recursive)
            .Select(path => Path.GetRelativePath(_project.Assets, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal).ToArray();
        RefreshScriptFiles();
        if (_assetFolder.Length != 0 && !Folders(_assetRoot).Contains(_assetFolder)) _assetFolder = "";
        if (_selectedAsset is { } key && !_assetFiles.Contains(key)) _selectedAsset = null;
        _assetPreviews.Clear();
    }

    private void RefreshScriptFiles()
    {
        _scriptFiles = _sources.List();
        _scriptFolders = _sources.ListFolders();
        if (_selectedScript is { } script && !_scriptFiles.Contains(script)) _selectedScript = null;
    }

    private string[] Folders(AssetRoot root) => root == AssetRoot.Assets ? _assetFolderTree : _scriptFolders;
    private string RootPath(AssetRoot root) => root == AssetRoot.Assets ? _project.Assets : _project.Scripts;

    /// <summary>The scripts under <paramref name="root"/>: project-relative paths such as Assets/Enemies/Zombie.cs.</summary>
    private IEnumerable<string> ScriptsIn(AssetRoot root) =>
        _scriptFiles.Where(file => file.StartsWith(root + "/", StringComparison.Ordinal));

    private static string InRoot(AssetRoot root, string file) => file[(root.ToString().Length + 1)..];
    private static string ProjectFolder(AssetRoot root, string folder) => folder.Length == 0 ? root.ToString() : $"{root}/{folder}";
    private static string ParentFolder(string path) => (Path.GetDirectoryName(path) ?? "").Replace('\\', '/');

    private void OpenAssetFolder(AssetRoot root, string folder, bool reveal = false)
    {
        _assetRoot = root;
        _assetFolder = folder;
        _revealAssetFolder |= reveal;
    }

    private void DrawAssetsWindow()
    {
        DrawAssetsPanel();
        // The hierarchy, the inspector and the folder tree have taken a script dropped this frame.
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left)) _draggedScript = null;
    }

    private void DrawAssetsPanel()
    {
        if (!_assetsOpen) { _assetsDockId = 0; return; }
        var visible = EditorWidgets.BeginPanel(EditorDock.Assets, ref _assetsOpen, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        _assetsDockId = ImGui.GetWindowDockID();
        if (visible)
        {
            ImGui.BeginDisabled(!Editing || _transformDrag is not null);
            DrawAssetBrowser();
            ImGui.EndDisabled();
        }
        ImGui.End();
    }

    /// <summary>A toolbar over the folder tree of Assets/ and Scripts/ on the left and the open folder's files on the right.</summary>
    private void DrawAssetBrowser()
    {
        if (EditorWidgets.IconButton(EditorIcon.RotateCw, "Refresh assets")) Try(RefreshAssetResources);
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Plus, "New")) ImGui.OpenPopup("New asset");
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Upload, "Import file")) ImportFileFromField();
        ImGui.SameLine();
        var row = ImGui.GetContentRegionAvail().X;
        ImGui.SetNextItemWidth(MathF.Min(320 * Scale, row * .45f));
        if (EditorWidgets.InputTextWithHint("##importFile", "File path to import, or drop files", ref _assetFile, 1024, ImGuiInputTextFlags.EnterReturnsTrue))
            ImportFileFromField();
        ImGui.SameLine();
        EditorWidgets.Search("##assetSearch", "Search assets and scripts", ref _assetSearch, 128);

        var available = ImGui.GetContentRegionAvail();
        var height = MathF.Max(1, available.Y);
        var gap = MathF.Max(6, ImGui.GetStyle().ItemSpacing.X);
        _assetTreeWidth = Math.Clamp(_assetTreeWidth, 120 * Scale, MathF.Max(120 * Scale, available.X * .6f));
        var origin = ImGui.GetCursorScreenPos();
        if (ImGui.BeginChild("##assetFolders", new Vector2(_assetTreeWidth, height)))
        {
            DrawFolderRoot(AssetRoot.Assets, EditorIcon.Folder);
            DrawFolderRoot(AssetRoot.Scripts, EditorIcon.FileCode);
            _revealAssetFolder = false;
        }
        ImGui.EndChild();

        ImGui.SetCursorScreenPos(origin + new Vector2(_assetTreeWidth, 0));
        ImGui.InvisibleButton("##assetSplitter", new(gap, height));
        if (ImGui.IsItemHovered() || ImGui.IsItemActive()) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);
        if (ImGui.IsItemActive()) _assetTreeWidth += ImGui.GetIO().MouseDelta.X;

        ImGui.SetCursorScreenPos(origin + new Vector2(_assetTreeWidth + gap, 0));
        var openCreate = false;
        if (ImGui.BeginChild("##assetEntries", new Vector2(MathF.Max(1, available.X - _assetTreeWidth - gap), height)))
        {
            DrawAssetEntries();
            openCreate = ImGui.IsWindowHovered() && !ImGui.IsAnyItemHovered() && ImGui.IsMouseReleased(ImGuiMouseButton.Right);
        }
        ImGui.EndChild();
        if (openCreate) ImGui.OpenPopup("New asset");
        DrawCreateAsset();
        DrawScriptDialogs();
    }

    private void DrawFolderRoot(AssetRoot root, EditorIcon icon)
    {
        var current = _assetRoot == root;
        var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.DefaultOpen
            | (current && _assetFolder.Length == 0 ? ImGuiTreeNodeFlags.Selected : ImGuiTreeNodeFlags.None)
            | (Folders(root).Length == 0 ? ImGuiTreeNodeFlags.Leaf : ImGuiTreeNodeFlags.None);
        if (_revealAssetFolder && current && _assetFolder.Length > 0) ImGui.SetNextItemOpen(true);
        var open = EditorWidgets.TreeRow(icon, root.ToString(), flags);
        AcceptScriptMove(root, "");
        if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen()) OpenAssetFolder(root, "");
        DrawFolderMenu(root, "");
        if (!open) return;
        DrawFolderChildren(root, "");
        ImGui.TreePop();
    }

    private void DrawFolderChildren(AssetRoot root, string parent)
    {
        var folders = Folders(root);
        foreach (var folder in folders)
        {
            if (ParentFolder(folder) != parent) continue;
            var current = _assetRoot == root && _assetFolder == folder;
            var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth
                | (current ? ImGuiTreeNodeFlags.Selected : ImGuiTreeNodeFlags.None)
                | (folders.Any(child => ParentFolder(child) == folder) ? ImGuiTreeNodeFlags.None : ImGuiTreeNodeFlags.Leaf);
            if (_revealAssetFolder && _assetRoot == root && _assetFolder.StartsWith(folder + "/", StringComparison.Ordinal))
                ImGui.SetNextItemOpen(true);
            var open = EditorWidgets.TreeRow(EditorIcon.Folder, $"{DisplayName(Path.GetFileName(folder))}##{root}/{folder}", flags);
            AcceptScriptMove(root, folder);
            if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen()) OpenAssetFolder(root, folder);
            DrawFolderMenu(root, folder);
            if (!open) continue;
            DrawFolderChildren(root, folder);
            ImGui.TreePop();
        }
    }

    private void DrawFolderMenu(AssetRoot root, string folder)
    {
        if (!EditorWidgets.BeginPopupContextItem()) return;
        if (ImGui.MenuItem("Show in file explorer"))
            Try(() => OpenExternal(folder.Length == 0 ? RootPath(root) : Path.Combine(RootPath(root), folder)));
        ImGui.EndPopup();
    }

    private void DrawAssetEntries()
    {
        var searching = !string.IsNullOrWhiteSpace(_assetSearch);
        var shown = 0;
        if (!searching)
            foreach (var folder in Folders(_assetRoot).Where(folder => ParentFolder(folder) == _assetFolder))
            {
                shown++;
                if (EditorWidgets.SelectionRow(EditorWidgets.Label(EditorIcon.Folder, DisplayName(Path.GetFileName(folder))),
                        flags: ImGuiSelectableFlags.AllowDoubleClick, height: 32) && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                    OpenAssetFolder(_assetRoot, folder, reveal: true);
            }
        foreach (var root in Enum.GetValues<AssetRoot>())
        {
            if (!searching && root != _assetRoot) continue;
            if (root == AssetRoot.Assets)
                foreach (var file in _assetFiles)
                    if (Shown(file)) DrawAssetRow(file, Label(file));
            foreach (var script in ScriptsIn(root))
                if (Shown(InRoot(root, script))) DrawScriptRow(script, Label(InRoot(root, script)));

            bool Shown(string file)
            {
                if (searching ? !TextFilter.Matches(file, _assetSearch) : ParentFolder(file) != _assetFolder) return false;
                shown++;
                return true;
            }
            string Label(string file) => searching ? $"{root}/{file}" : Path.GetFileName(file);
        }
        if (shown > 0) return;
        if (searching) EditorWidgets.EmptyState("No matches.");
        else if (_assetFolder.Length > 0) EditorWidgets.EmptyState("This folder is empty. Right-click to create something here.");
        else if (_assetRoot == AssetRoot.Scripts)
            EditorWidgets.EmptyState("No scripts yet. Right-click or use New → C# behaviour to write one.");
        else EditorWidgets.EmptyState("No assets yet. Drop files here, import a path, or use New to create a material.");
    }

    private void DrawAssetRow(string asset, string label)
    {
        ImGui.PushID(asset);
        var visible = ImGui.IsRectVisible(new Vector2(36 * Scale));
        var preview = visible ? Preview(asset) : null;
        if (preview is not null) preview.Draw(32 * Scale);
        else ImGui.Dummy(new Vector2(32 * Scale));
        ImGui.SameLine();
        var clicked = EditorWidgets.SelectionRow(GitBadge(_assets.TextureFile(asset)) + EditorWidgets.Label(AssetIcon(asset), DisplayName(label)), asset == _selectedAsset,
            ImGuiSelectableFlags.AllowDoubleClick, height: 32);
        if (ImGui.IsItemHovered() && !ImGui.IsMouseDragging(ImGuiMouseButton.Left)) EditorWidgets.SetTooltip(asset);
        DragAssetSource(asset);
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

    /// <summary>
    /// A C# behaviour file, by its project-relative path: double-click opens it in the IDE, dragging it onto a node in the
    /// hierarchy attaches it, and dragging it onto a folder in the tree moves it.
    /// </summary>
    private void DrawScriptRow(string file, string label)
    {
        ImGui.PushID("script:" + file);
        var path = Path.Combine(_project.PathOnDisk, file);
        ImGui.Dummy(new Vector2(32 * Scale));
        ImGui.SameLine();
        var clicked = EditorWidgets.SelectionRow(GitBadge(path) + EditorWidgets.Label(EditorIcon.FileCode, DisplayName(label)), file == _selectedScript,
            ImGuiSelectableFlags.AllowDoubleClick, height: 32);
        if (ImGui.IsItemHovered() && !ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            EditorWidgets.SetTooltip($"{file}\nDouble-click to open in the IDE. Drag onto a node to attach it, or onto a folder to move it.");
        if (ImGui.BeginDragDropSource())
        {
            _draggedScript = file;
            ImGui.SetDragDropPayload(ScriptPayload, IntPtr.Zero, 0);
            ImGui.TextUnformatted(EditorWidgets.Label(EditorIcon.FileCode, Path.GetFileNameWithoutExtension(file)));
            ImGui.EndDragDropSource();
        }
        if (clicked)
            Try(() =>
            {
                SelectScript(file);
                if (_sourceControlOpen) SelectGitFile(path, showHistory: false);
                if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) ProjectIde.Open(_project, path);
            });
        if (EditorWidgets.BeginPopupContextItem("Script"))
        {
            if (ImGui.MenuItem("Open in IDE")) Try(() => ProjectIde.Open(_project, path));
            if (ImGui.MenuItem("Attach to selection", "", false, _selection.Ids.Count > 0)) AttachScript(file, SelectedInEditScene());
            if (ImGui.MenuItem("Rename"))
            {
                _renamingScript = file;
                _scriptRename = Path.GetFileNameWithoutExtension(file);
            }
            if (ImGui.MenuItem("Delete")) _deletingScript = file;
            if (_gitRepository is not null && ImGui.MenuItem("Source control history")) SelectGitFile(path);
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    private Node[] SelectedInEditScene() =>
        SceneEditing.Traverse(_editScene.Root).Where(node => _selection.Ids.Contains(node.Id)).ToArray();

    /// <summary>Attaches the behaviour <paramref name="file"/> defines to <paramref name="nodes"/>, in one undo step.</summary>
    private void AttachScript(string file, IReadOnlyList<Node> nodes) => Try(() =>
    {
        if (_scriptJob is not null && ScriptSources.BehaviourType(file, _scriptTypes) is null)
            throw new InvalidOperationException("Compiling C#… Drop the script again when it finishes.");
        var name = Path.GetFileNameWithoutExtension(file);
        var type = "";
        Mutate(nodes.Count == 1 ? $"Attach {name} to {nodes[0].Name}" : $"Attach {name} to {nodes.Count} nodes",
            () => type = ScriptSources.Attach(_editScene, nodes, file, _scriptTypes), nodes: nodes);
        Report(nodes.Count == 1 ? $"Attached {type} to {nodes[0].Name}" : $"Attached {type} to {nodes.Count} nodes");
    });

    /// <summary>Makes the last folder row a drop target that moves a dragged script into <paramref name="folder"/>.</summary>
    private unsafe void AcceptScriptMove(AssetRoot root, string folder)
    {
        if (_draggedScript is not { } file || !ImGui.BeginDragDropTarget()) return;
        var payload = ImGui.AcceptDragDropPayload(ScriptPayload);
        if (payload.NativePtr != null && payload.IsDelivery())
            MoveScript(file, ProjectAssets.InFolder(ProjectFolder(root, folder), Path.GetFileName(file)));
        ImGui.EndDragDropTarget();
    }

    /// <summary>
    /// Moves or renames a script. Nodes keep the class through a move; a rename renames the class too, so the nodes of the
    /// open scene switch to the new type in one undo step.
    /// </summary>
    private void MoveScript(string file, string destination) => Try(() =>
    {
        if (file == destination) return;
        var oldType = ScriptSources.BehaviourType(file, _scriptTypes);
        var moved = _sources.Move(file, destination);
        var oldName = Path.GetFileNameWithoutExtension(file);
        var newName = Path.GetFileNameWithoutExtension(moved);
        if (oldName != newName && oldType is not null)
        {
            var newType = oldType[..^oldName.Length] + newName;
            var nodes = SceneEditing.Traverse(_editScene.Root).Where(node => node.Behaviours.Contains(oldType)).ToArray();
            if (nodes.Length > 0)
                Mutate($"Rename behaviour {oldName} to {newName}", () =>
                {
                    foreach (var node in nodes) node.Behaviours[node.Behaviours.IndexOf(oldType)] = newType;
                }, nodes: nodes);
        }
        RefreshScriptFiles();
        var root = moved.StartsWith(AssetRoot.Assets + "/", StringComparison.Ordinal) ? AssetRoot.Assets : AssetRoot.Scripts;
        OpenAssetFolder(root, ParentFolder(InRoot(root, moved)), reveal: true);
        SelectScript(moved);
        if (_scriptJob is null) StartScriptCompile();
        Report($"Moved {file} to {moved}");
    });

    private void DrawScriptDialogs()
    {
        if (_renamingScript is not null) ImGui.OpenPopup("Rename script");
        if (EditorWidgets.BeginPopupModal("Rename script", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted("The class is renamed with the file.");
            if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
            var enter = EditorWidgets.InputTextWithHint("##scriptName", "Name", ref _scriptRename, 65, ImGuiInputTextFlags.EnterReturnsTrue);
            if ((EditorWidgets.Dialog("Rename", EditorTone.Primary) || enter) && _renamingScript is { } file)
            {
                MoveScript(file, ProjectAssets.InFolder(ParentFolder(file), _scriptRename.Trim() + ".cs"));
                _renamingScript = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (EditorWidgets.Action("Cancel")) { _renamingScript = null; ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
        if (_deletingScript is not null) ImGui.OpenPopup("Delete script?");
        if (EditorWidgets.BeginPopupModal("Delete script?", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted($"Delete {_deletingScript}? Nodes that use its behaviour stop running it.");
            if (EditorWidgets.Dialog("Delete", EditorTone.Danger) && _deletingScript is { } file)
            {
                Try(() =>
                {
                    _sources.Delete(file);
                    RefreshScriptFiles();
                    if (_scriptJob is null) StartScriptCompile();
                    Report($"Deleted {file}");
                });
                _deletingScript = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (EditorWidgets.Action("Cancel")) { _deletingScript = null; ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
    }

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
        var inScripts = _assetRoot == AssetRoot.Scripts;
        ImGui.TextColored(Muted, $"In {_assetRoot}/{_assetFolder}");
        EditorWidgets.InputTextWithHint("##name", "Name", ref _newAssetName, 65);
        if (EditorWidgets.Action("Folder"))
            CreateAsset(name => inScripts ? _sources.NewFolder(_assetFolder, name) : _assets.NewFolder(_assetFolder, name), folder: true);
        // A behaviour lives in the open folder, under Scripts or Assets, as in Unity.
        if (EditorWidgets.Action("C# behaviour"))
            CreateScript(_newAssetName.Trim(), ProjectFolder(_assetRoot, _assetFolder));
        ImGui.BeginDisabled(inScripts);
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
        ImGui.EndDisabled();
        if (inScripts && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("Materials and prefabs go under Assets.");
        ImGui.EndPopup();
    }

    private void CreateAsset(Func<string, string> create, bool folder = false) => Try(() =>
    {
        var name = _newAssetName.Trim();
        Workspace.CheckName(name);
        string key;
        using (_project.Lock()) key = create(name);
        RefreshLists();
        if (folder) OpenAssetFolder(_assetRoot, key, reveal: true);
        else SelectAsset(key);
        _newAssetName = "";
        ImGui.CloseCurrentPopup();
        Report($"Created {_assetRoot}/{key}");
    });

    /// <summary>Writes a behaviour template in <paramref name="folder"/>, shows it in the browser and compiles it, so it can be attached right away.</summary>
    private void CreateScript(string name, string folder) => Try(() =>
    {
        _sources.Create(name, folder);
        var file = ProjectAssets.InFolder(folder, name + ".cs");
        RefreshScriptFiles();
        SelectScript(file);
        _newAssetName = "";
        ImGui.CloseCurrentPopup();
        if (_scriptJob is null) StartScriptCompile();
        Report($"Created {file}");
    });

    private AssetPreview Preview(string key)
    {
        if (_assetPreviews.TryGetValue(key, out var preview)) return preview;
        if (_assetPreviews.Count >= 256) _assetPreviews.Clear();
        try { return _assetPreviews[key] = AssetPreview.Read(_assets, _project.Prefabs, key); }
        catch (Exception error) when (error is not OutOfMemoryException) { return _assetPreviews[key] = new(error.Message); }
    }

    private void SelectScript(string file)
    {
        SelectAsset(null);
        _selectedScript = file;
    }

    private void SelectAsset(string? key)
    {
        _selectedScript = null;
        if (key == _selectedAsset) return;
        if (key is null)
        {
            _selectedAsset = null;
            _selectedAssetGuid = null;
            _importDraft = null;
            _materialDraft = null;
            return;
        }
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
        var folder = _assetRoot == AssetRoot.Assets ? _assetFolder : "";
        using (_project.Lock()) key = _assets.ImportFile(source, folder);
        RefreshLists();
        OpenAssetFolder(AssetRoot.Assets, folder);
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
        if (_selectedScript is { } script)
        {
            DrawScriptInspector(script);
            return;
        }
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
            var surface = ComponentEditing.Find("material");
            foreach (var field in surface.Fields) DrawComponentField(null, surface, field, material);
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

    private void DrawScriptInspector(string file)
    {
        var path = Path.Combine(_project.PathOnDisk, file);
        ImGui.TextWrapped(file);
        var type = ScriptSources.BehaviourType(file, _scriptTypes);
        ImGui.TextColored(Muted, type is not null ? $"Behaviour {type}"
            : _scriptJob is not null ? "Compiling C#…"
            : $"No compiled behaviour named {Path.GetFileNameWithoutExtension(file)}. Compile, or name the class like the file.");
        if (EditorWidgets.Action("Open in IDE")) Try(() => ProjectIde.Open(_project, path));
        ImGui.SameLine();
        ImGui.BeginDisabled(type is null || _selection.Ids.Count == 0);
        if (EditorWidgets.Action("Attach to selection")) AttachScript(file, SelectedInEditScene());
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(_scriptJob is not null);
        if (EditorWidgets.Action("Compile")) StartScriptCompile();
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
