using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;
using Vultured.Logic;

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
    private ILookup<string, string> _assetFolders = Array.Empty<string>().ToLookup(ParentFolder);
    private ILookup<string, string> _folderFiles = Array.Empty<string>().ToLookup(ParentFolder);
    private ILookup<string, string> _folderScripts = Array.Empty<string>().ToLookup(ParentFolder);
    private string _assetFolder = "";
    private bool _revealAssetFolder;
    private bool _resetAssetScroll;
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
    private Guid? _selectedAssetGuid;
    private string _reimportSource = "";
    /// <summary>Counts the readings of the file lists, and the entries of the browser made from the last one.</summary>
    private int _assetListVersion;
    private (int Version, AssetBrowserView View, string Folder, AssetEntry[] Entries) _assetEntries = (-1, default, "", []);

    private void RefreshAssetBrowser()
    {
        _assetFiles = _assets.ListFiles();
        _assetListVersion++;
        _selectedImages.IntersectWith(_assetFiles);
        _presets = ComponentPresets.List(_assets);
        _folderFiles = _assetFiles.ToLookup(ParentFolder);
        _assetFolders = Directory.EnumerateDirectories(_project.Assets, "*", ProjectAssets.Recursive)
            .Select(path => Path.GetRelativePath(_project.Assets, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal).ToLookup(ParentFolder);
        RefreshScriptFiles();
        if (_assetFolder.Length != 0 && !_assetFolders[ParentFolder(_assetFolder)].Contains(_assetFolder)) OpenAssetFolder("");
        if (_selectedAsset is { } key && !_assetFiles.Contains(key)) _selectedAsset = null;
        _assetPreviews.Clear();
        _assetUsers = null;
    }

    private void RefreshScriptFiles()
    {
        _scriptFiles = _sources.List();
        _assetListVersion++;
        _folderScripts = _scriptFiles.ToLookup(script => ParentFolder(InAssets(script)));
        if (_selectedScript is { } script && !_scriptFiles.Contains(script)) _selectedScript = null;
    }

    /// <summary>A project-relative script such as Assets/Enemies/Zombie.cs, relative to Assets/ like the asset keys.</summary>
    private static string InAssets(string file) => file[(ScriptSources.Root.Length + 1)..];
    private static string ProjectFolder(string folder) => folder.Length == 0 ? ScriptSources.Root : $"{ScriptSources.Root}/{folder}";
    private static string ParentFolder(string path) => (Path.GetDirectoryName(path) ?? "").Replace('\\', '/');

    private void OpenAssetFolder(string folder, bool reveal = false)
    {
        _assetFolder = folder;
        _selectedImages.Clear();
        _revealAssetFolder |= reveal;
        ClearAssetFilters();
    }

    private void ClearAssetFilters()
    {
        _assetSearch = "";
        _assetType = AssetType.All;
        _assetScope = AssetScope.Folder;
        _resetAssetScroll = true;
    }

    private void DrawAssetsPanel()
    {
        _assetPreviews.NextFrame();
        if (!_assetsOpen) { _assetsDockId = 0; return; }
        if (_focusSearch == EditorCommand.FindAssets) ImGui.SetNextWindowFocus();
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
        var layout = new AssetBrowserLayout(ImGui.GetContentRegionAvail().X / Scale);
        var before = AssetView;
        var submit = DrawAssetToolbar(layout);
        if (submit && AssetView.Filtering)
        {
            if (AssetEntries(AssetView) is [var match])
            {
                if (match.Kind == AssetEntryKind.Script) SelectScript(match.Path);
                else Try(() => SelectAsset(match.Path));
            }
        }
        if (before != AssetView) _resetAssetScroll = true;

        var height = MathF.Max(1, ImGui.GetContentRegionAvail().Y);
        var tree = layout.TreeWidth(_assetTreeWidth);
        if (tree > 0)
        {
            if (ImGui.BeginChild("##assetFolders", new(tree * Scale, height)))
            {
                DrawFolderRoot();
                _revealAssetFolder = false;
            }
            ImGui.EndChild();
            ImGui.SameLine(0, 0);
            var grip = new Vector2(10 * Scale, height);
            ImGui.InvisibleButton("##assetSplitter", grip);
            var active = ImGui.IsItemHovered() || ImGui.IsItemActive();
            if (active) ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEW);
            var top = ImGui.GetItemRectMin() + new Vector2(grip.X / 2, 0);
            ImGui.GetWindowDrawList().AddLine(top, top + new Vector2(0, height),
                ImGui.GetColorU32(active ? ImGuiCol.NavCursor : ImGuiCol.Separator), Scale);
            if (ImGui.IsItemActive()) _assetTreeWidth = layout.TreeWidth(tree + ImGui.GetIO().MouseDelta.X / Scale);
            ImGui.SameLine(0, 0);
        }

        var openCreate = false;
        var io = ImGui.GetIO();
        var scrollFlags = io.KeyCtrl ? ImGuiWindowFlags.NoScrollWithMouse : ImGuiWindowFlags.None;
        if (_resetAssetScroll) ImGui.SetNextWindowScroll(Vector2.Zero);
        if (ImGui.BeginChild("##assetEntries", new(0, height), ImGuiChildFlags.None, scrollFlags))
        {
            _resetAssetScroll = false;
            if (io.KeyCtrl && io.MouseWheel != 0 && ImGui.IsWindowHovered()) SetAssetZoom(_preferences.AssetZoom + Math.Sign(io.MouseWheel));
            DrawAssetEntries(AssetView.ForHeight(height / Scale));
            openCreate = ImGui.IsWindowHovered() && !ImGui.IsAnyItemHovered() && ImGui.IsMouseReleased(ImGuiMouseButton.Right);
        }
        ImGui.EndChild();
        if (openCreate) ImGui.OpenPopup("New asset");
        DrawCreateAsset();
        DrawScriptDialogs();
        DrawAssetMoveDialog();
    }

    private void DrawFolderRoot()
    {
        var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.DefaultOpen
            | (_assetFolder.Length == 0 ? ImGuiTreeNodeFlags.Selected : ImGuiTreeNodeFlags.None)
            | (_assetFolders.Count == 0 ? ImGuiTreeNodeFlags.Leaf : ImGuiTreeNodeFlags.None);
        if (_revealAssetFolder && _assetFolder.Length > 0) ImGui.SetNextItemOpen(true);
        var open = EditorWidgets.TreeRow(EditorIcon.FolderOpen, ScriptSources.Root, flags);
        AcceptScriptMove("");
        if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen()) OpenAssetFolder("");
        DrawFolderMenu("");
        if (!open) return;
        DrawFolderChildren("");
        ImGui.TreePop();
    }

    private void DrawFolderChildren(string parent)
    {
        foreach (var folder in _assetFolders[parent])
        {
            var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth
                | (_assetFolder == folder ? ImGuiTreeNodeFlags.Selected : ImGuiTreeNodeFlags.None)
                | (_assetFolders.Contains(folder) ? ImGuiTreeNodeFlags.None : ImGuiTreeNodeFlags.Leaf);
            if (_revealAssetFolder && _assetFolder.StartsWith(folder + "/", StringComparison.Ordinal))
                ImGui.SetNextItemOpen(true);
            var icon = _assetFolder == folder ? EditorIcon.FolderOpen : EditorIcon.Folder;
            var open = EditorWidgets.TreeRow(icon, $"{DisplayName(Path.GetFileName(folder))}###{folder}", flags);
            if (_revealAssetFolder && _assetFolder == folder && !ImGui.IsItemVisible()) ImGui.SetScrollHereY(.5f);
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

    private AssetEntry[] AssetEntries(AssetBrowserView view)
    {
        if (_assetEntries.Version != _assetListVersion || _assetEntries.View != view || _assetEntries.Folder != _assetFolder)
            _assetEntries = (_assetListVersion, view, _assetFolder, view.Filtering
                ? [.. _assetFiles.Where(file => view.Shows(file, _assetFolder)).Select(file => new AssetEntry(AssetEntryKind.Asset, file)),
                    .. _scriptFiles.Where(script => view.Shows(InAssets(script), _assetFolder)).Select(script => new AssetEntry(AssetEntryKind.Script, script))]
                : [.. _assetFolders[_assetFolder].Select(folder => new AssetEntry(AssetEntryKind.Folder, folder)),
                    .. _folderFiles[_assetFolder].Select(file => new AssetEntry(AssetEntryKind.Asset, file)),
                    .. _folderScripts[_assetFolder].Select(script => new AssetEntry(AssetEntryKind.Script, script))]);
        return _assetEntries.Entries;
    }

    private void DrawAssetEntries(AssetBrowserView view)
    {
        var columns = view.IsList ? 1 : Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + ImGui.GetStyle().ItemSpacing.X)
            / (view.TileSize * Scale + ImGui.GetStyle().ItemSpacing.X)));
        var entries = AssetEntries(view);
        // The row a drag began on stays drawn, since it draws what follows the pointer.
        var dragged = _draggedAsset ?? _draggedScript;
        var held = dragged is null ? -1 : Array.FindIndex(entries, entry => entry.Path == dragged);
        EditorWidgets.VisibleRows((entries.Length + columns - 1) / columns, held < 0 ? -1 : held / columns, row =>
        {
            for (var index = row * columns; index < Math.Min(entries.Length, (row + 1) * columns); index++)
            {
                if (index % columns != 0) ImGui.SameLine();
                var path = entries[index].Path;
                switch (entries[index].Kind)
                {
                    case AssetEntryKind.Folder: DrawFolderRow(path, view); break;
                    case AssetEntryKind.Asset: DrawAssetRow(path, view.LabelFor(path), view); break;
                    case AssetEntryKind.Script: DrawScriptRow(path, view.LabelFor(InAssets(path)), view); break;
                }
            }
        });
        if (entries.Length > 0) return;
        if (view.Filtering)
        {
            EditorWidgets.EmptyState("No matching assets.");
            if (_assetScope == AssetScope.Folder && _assetFolder.Length > 0 && EditorWidgets.Action("Search entire project"))
                _assetScope = AssetScope.Project;
            if (EditorWidgets.Action("Clear filters")) ClearAssetFilters();
        }
        else if (_assetFolder.Length > 0) EditorWidgets.EmptyState("This folder is empty. Right-click to create something here.");
        else EditorWidgets.EmptyState("No assets yet. Drop files here, import a path, or use New to create a material or a C# behaviour.");
    }

    private void DrawFolderRow(string folder, AssetBrowserView view)
    {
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

    private void DrawAssetRow(string asset, string label, AssetBrowserView view)
    {
        ImGui.PushID(asset);
        var preview = Preview(asset);
        var name = (_gitRepository is null ? "" : GitBadge(Path.Combine(_project.Assets, asset))) + DisplayName(label);
        var selected = asset == _selectedAsset || _selectedImages.Contains(asset);
        var clicked = view.IsList
            ? EditorWidgets.IconSelectionRow(AssetIcon(asset), name, selected,
                ImGuiSelectableFlags.AllowDoubleClick, height: 32, thumbnail: true, preview: preview)
            : EditorWidgets.AssetTile(AssetIcon(asset), name, view.TileSize, selected, ImGuiSelectableFlags.AllowDoubleClick, preview);
        DragAssetSource(asset);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort) && !ImGui.IsMouseDragging(ImGuiMouseButton.Left)) EditorWidgets.SetTooltip(asset);
        if (clicked && !SelectMoreImages(asset))
            Try(() =>
            {
                SelectAsset(asset);
                if (_sourceControlOpen) SelectGitFile(_assets.TextureFile(asset), showHistory: false);
                if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) UseAsset(asset);
            });
        if (EditorWidgets.BeginPopupContextItem("Asset"))
        {
            if (ProjectAssets.IsPrefab(asset) && ImGui.MenuItem("Open prefab")) Try(() => OpenPrefab(asset));
            if (ProjectAssets.IsPrefab(asset) && ImGui.MenuItem("Export as glTF…", "", false, Editing)) ShowExportDialog(asset);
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
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort) && !ImGui.IsMouseDragging(ImGuiMouseButton.Left))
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
            if (ImGui.MenuItem("Attach to selection", "", false, _selection.Ids.Count > 0)) AttachScript(file, SelectedNodes());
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
            Try(() => MoveScript(file, ProjectAssets.InFolder(ProjectFolder(folder), Path.GetFileName(file))));
        ImGui.EndDragDropTarget();
    }

    /// <summary>
    /// Moves or renames a script. Nodes keep the class through a move. A rename renames the class too, with the type in the files
    /// of the scenes and prefabs, so the open ones that use it are read again.
    /// </summary>
    private void MoveScript(string file, string destination)
    {
        if (file == destination) return;
        var (oldName, newName) = (Path.GetFileNameWithoutExtension(file), Path.GetFileNameWithoutExtension(destination));
        var renamed = oldName != newName;
        string[] users = [];
        if (renamed)
        {
            var type = _sources.TypeOf(file);
            var open = _openScenes.Select(pair => (Name: pair.Key, pair.Value.Scene, pair.Value.Dirty)).Append((Name: _sceneName, Scene: _editScene, Dirty: _dirty));
            var found = open.Where(scene => SceneEditing.Traverse(scene.Scene.Root).Any(node => node.Behaviours.Contains(type))).ToArray();
            if (found.Length > 0 && !Editing) throw new InvalidOperationException($"Stop Play to rename {oldName}, which the open scene uses.");
            if (found.FirstOrDefault(scene => scene.Dirty).Name is { } unsaved)
                throw new InvalidOperationException($"Save {unsaved} first. It uses {oldName}, and the rename reads it again.");
            users = [.. found.Select(scene => scene.Name)];
        }
        var moved = _sources.Move(file, destination);
        foreach (var name in users)
            if (_openScenes.ContainsKey(name)) _openScenes[name] = ReadDocument(name);
        if (users.Contains(_sceneName)) Load(_sceneName);
        RefreshScriptFiles();
        OpenAssetFolder(ParentFolder(InAssets(moved)), reveal: true);
        SelectScript(moved);
        if (_scriptJob is null) StartScriptCompile();
        var naming = renamed ? _sources.Naming(oldName) : [];
        Report(naming.Length == 0 ? $"Moved {file} to {moved}" : $"Moved {file} to {moved}. {string.Join(", ", naming)} still name{(naming.Length == 1 ? "s" : "")} {oldName}.");
    }

    private void DrawScriptDialogs()
    {
        if (_renamingScript is not null) ImGui.OpenPopup("Rename script");
        if (EditorWidgets.BeginDialog("Rename script", 380))
        {
            EditorWidgets.EmptyState("The class is renamed with the file, in the saved scenes and prefabs too.");
            if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(-1);
            var enter = EditorWidgets.InputTextWithHint("##scriptName", "Class name", ref _scriptRename, 65,
                ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
            var valid = ScriptSources.IsValidName(_scriptRename.Trim());
            if (!valid) EditorWidgets.ErrorText("Use a PascalCase class name such as PlayerMovement.");
            if ((EditorWidgets.Dialog("Rename", EditorTone.Primary, valid) || enter && valid) && _renamingScript is { } file) Try(() =>
            {
                MoveScript(file, ProjectAssets.InFolder(ParentFolder(file), _scriptRename.Trim() + ".cs"));
                _renamingScript = null;
                ImGui.CloseCurrentPopup();
            });
            ImGui.SameLine();
            if (EditorWidgets.CancelDialog()) { _renamingScript = null; ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
        if (_deletingScript is not null) ImGui.OpenPopup("Delete script?");
        if (EditorWidgets.BeginDialog("Delete script?", 420))
        {
            EditorWidgets.WrappedText($"Delete {_deletingScript}? Nodes that use its behaviour stop running it.");
            if (EditorWidgets.Dialog("Delete", EditorTone.Danger) && _deletingScript is { } file)
            {
                Try(() =>
                {
                    _sources.Delete(file);
                    RefreshScriptFiles();
                    if (_scriptJob is null) StartScriptCompile();
                    Report($"Deleted {file}");
                    _deletingScript = null;
                    ImGui.CloseCurrentPopup();
                });
            }
            ImGui.SameLine();
            if (EditorWidgets.CancelDialog()) { _deletingScript = null; ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
    }

    private static EditorIcon AssetIcon(string asset)
    {
        if (ProjectAssets.IsModel(asset)) return EditorIcon.Box;
        if (ProjectAssets.IsPrefab(asset)) return EditorIcon.Package;
        if (ProjectAssets.IsMaterial(asset)) return EditorIcon.Layers;
        if (ProjectAssets.IsInputMap(asset)) return EditorIcon.Keyboard;
        if (ProjectAssets.IsTileset(asset)) return EditorIcon.BrickWall;
        if (ProjectAssets.IsSurfaceType(asset)) return EditorIcon.Layers;
        if (ProjectAssets.IsWeatherProfile(asset)) return EditorIcon.Droplets;
        if (ProjectAssets.IsFracture(asset)) return EditorIcon.Puzzle;
        if (ProjectAssets.IsRagdoll(asset)) return EditorIcon.Bone;
        if (ProjectAssets.IsAvatar(asset)) return EditorIcon.PersonStanding;
        if (ProjectAssets.IsAnimatorController(asset)) return EditorIcon.GitBranch;
        if (ProjectAssets.IsGraph(asset)) return asset.EndsWith(BehaviourTreeGraph.Extension, StringComparison.OrdinalIgnoreCase) ? EditorIcon.GitBranch : EditorIcon.CircleDot;
        if (ProjectAssets.IsSpriteRig(asset)) return EditorIcon.Bone;
        if (ProjectAssets.IsDialogue(asset)) return EditorIcon.MessageCircle;
        if (ProjectAssets.IsSubtitleTrack(asset)) return EditorIcon.Captions;
        if (ProjectAssets.IsLightProfile(asset) || LightProfile.IsBuiltIn(asset)) return EditorIcon.Lightbulb;
        if (ProjectAssets.IsPreset(asset)) return EditorIcon.Settings;
        if (ProjectAssets.IsStringTable(asset)) return EditorIcon.Globe;
        if (ProjectAssets.IsFont(asset)) return EditorIcon.Type;
        if (ProjectAssets.IsSkybox(asset)) return EditorIcon.Mountain;
        if (ProjectAssets.IsImage(asset)) return EditorIcon.Image;
        return Path.GetExtension(asset).ToLowerInvariant() switch
        {
            ".wav" or ".ogg" or ".mp3" or ".flac" or ".opus" or ".m4a" => EditorIcon.Volume2,
            ".mp4" or ".webm" or ".mov" or ".mkv" => EditorIcon.Film,
            ".cs" or ".glsl" or ".vert" or ".frag" or ".comp" or ".wgsl" => EditorIcon.FileCode,
            ".json" => EditorIcon.FileJson,
            _ => EditorIcon.File,
        };
    }

    private void DrawCreateAsset()
    {
        ImGui.SetNextWindowSize(new(252 * Scale, 0));
        if (!EditorWidgets.BeginPopup("New asset")) return;
        EditorWidgets.EmptyState($"Create in {ProjectFolder(_assetFolder)}");
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        EditorWidgets.InputTextWithHint("##name", "Name", ref _newAssetName, 65, ImGuiInputTextFlags.AutoSelectAll);
        var value = _newAssetName.Trim();
        var valid = Workspace.IsValidName(value);
        var script = ScriptSources.IsValidName(value);
        if (value.Length > 0 && !valid && !script) EditorWidgets.ErrorText("Use letters, digits, hyphens or underscores.");
        else if (value.Length == 0) EditorWidgets.EmptyState("Type a name first.");
        if (EditorWidgets.Toolbar(EditorIcon.FolderPlus, "Folder", enabled: valid))
            CreateAsset(name => _assets.NewFolder(_assetFolder, name), folder: true);
        if (EditorWidgets.Toolbar(EditorIcon.FileCode, "C# behaviour", enabled: script))
            CreateScript(value, ProjectFolder(_assetFolder));
        if (!script && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            EditorWidgets.SetTooltip("Use a PascalCase class name such as PlayerMovement.");
        if (EditorWidgets.Toolbar(EditorIcon.Palette, "Material", enabled: valid))
            CreateAsset(name =>
            {
                var key = ProjectAssets.InFolder(_assetFolder, name + ProjectAssets.MaterialExtension);
                _assets.WriteMaterial(key, new SurfaceSettings(), overwrite: false);
                return key;
            });
        if (EditorWidgets.Toolbar(EditorIcon.FileCode, "Shader", enabled: valid))
            CreateAsset(name => _assets.CreateShader(ProjectAssets.InFolder(_assetFolder, name + ShaderAsset.Extension)));
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("A GLSL surface function for materials, with its WGSL twin for the browser.");
        if (EditorWidgets.Toolbar(EditorIcon.Keyboard, "Input actions", enabled: valid))
            CreateAsset(name =>
            {
                var key = ProjectAssets.InFolder(_assetFolder, name + InputActionMap.Extension);
                _assets.WriteInputMap(key, InputActionMap.Starter(), overwrite: false);
                return key;
            });
        if (EditorWidgets.Toolbar(EditorIcon.Image, "Sprite atlas", enabled: valid))
            CreateAsset(name =>
            {
                var key = ProjectAssets.InFolder(_assetFolder, name + SpriteAtlas.Extension);
                _assets.WriteAtlas(key, new(), overwrite: false);
                return key;
            });
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("Packs the images of this folder into one texture.");
        if (EditorWidgets.Toolbar(EditorIcon.BrickWall, "Tileset", enabled: valid))
            CreateAsset(name =>
            {
                var key = ProjectAssets.InFolder(_assetFolder, name + Tileset.Extension);
                _assets.WriteTileset(key, new(), overwrite: false);
                return key;
            });
        if (EditorWidgets.Toolbar(EditorIcon.Layers, "Surface type", enabled: valid))
            CreateAsset(name =>
            {
                var key = ProjectAssets.InFolder(_assetFolder, name + SurfaceType.Extension);
                _assets.WriteSurfaceType(key, new(), overwrite: false);
                return key;
            });
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("Footsteps, impacts, friction and bounce of a material such as wood.");
        if (EditorWidgets.Toolbar(EditorIcon.Droplets, "Weather profile", enabled: valid))
            CreateAsset(name =>
            {
                var key = ProjectAssets.InFolder(_assetFolder, name + WeatherProfile.Extension);
                _assets.WriteWeatherProfile(key, new(), overwrite: false);
                return key;
            });
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("Clouds, rain, snow, fog, wind, light and sounds of one weather.");
        if (EditorWidgets.Toolbar(EditorIcon.Globe, "String table", enabled: valid))
            CreateAsset(name =>
            {
                var key = ProjectAssets.InFolder(_assetFolder, name + StringTable.CsvExtension);
                _assets.WriteStringTable(key, new("en"), overwrite: false);
                OpenStrings(key);
                return key;
            });
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("The game's texts in each of its languages, for App.Localization and the Text key of components.");
        if (EditorWidgets.Toolbar(EditorIcon.GitBranch, "Animator controller", enabled: valid))
        {
            var model = AnimatorCharacter()?.Components is { } played ? played.Animator?.Asset ?? played.SpriteRig?.Rig : null;
            string? created = null;
            CreateAsset(name =>
            {
                var key = ProjectAssets.InFolder(_assetFolder, name + AnimatorController.Extension);
                string[] clips = model is null ? [] : [.. _assets.Read(model).Animations.Select(clip => clip.Name)];
                _assets.WriteAnimatorController(key, AnimatorControllerEditing.Starter(model, clips), overwrite: false);
                return created = key;
            });
            if (created is not null) Try(() => OpenAnimator(created));
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("States and transitions that choose the clips of a character. It starts with the model of the selected Animator.");
        DrawNewGraph(EditorIcon.CircleDot, "State machine", StateMachineGraph.Extension, "States with tasks, and the transitions between them, for what a character or a machine does.", valid);
        DrawNewGraph(EditorIcon.GitBranch, "Behaviour tree", BehaviourTreeGraph.Extension, "Tasks in order of priority that a character chooses from again and again.", valid);
        if (EditorWidgets.Toolbar(EditorIcon.Bone, "Sprite rig", enabled: valid))
        {
            string? made = null;
            CreateAsset(name =>
            {
                var key = ProjectAssets.InFolder(_assetFolder, name + SpriteRigAsset.Extension);
                _assets.WriteSpriteRig(key, RigEditing.Starter(null, null, SceneView2D.PixelsPerUnit(_editScene)), overwrite: false);
                return made = key;
            });
            if (made is not null) Try(() => OpenRig(made));
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("Bones, parts and clips of a character made of sprites. Right after, choose its image in the Rig editor.");
        if (EditorWidgets.Toolbar(EditorIcon.MessageCircle, "Dialogue", enabled: valid))
            CreateAsset(name =>
            {
                var key = ProjectAssets.InFolder(_assetFolder, name + DialogueAsset.Extension);
                _assets.WriteDialogue(key, DialogueEditing.Starter, overwrite: false);
                OpenDialogue(key);
                return key;
            });
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("Lines, choices, conditions and variables of a conversation.");
        var selected = _selection.Ids.Count == 1 && _selection.Active is { } id ? SceneEditing.Find(_editScene, id) : null;
        var label = selected?.Prefab is null ? "Prefab from selection" : "Variant from selection";
        if (EditorWidgets.Toolbar(EditorIcon.Package, label, enabled: valid && selected?.Parent is not null))
            CreateAsset(name => _project.Prefabs.Create(ProjectAssets.InFolder(_assetFolder, name + PrefabAssets.Extension), selected!));
        if (selected?.Parent is null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            EditorWidgets.SetTooltip("Select one object other than the scene root.");
        ImGui.EndPopup();
    }

    private void DrawNewGraph(EditorIcon icon, string label, string extension, string tooltip, bool enabled)
    {
        if (EditorWidgets.Toolbar(icon, label, enabled: enabled))
        {
            string? created = null;
            CreateAsset(name =>
            {
                var key = ProjectAssets.InFolder(_assetFolder, name + extension);
                _assets.WriteGraph(key, LogicGraphEditing.Starter(key), overwrite: false);
                return created = key;
            });
            if (created is not null) Try(() => OpenLogic(created));
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip(tooltip);
    }

    private void CreateAsset(Func<string, string> create, bool folder = false) => Try(() =>
    {
        var name = _newAssetName.Trim();
        Workspace.CheckName(name);
        string key;
        using (_project.Lock()) key = create(name);
        RefreshLists();
        if (folder) OpenAssetFolder(key, reveal: true);
        else
        {
            ClearAssetFilters();
            SelectAsset(key);
        }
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
        ClearAssetFilters();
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
        if (!EditorWidgets.BeginDialog("Move or rename asset", 460)) return;
        EditorWidgets.WrappedText($"From Assets/{key}");
        EditorWidgets.EmptyState("Destination relative to Assets, including the extension");
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        var enter = EditorWidgets.InputTextWithHint("##destination", "Folder/name.ext", ref _moveDestination, 512, ImGuiInputTextFlags.EnterReturnsTrue);
        if (HasUnsavedScenes) EditorWidgets.ErrorText("Save all open scenes first. Moving reloads their edit history.");
        var editing = key.Equals(_sceneName, StringComparison.OrdinalIgnoreCase) || _openScenes.ContainsKey(key);
        if (editing) EditorWidgets.ErrorText("Close this prefab first.");
        var ready = !HasUnsavedScenes && !editing && _moveDestination.Trim().Length > 0 && _moveDestination != key;
        ImGui.BeginDisabled(!ready);
        if ((EditorWidgets.Dialog("Move", EditorTone.Primary) || enter) && ready) Try(() =>
        {
            var destination = _moveDestination.Trim().Replace('\\', '/');
            using (_project.Lock()) _assets.MoveAsset(key, destination);
            // The regions being edited go with their image.
            if (_slicerKey == key) _slicerKey = destination;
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
        if (EditorWidgets.CancelDialog()) { _movingAsset = null; ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
    }

    private void SelectScript(string file)
    {
        SelectAsset(null);
        _selectedImages.Clear();
        _selectedScript = file;
        _inspectorRequest = InspectorPage.Asset;
    }

    private void SelectAsset(string? key)
    {
        _selectedScript = null;
        if (key is not null) _inspectorRequest = InspectorPage.Asset;
        if (key == _selectedAsset && _assetProblem is null) return;
        _assetUsers = null;
        _selectedAsset = key;
        _selectedAssetGuid = null;
        _reimportSource = "";
        if (key is not null)
        {
            OpenDrafts(key);
            return;
        }
        CloseDrafts();
        _assetProblem = null;
    }

    private void ImportDroppedFiles(string[] paths)
    {
        if (!Editing)
        {
            Report(_play is not null ? "Stop Play to import files." : "Wait for the current task to finish, then drop the files again.", error: true);
            return;
        }
        if (paths is [var single])
        {
            Try(() => ImportOneFile(single));
            return;
        }
        var failures = new List<string>();
        foreach (var path in paths)
            try { ImportOneFile(path); }
            catch (Exception error) when (error is not OutOfMemoryException) { failures.Add($"{Path.GetFileName(path)}: {error.GetBaseException().Message}"); }
        var models = paths.Count(ProjectAssets.IsModel);
        Report(AssetDrop.ImportSummary(paths.Length - models, models, failures), error: failures.Count > 0);
    }

    private void ImportFileFromField() => Try(() =>
    {
        ImportOneFile(_assetFile.Trim().Trim('"'));
        _assetFile = "";
    });

    /// <summary>Imports a file. A model is shown in the import dialog first.</summary>
    private void ImportOneFile(string source)
    {
        if (!ProjectAssets.IsModel(source)) ImportFileNow(source);
        else if (File.Exists(source)) _modelImports.Enqueue(Path.GetFullPath(source));
        else throw new FileNotFoundException($"The file '{source}' was not found.");
    }

    private void ImportFileNow(string source, ModelImportSettings? model = null)
    {
        string key;
        var folder = _assetFolder;
        using (_project.Lock()) key = _assets.ImportFile(source, folder, model: model);
        RefreshLists();
        OpenAssetFolder(folder);
        SelectAsset(key);
        Report($"Imported {key}");
    }

    private void UseAsset(string key)
    {
        if (ProjectAssets.IsMaterial(key))
        {
            var selected = SelectedNodes();
            var name = DisplayName(Path.GetFileName(key));
            var nodes = AssetDrop.TakingMaterial(selected);
            if (nodes.Length == 0)
            {
                Report($"Select an object with a Mesh Renderer to assign {name}.", error: true);
                return;
            }
            Mutate("Assign shared material", () =>
            {
                foreach (var node in nodes) _assets.AssignMaterial(node, key);
                _graphics.Bind(_editScene);
            }, nodes: nodes);
            Report(nodes.Length < selected.Length ? $"Assigned {name} to {nodes.Length} of {selected.Length} objects. The others have no Mesh Renderer."
                : nodes.Length == 1 ? $"Assigned {name} to {nodes[0].Name}" : $"Assigned {name} to {nodes.Length} objects");
        }
        else if (ProjectAssets.IsStringTable(key)) OpenStrings(key);
        else if (ProjectAssets.IsShader(key)) OpenSource(ProjectFolder(key), 0);
        else if (ProjectAssets.IsAnimatorController(key)) OpenAnimator(key);
        else if (ProjectAssets.IsGraph(key)) Try(() => OpenLogic(key));
        else if (ProjectAssets.IsSpriteRig(key)) Try(() => OpenRig(key));
        else if (ProjectAssets.IsPreset(key)) ApplyPreset(ComponentPresets.Read(_assets, key), InspectedNodes());
        else if (ProjectAssets.IsDialogue(key)) Try(() => OpenDialogue(key));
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
        EditorWidgets.Section(AssetIcon(key), Path.GetFileName(key), _selectedAssetGuid is null ? 0 : 30);
        if (_selectedAssetGuid is { } guid)
        {
            ImGui.SameLine();
            if (EditorWidgets.IconButton(EditorIcon.Copy, $"Copy asset GUID\n{guid:D}"))
            {
                ImGui.SetClipboardText(guid.ToString("D"));
                Report("Asset GUID copied");
            }
        }
        EditorWidgets.EmptyState(ProjectFolder(ParentFolder(key)));
        if (_assetProblem is { } unreadable)
        {
            EditorWidgets.ErrorText($"Cannot read this file: {unreadable}");
            // The formats of the project are text, and most imported files are not.
            if ((!ProjectAssets.CanImport(key) || ProjectAssets.IsShader(key) || ProjectAssets.IsStringTable(key) || ProjectAssets.IsAtlas(key))
                && EditorWidgets.Action("Open in IDE")) Try(() => OpenSource(ProjectFolder(key), 0));
        }
        var preview = Preview(key);
        var width = ImGui.GetContentRegionAvail().X;
        var side = width > 302 * Scale ? 126 * Scale : MathF.Min(width, 112 * Scale);
        if (preview is { Pixels: not null } or { Lines: not null })
        {
            preview.Draw(side);
            if (width > 302 * Scale) ImGui.SameLine();
        }
        ImGui.BeginGroup();
        EditorWidgets.WrappedText(preview.Details);
        if (ProjectAssets.IsPrefab(key) && EditorWidgets.Action("Open prefab", EditorTone.Primary)) Try(() => OpenPrefab(key));
        if (ProjectAssets.IsStringTable(key) && EditorWidgets.Action("Edit strings", EditorTone.Primary)) OpenStrings(key);
        if (ProjectAssets.IsAnimatorController(key) && EditorWidgets.Action("Open in Animator", EditorTone.Primary)) Try(() => OpenAnimator(key));
        if (ProjectAssets.IsGraph(key) && EditorWidgets.Action("Open in Logic graph", EditorTone.Primary)) Try(() => OpenLogic(key));
        if (ProjectAssets.IsSpriteRig(key))
        {
            if (EditorWidgets.Action("Open in Rig editor", EditorTone.Primary)) Try(() => OpenRig(key));
            if (EditorWidgets.Action("Add to scene")) Try(() => AddRigToScene(key));
        }
        if (ProjectAssets.IsImage(key) && EditorWidgets.Action("Make a sprite rig")) Try(() => MakeRig(key));
        if (EditorWidgets.Action("Find references")) Try(() => _assetUsers = _assets.ReferencesTo(key));
        if (_assetUsers is { } users)
        {
            if (users.Length == 0) ImGui.TextWrapped("No saved references found.");
            foreach (var user in users) EditorWidgets.WrappedText(user);
        }
        if (ProjectAssets.IsAudio(key) && EditorWidgets.Action("Play audio preview"))
            Try(() => PlayAudioPreview(key));
        if (_audioPreviewKey == key && EditorWidgets.Action("Stop audio preview")) StopAudioPreview();
        if (ProjectAssets.IsModel(key) || ProjectAssets.IsPrefab(key) || ProjectAssets.IsMaterial(key))
        {
            var needsSelection = ProjectAssets.IsMaterial(key) && AssetDrop.TakingMaterial(SelectedNodes()).Length == 0;
            ImGui.BeginDisabled(needsSelection);
            if (EditorWidgets.Action(ProjectAssets.IsMaterial(key) ? "Assign to selection" : "Add to scene")) Try(() => UseAsset(key));
            ImGui.EndDisabled();
            if (needsSelection && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                EditorWidgets.SetTooltip("Select an object with a Mesh Renderer to assign this material.");
        }
        if (ProjectAssets.IsPreset(key)) DrawPresetAsset(key);
        ImGui.EndGroup();

        if (ProjectAssets.IsShaderAsset(key)) DrawShaderAsset(key);
        if (_materialDraft is { } material) DrawMaterialAsset(key, material);
        if (_inputMapDraft is not null) DrawInputMap(key);
        if (_atlasDraft is not null) DrawAtlas(key);
        if (_tilesetDraft is not null) DrawTileset(key);
        if (_surfaceTypeDraft is not null) DrawSurfaceType(key);
        if (_weatherProfileDraft is not null) DrawWeatherProfile(key);
        if (ProjectAssets.IsRagdoll(key)) DrawRagdollAsset(key);
        if (ProjectAssets.IsAvatar(key)) DrawAvatarAsset(key);
        DrawStoryAsset(key);
        if (_importDraft is not { } settings) return;
        if (ProjectAssets.IsModel(key)) DrawModelAsset(key);
        else EditorWidgets.Section(EditorIcon.Settings, "Import settings");
        if (ProjectAssets.IsRasterImage(key))
        {
            var choice = settings.Srgb switch { null => 0, true => 1, false => 2 };
            ImGui.BeginDisabled(settings.NormalMap);
            if (EditorWidgets.Combo("Color space", ref choice, ["Automatic", "sRGB", "Linear"]))
                _importDraft = _importDraft! with { Srgb = choice switch { 0 => null, 1 => true, _ => false } };
            ImGui.EndDisabled();
            if (settings.NormalMap && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("A normal map is always linear.");
            var lossless = settings.Lossless;
            if (EditorWidgets.CheckProperty("Store RGBA8", ref lossless)) _importDraft = _importDraft! with { Lossless = lossless };
            var normal = settings.NormalMap;
            if (EditorWidgets.CheckProperty("Normal map", ref normal)) _importDraft = _importDraft! with { NormalMap = normal };
        }
        if (ProjectAssets.IsImage(key))
        {
            var filter = settings.Filter;
            if (EnumCombo("Filter", ref filter)) _importDraft = _importDraft! with { Filter = filter };
            ImGui.SetItemTooltip("Point shows hard-edged texels, for pixel art.");
            var wrap = settings.Wrap;
            if (EnumCombo("Wrap", ref wrap)) _importDraft = _importDraft! with { Wrap = wrap };
            var mipmaps = settings.Mipmaps;
            if (EditorWidgets.CheckProperty("Mipmaps", ref mipmaps)) _importDraft = _importDraft! with { Mipmaps = mipmaps };
        }
        if (ProjectAssets.IsImage(key)) DrawTextureStreaming(_importDraft!);
        if (ProjectAssets.IsRasterImage(key)) DrawSpriteImport(key);
        if (ProjectAssets.IsImage(key) || ProjectAssets.IsModel(key))
        {
            int[] sizes = [-1, 0, 64, 128, 256, 512, 1024, 2048, 4096];
            string Label(int size) => size switch { -1 => "Automatic", 0 => "Full size", _ => $"{size} px" };
            var current = settings.WebMaxSize ?? -1;
            if (EditorWidgets.BeginCombo("Web size", Label(current)))
            {
                foreach (var size in sizes)
                    if (EditorWidgets.SelectionRow(Label(size), size == current))
                        _importDraft = _importDraft! with { WebMaxSize = size < 0 ? null : size };
                ImGui.EndCombo();
            }
            ImGui.SetItemTooltip("Longest side in a web export. Automatic keeps 512 px of colour, 256 px of data and all of a point-filtered image.");
        }
        if (ProjectAssets.IsModel(key) || ProjectAssets.IsImage(key))
            DrawSaveDraft("Save import settings", key, _import, changed => ProjectAssets.ValidateImportSettings(key, changed), () => _assets.ImportSettings(key), changed =>
            {
                // Only what is edited here: a clip's events and the source can have changed since the draft was read.
                var file = _assets.ImportSettings(key);
                _assets.SetImportSettings(key, changed with { Events = file.Events, Source = file.Source });
            }, () => $"Saved import settings for {key}");
        ImGui.SetNextItemWidth(-1);
        EditorWidgets.InputTextWithHint("##source", "Original source file", ref _reimportSource, 1024);
        ImGui.BeginDisabled(string.IsNullOrWhiteSpace(_reimportSource));
        if (EditorWidgets.Action("Reimport")) Try(() =>
        {
            using (_project.Lock()) _assets.Reimport(key, _reimportSource.Trim().Trim('"'));
            _import.Open(_assets.ImportSettings(key));
            RefreshAssetResources();
            Report($"Reimported {key}");
        });
        ImGui.EndDisabled();
    }

    private void DrawScriptInspector(string file)
    {
        var path = Path.Combine(_project.PathOnDisk, file);
        EditorWidgets.Section(EditorIcon.FileCode, Path.GetFileName(file));
        EditorWidgets.EmptyState(ParentFolder(file));
        var type = ScriptSources.BehaviourType(file, _scriptTypes);
        EditorWidgets.EmptyState(type is not null ? $"Behaviour {type}"
            : _scriptJob is not null ? "Compiling C#…"
            : $"No compiled behaviour named {Path.GetFileNameWithoutExtension(file)}. Compile, or name the class like the file.");
        var wide = ImGui.GetContentRegionAvail().X >= 300 * Scale;
        if (EditorWidgets.Action("Open in IDE")) Try(() => ProjectIde.Open(_project, path));
        if (wide) ImGui.SameLine();
        ImGui.BeginDisabled(type is null || _selection.Ids.Count == 0);
        if (EditorWidgets.Action("Attach to selection")) AttachScript(file, SelectedNodes());
        ImGui.EndDisabled();
        if (_selection.Ids.Count == 0 && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            EditorWidgets.SetTooltip("Select objects to attach this behaviour.");
        if (wide) ImGui.SameLine();
        ImGui.BeginDisabled(_scriptJob is not null);
        if (EditorWidgets.Action("Compile")) StartScriptCompile(force: true);
        ImGui.EndDisabled();
    }

    private void RefreshAssetResources()
    {
        _importSheet = null;
        if (_play is not null)
        {
            // The game keeps what it loaded; the edited scene follows when Play stops.
            _refreshAssets = true;
            return;
        }
        // The scene is about to be replaced by a copy, and what the pointer holds belongs to this one.
        CommitTransformDrag();
        CancelDropPreview();
        _boundAssets = AssetState();
        var clean = !_dirty;
        Mutate("Refresh linked assets", RebindAssets);
        if (clean) _history.MarkSaved(_editScene);
        FollowSelectedAsset();
    }

    /// <summary>Whether the pointer holds something of the scene, which a new copy of the scene would take out of its hand.</summary>
    private bool HoldsScene => _transformDrag is not null || _dropPreview is not null || ImGui.IsAnyMouseDown();

    private bool _checkAssets;
    private Task<Problem[]>? _assetImport;
    /// <summary>The files of Assets/ when the scene last read them.</summary>
    private string? _boundAssets;

    private string AssetState() => ProjectScan.State(_project.Assets);

    /// <summary>
    /// Imports in the background what changed under Assets/, then shows it in the scene. A change that arrives meanwhile, or while
    /// the pointer drags something, waits its turn.
    /// </summary>
    private void UpdateAssetImport()
    {
        if (_drop is not null || HoldsScene) return;
        if (_assetImport is { IsCompleted: true } finished)
        {
            _assetImport = null;
            Try(() =>
            {
                _problems.Replace(ProblemOrigin.Import, finished.GetAwaiter().GetResult());
                _scanProject = true;
                _files.Retry();
                // A save of the editor has shown its file already.
                if (AssetState() != _boundAssets) RefreshAssetResources();
            });
        }
        if (_assetImport is not null || !_checkAssets && _assetWatcher?.TakeReady() != true) return;
        _checkAssets = false;
        _assetImport = Task.Run(() => ProjectScan.Import(_assets, _shutdown.Token), _shutdown.Token);
    }

    private void RebindAssets()
    {
        TilePalette.Invalidate();
        TilesetImage.Invalidate();
        ClipImage.Invalidate();
        RigImage.Invalidate();
        Try(RefreshSlicer);
        _layerPreviews.Clear();
        (_modelReading, _modelVariants) = (null, null);
        _variantNames.Clear();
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
        ResetAnimationPreviews();
        var previous = _graphics;
        ClearOverlays();
        _graphicsOwner.Current = replacement;
        _editScene = Scene = snapshot;
        PruneSelection();
        DropHandles();
        _colliderMeshes.Clear();
        _transformDrag = null;
        Device.WaitIdle();
        previous.Dispose();
        RefreshOverlays();
    }
}
