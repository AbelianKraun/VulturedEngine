using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private const string ScriptPayload = "VULTURED_SCRIPT";
    private readonly AssetPreviewCache _assetPreviews = new();
    private string? _movingAsset;
    private string _moveDestination = "";
    private string[]? _assetUsers;
    private ProjectAssets.MissingAsset[]? _missingAssets;
    private string[] _assetFiles = [];
    private string[] _scriptFiles = [];
    private string[] _assetFolderTree = [];
    private string _assetFolder = "";
    private bool _revealAssetFolder;
    private float _assetTreeWidth = 220;
    private string _assetSearch = "";
    private AssetType _assetType;
    private AssetScope _assetScope;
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
        if (_assetFolder.Length != 0 && !_assetFolderTree.Contains(_assetFolder)) _assetFolder = "";
        if (_selectedAsset is { } key && !_assetFiles.Contains(key)) _selectedAsset = null;
        _assetPreviews.Clear();
        _assetUsers = null;
    }

    private void RefreshScriptFiles()
    {
        _scriptFiles = _sources.List();
        if (_selectedScript is { } script && !_scriptFiles.Contains(script)) _selectedScript = null;
    }

    /// <summary>A project-relative script such as Assets/Enemies/Zombie.cs, relative to Assets/ like the asset keys.</summary>
    private static string InAssets(string file) => file[(ScriptSources.Root.Length + 1)..];
    private static string ProjectFolder(string folder) => folder.Length == 0 ? ScriptSources.Root : $"{ScriptSources.Root}/{folder}";
    private static string ParentFolder(string path) => (Path.GetDirectoryName(path) ?? "").Replace('\\', '/');

    private void OpenAssetFolder(string folder, bool reveal = false)
    {
        _assetFolder = folder;
        _revealAssetFolder |= reveal;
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
        EditorWidgets.EndPanel();
    }

    /// <summary>A toolbar over the folder tree of Assets/ on the left and the open folder's files, scripts included, on the right.</summary>
    private void DrawAssetBrowser()
    {
        if (EditorWidgets.IconButton(EditorIcon.RotateCw, "Refresh assets")) Try(RefreshAssetResources);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Search, "Find missing assets")) Try(() =>
        {
            _missingAssets = _assets.MissingReferences();
            ImGui.OpenPopup("Missing assets");
        });
        if (EditorWidgets.BeginPopup("Missing assets"))
        {
            if (_missingAssets is { Length: > 0 } missing)
                foreach (var item in missing) ImGui.TextUnformatted($"{item.Document} → {item.Reference}");
            else ImGui.TextUnformatted("All saved asset references resolve.");
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Plus, "New")) ImGui.OpenPopup("New asset");
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Upload, "Import file")) ImportFileFromField();
        ImGui.SameLine();
        ImGui.SetNextItemWidth(MathF.Min(320 * Scale, ImGui.GetContentRegionAvail().X));
        if (EditorWidgets.InputTextWithHint("##importFile", "File path to import, or drop files", ref _assetFile, 1024, ImGuiInputTextFlags.EnterReturnsTrue))
            ImportFileFromField();

        var available = ImGui.GetContentRegionAvail();
        var height = MathF.Max(1, available.Y);
        var gap = MathF.Max(6, ImGui.GetStyle().ItemSpacing.X);
        _assetTreeWidth = Math.Clamp(_assetTreeWidth, 120 * Scale, MathF.Max(120 * Scale, available.X * .6f));
        var origin = ImGui.GetCursorScreenPos();
        if (ImGui.BeginChild("##assetFolders", new Vector2(_assetTreeWidth, height)))
        {
            DrawFolderRoot();
            _revealAssetFolder = false;
        }
        ImGui.EndChild();

        ImGui.SetCursorScreenPos(origin + new Vector2(_assetTreeWidth, 0));
        ImGui.InvisibleButton("##assetSplitter", new(gap, height));
        if (ImGui.IsItemHovered() || ImGui.IsItemActive()) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);
        if (ImGui.IsItemActive()) _assetTreeWidth += ImGui.GetIO().MouseDelta.X;

        ImGui.SetCursorScreenPos(origin + new Vector2(_assetTreeWidth + gap, 0));
        var openCreate = false;
        ImGui.BeginGroup();
        var entriesWidth = MathF.Max(1, available.X - _assetTreeWidth - gap);
        DrawAssetFilters(entriesWidth);
        // Ctrl+wheel zooms the entries, so it must not also scroll them.
        var io = ImGui.GetIO();
        var scrollFlags = io.KeyCtrl ? ImGuiWindowFlags.NoScrollWithMouse : ImGuiWindowFlags.None;
        if (ImGui.BeginChild("##assetEntries", new Vector2(entriesWidth, MathF.Max(1, ImGui.GetContentRegionAvail().Y)), ImGuiChildFlags.None, scrollFlags))
        {
            if (io.KeyCtrl && io.MouseWheel != 0 && ImGui.IsWindowHovered()) SetAssetZoom(_preferences.AssetZoom + Math.Sign(io.MouseWheel));
            DrawAssetEntries();
            openCreate = ImGui.IsWindowHovered() && !ImGui.IsAnyItemHovered() && ImGui.IsMouseReleased(ImGuiMouseButton.Right);
        }
        ImGui.EndChild();
        ImGui.EndGroup();
        if (openCreate) ImGui.OpenPopup("New asset");
        DrawCreateAsset();
        DrawScriptDialogs();
        DrawAssetMoveDialog();
    }

    private void DrawFolderRoot()
    {
        var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.DefaultOpen
            | (_assetFolder.Length == 0 ? ImGuiTreeNodeFlags.Selected : ImGuiTreeNodeFlags.None)
            | (_assetFolderTree.Length == 0 ? ImGuiTreeNodeFlags.Leaf : ImGuiTreeNodeFlags.None);
        if (_revealAssetFolder && _assetFolder.Length > 0) ImGui.SetNextItemOpen(true);
        var open = EditorWidgets.TreeRow(EditorIcon.Folder, ScriptSources.Root, flags);
        AcceptScriptMove("");
        if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen()) OpenAssetFolder("");
        DrawFolderMenu("");
        if (!open) return;
        DrawFolderChildren("");
        ImGui.TreePop();
    }

    private void DrawFolderChildren(string parent)
    {
        foreach (var folder in _assetFolderTree)
        {
            if (ParentFolder(folder) != parent) continue;
            var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth
                | (_assetFolder == folder ? ImGuiTreeNodeFlags.Selected : ImGuiTreeNodeFlags.None)
                | (_assetFolderTree.Any(child => ParentFolder(child) == folder) ? ImGuiTreeNodeFlags.None : ImGuiTreeNodeFlags.Leaf);
            if (_revealAssetFolder && _assetFolder.StartsWith(folder + "/", StringComparison.Ordinal))
                ImGui.SetNextItemOpen(true);
            var open = EditorWidgets.TreeRow(EditorIcon.Folder, $"{DisplayName(Path.GetFileName(folder))}##{folder}", flags);
            AcceptScriptMove(folder);
            if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen()) OpenAssetFolder(folder);
            DrawFolderMenu(folder);
            if (!open) continue;
            DrawFolderChildren(folder);
            ImGui.TreePop();
        }
    }

    private void DrawFolderMenu(string folder)
    {
        if (!EditorWidgets.BeginPopupContextItem()) return;
        DrawRevealAsset(folder, folder: true);
        ImGui.EndPopup();
    }

    private void DrawRevealAsset(string key, bool folder = false)
    {
        var label = OperatingSystem.IsWindows() ? "Show in File Explorer" : "Show in File Manager";
        if (ImGui.MenuItem(label))
            Try(() => AssetLocation.Open(AssetLocation.Resolve(_project, _assets, key, folder), folder));
    }

    private AssetBrowserView AssetView => new(_preferences.AssetZoom, _assetSearch, _assetType, _assetScope);

    private void SetAssetZoom(int zoom)
    {
        zoom = AssetBrowserView.ClampZoom(zoom);
        if (zoom == _preferences.AssetZoom) return;
        _preferences.AssetZoom = zoom;
        SaveEditorSettings();
    }

    /// <summary>Keyword, type and scope filters over the entries, with the zoom buttons at the right.</summary>
    private void DrawAssetFilters(float width)
    {
        var zoomWidth = 2 * EditorWidgets.RowHeight * Scale + EditorWidgets.SegmentGap * Scale;
        var typeWidth = 120 * Scale;
        var scopeWidth = EditorWidgets.ToolbarWidth(EditorIcon.Folder, "This folder") + EditorWidgets.ToolbarWidth(EditorIcon.Layers, "Project") + 2 * Scale;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var origin = ImGui.GetCursorPosX();
        var search = MathF.Max(80 * Scale, width - zoomWidth - typeWidth - scopeWidth - 4 * spacing - 24 * Scale);

        ImGui.BeginGroup();
        ImGui.PushItemWidth(search);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Muted, EditorWidgets.Glyph(EditorIcon.Search));
        ImGui.SameLine();
        ImGui.SetNextItemWidth(search - ImGui.GetCursorPosX() + origin);
        EditorWidgets.InputTextWithHint("##assetSearch", "Search by name or folder", ref _assetSearch, 128);
        ImGui.PopItemWidth();
        ImGui.EndGroup();

        ImGui.SameLine();
        ImGui.SetNextItemWidth(typeWidth);
        if (EditorWidgets.BeginCombo("##assetType", AssetBrowserView.Label(_assetType)))
        {
            foreach (var type in Enum.GetValues<AssetType>())
                if (EditorWidgets.SelectionRow(AssetBrowserView.Label(type), type == _assetType)) _assetType = type;
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip("Show only one kind of file");

        ImGui.SameLine();
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(2 * Scale, ImGui.GetStyle().ItemSpacing.Y));
        if (ScopeButton(EditorIcon.Folder, "This folder", AssetScope.Folder, "Search the open folder and its subfolders")) _assetScope = AssetScope.Folder;
        ImGui.SameLine();
        if (ScopeButton(EditorIcon.Layers, "Project", AssetScope.Project, "Search every folder of Assets/")) _assetScope = AssetScope.Project;
        ImGui.PopStyleVar();

        // Inside the entries group, SameLine positions count from the group's left edge.
        ImGui.SameLine(width - zoomWidth);
        var zoom = _preferences.AssetZoom;
        ImGui.BeginDisabled(zoom <= AssetBrowserView.ListZoom);
        if (EditorWidgets.Segment("##zoomOut", EditorIcon.ZoomOut, zoom == AssetBrowserView.ListZoom + 1 ? "Zoom out (list)" : "Zoom out (Ctrl+wheel)"))
            SetAssetZoom(zoom - 1);
        ImGui.EndDisabled();
        EditorWidgets.NextSegment();
        ImGui.BeginDisabled(zoom >= AssetBrowserView.MaxZoom);
        if (EditorWidgets.Segment("##zoomIn", EditorIcon.ZoomIn, zoom == AssetBrowserView.ListZoom ? "Zoom in (grid)" : "Zoom in (Ctrl+wheel)"))
            SetAssetZoom(zoom + 1);
        ImGui.EndDisabled();

        bool ScopeButton(EditorIcon icon, string label, AssetScope scope, string tooltip)
        {
            var clicked = EditorWidgets.Toolbar(icon, label, _assetScope == scope ? EditorTone.Primary : EditorTone.Secondary);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(tooltip);
            return clicked;
        }
    }

    private void DrawAssetEntries()
    {
        var view = AssetView;
        var filtering = view.Filtering;
        var columns = view.IsList ? 1 : Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + ImGui.GetStyle().ItemSpacing.X)
            / (view.TileSize * Scale + ImGui.GetStyle().ItemSpacing.X)));
        var shown = 0;
        if (!filtering)
            foreach (var folder in _assetFolderTree.Where(folder => ParentFolder(folder) == _assetFolder))
            {
                Place();
                ImGui.PushID(folder);
                var name = DisplayName(Path.GetFileName(folder));
                var clicked = view.IsList
                    ? EditorWidgets.IconSelectionRow(EditorIcon.Folder, name, flags: ImGuiSelectableFlags.AllowDoubleClick, height: 32)
                    : EditorWidgets.AssetTile(EditorIcon.Folder, name, view.TileSize, flags: ImGuiSelectableFlags.AllowDoubleClick);
                if (clicked && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) OpenAssetFolder(folder, reveal: true);
                if (!view.IsList && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(ProjectFolder(folder));
                AcceptScriptMove(folder);
                DrawFolderMenu(folder);
                ImGui.PopID();
            }
        foreach (var file in _assetFiles)
            if (view.Shows(file, _assetFolder)) { Place(); DrawAssetRow(file, Label(file), view); }
        foreach (var script in _scriptFiles)
            if (view.Shows(InAssets(script), _assetFolder)) { Place(); DrawScriptRow(script, Label(InAssets(script)), view); }
        if (shown > 0) return;
        if (filtering) EditorWidgets.EmptyState(_assetScope == AssetScope.Folder && _assetFolder.Length > 0
            ? "No matches in this folder. Search the whole project to look everywhere." : "No matches.");
        else if (_assetFolder.Length > 0) EditorWidgets.EmptyState("This folder is empty. Right-click to create something here.");
        else EditorWidgets.EmptyState("No assets yet. Drop files here, import a path, or use New to create a material or a C# behaviour.");

        void Place()
        {
            if (shown++ % columns != 0) ImGui.SameLine();
        }
        string Label(string file) => filtering && view.IsList ? ProjectFolder(file) : Path.GetFileName(file);
    }

    private void DrawAssetRow(string asset, string label, AssetBrowserView view)
    {
        ImGui.PushID(asset);
        var visible = ImGui.IsRectVisible(new Vector2((view.IsList ? 36 : view.TileSize + 24) * Scale));
        var preview = visible ? Preview(asset) : null;
        var name = GitBadge(_assets.TextureFile(asset)) + DisplayName(label);
        var clicked = view.IsList
            ? EditorWidgets.IconSelectionRow(AssetIcon(asset), name, asset == _selectedAsset,
                ImGuiSelectableFlags.AllowDoubleClick, height: 32, thumbnail: true, preview: preview)
            : EditorWidgets.AssetTile(AssetIcon(asset), name, view.TileSize, asset == _selectedAsset, ImGuiSelectableFlags.AllowDoubleClick, preview);
        DragAssetSource(asset);
        if (ImGui.IsItemHovered() && !ImGui.IsMouseDragging(ImGuiMouseButton.Left)) EditorWidgets.SetTooltip(asset);
        if (clicked)
            Try(() =>
            {
                SelectAsset(asset);
                if (_sourceControlOpen) SelectGitFile(_assets.TextureFile(asset), showHistory: false);
                if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) UseAsset(asset);
            });
        if (EditorWidgets.BeginPopupContextItem("Asset"))
        {
            DrawRevealAsset(asset);
            if (ImGui.MenuItem("Move or rename…"))
            {
                _movingAsset = asset;
                _moveDestination = asset;
            }
            if (ImGui.MenuItem("Find references")) Try(() =>
            {
                SelectAsset(asset);
                _assetUsers = _assets.ReferencesTo(asset);
            });
            if (_gitRepository is not null && ImGui.MenuItem("Source control history")) SelectGitFile(_assets.TextureFile(asset));
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    /// <summary>
    /// A C# behaviour file, by its project-relative path: double-click opens it in the IDE, dragging it onto a node in the
    /// hierarchy attaches it, and dragging it onto a folder in the tree moves it.
    /// </summary>
    private void DrawScriptRow(string file, string label, AssetBrowserView view)
    {
        ImGui.PushID("script:" + file);
        var path = Path.Combine(_project.PathOnDisk, file);
        var name = GitBadge(path) + DisplayName(label);
        var clicked = view.IsList
            ? EditorWidgets.IconSelectionRow(EditorIcon.FileCode, name, file == _selectedScript,
                ImGuiSelectableFlags.AllowDoubleClick, height: 32, thumbnail: true)
            : EditorWidgets.AssetTile(EditorIcon.FileCode, name, view.TileSize, file == _selectedScript, ImGuiSelectableFlags.AllowDoubleClick);
        if (ImGui.BeginDragDropSource())
        {
            _draggedScript = file;
            ImGui.SetDragDropPayload(ScriptPayload, IntPtr.Zero, 0);
            ImGui.TextUnformatted(EditorWidgets.Label(EditorIcon.FileCode, Path.GetFileNameWithoutExtension(file)));
            ImGui.EndDragDropSource();
        }
        if (ImGui.IsItemHovered() && !ImGui.IsMouseDragging(ImGuiMouseButton.Left))
            EditorWidgets.SetTooltip($"{file}\nDouble-click to open in the IDE. Drag onto a node to attach it, or onto a folder to move it.");
        if (clicked)
            Try(() =>
            {
                SelectScript(file);
                if (_sourceControlOpen) SelectGitFile(path, showHistory: false);
                if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) ProjectIde.Open(_project, path);
            });
        if (EditorWidgets.BeginPopupContextItem("Script"))
        {
            DrawRevealAsset(InAssets(file));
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
    private unsafe void AcceptScriptMove(string folder)
    {
        if (_draggedScript is not { } file || !ImGui.BeginDragDropTarget()) return;
        var payload = ImGui.AcceptDragDropPayload(ScriptPayload);
        if (payload.NativePtr != null && payload.IsDelivery())
            MoveScript(file, ProjectAssets.InFolder(ProjectFolder(folder), Path.GetFileName(file)));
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
        OpenAssetFolder(ParentFolder(InAssets(moved)), reveal: true);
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
        ImGui.TextColored(Muted, $"In {ProjectFolder(_assetFolder)}");
        EditorWidgets.InputTextWithHint("##name", "Name", ref _newAssetName, 65);
        if (EditorWidgets.Action("Folder"))
            CreateAsset(name => _assets.NewFolder(_assetFolder, name), folder: true);
        // A behaviour lives in the open folder, as in Unity.
        if (EditorWidgets.Action("C# behaviour"))
            CreateScript(_newAssetName.Trim(), ProjectFolder(_assetFolder));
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
        RefreshLists();
        if (folder) OpenAssetFolder(key, reveal: true);
        else SelectAsset(key);
        _newAssetName = "";
        ImGui.CloseCurrentPopup();
        Report($"Created {ProjectFolder(key)}");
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

    private AssetPreview Preview(string key) =>
        _assetPreviews.Get(key, asset => AssetPreviewCache.Read(_project, _assets, asset));

    private void DrawAssetMoveDialog()
    {
        if (_movingAsset is not { } key) return;
        ImGui.OpenPopup("Move or rename asset");
        if (!EditorWidgets.BeginPopupModal("Move or rename asset", ImGuiWindowFlags.AlwaysAutoResize)) return;
        ImGui.TextUnformatted($"From Assets/{key}");
        ImGui.TextUnformatted("Destination relative to Assets, including the extension");
        ImGui.SetNextItemWidth(420 * Scale);
        var enter = EditorWidgets.InputTextWithHint("##destination", "Folder/name.ext", ref _moveDestination, 512, ImGuiInputTextFlags.EnterReturnsTrue);
        if (HasUnsavedScenes) ImGui.TextUnformatted("Save all open scenes first. Moving reloads their edit history.");
        var ready = !HasUnsavedScenes && _moveDestination.Trim().Length > 0 && _moveDestination != key;
        ImGui.BeginDisabled(!ready);
        if ((EditorWidgets.Dialog("Move", EditorTone.Primary) || enter) && ready) Try(() =>
        {
            var destination = _moveDestination.Trim().Replace('\\', '/');
            using (_project.Lock()) _assets.MoveAsset(key, destination);
            _movingAsset = null;
            ImGui.CloseCurrentPopup();
            foreach (var name in _openScenes.Keys.ToArray()) _openScenes[name] = ReadDocument(name);
            Load(_sceneName);
            OpenAssetFolder(ParentFolder(destination), reveal: true);
            SelectAsset(destination);
            Report($"Moved {key} to {destination}");
        });
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (EditorWidgets.Action("Cancel")) { _movingAsset = null; ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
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
        _assetUsers = null;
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
        _selectedAssetGuid = _assets.Metadata(key).Guid;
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
        var folder = _assetFolder;
        using (_project.Lock()) key = _assets.ImportFile(source, folder);
        RefreshLists();
        OpenAssetFolder(folder);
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
        if (EditorWidgets.Action("Find references")) Try(() => _assetUsers = _assets.ReferencesTo(key));
        if (_assetUsers is { } users)
        {
            if (users.Length == 0) ImGui.TextWrapped("No saved references found.");
            foreach (var user in users) ImGui.TextWrapped(user);
        }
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
            DrawSurfaceGraph(material);
            if (EditorWidgets.Action("Save material")) Try(() =>
            {
                var settings = material.Deserialize<SurfaceSettings>(Workspace.Json)!;
                _ = settings.Graph?.Compile();
                using (_project.Lock()) _assets.WriteMaterial(key, settings, overwrite: true);
                RefreshAssetResources();
                Report($"Saved {key}");
            });
        }
        if (_importDraft is not { } settings) return;
        EditorWidgets.Section(EditorIcon.Settings, "Import settings");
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
