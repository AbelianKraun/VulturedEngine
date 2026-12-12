using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private EditorPalette Palette => EditorPalette.For(_preferences.Theme);
    private Vector4 Accent => EditorPalette.Color(Palette.Accent);
    private static Vector4 Muted => EditorPalette.Muted;
    private static Vector4 Error => EditorPalette.Red;
    private const ImGuiWindowFlags Panel = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoMove |
        ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoDocking;

    private string[] _scenes = [];
    private string[] _models = [];
    private string[] _images = [];
    private string[] _audioClips = [];
    private string _newScene = "";
    private string _behaviourSearch = "";
    /// <summary>The behaviour types whose accordion is folded; like a component's, the state belongs to the type.</summary>
    private readonly HashSet<string> _foldedBehaviours = [];
    private string _buildPath = "";
    private string _buildName = "";
    private string _buildCompany = "";
    private string _buildBundleId = "";
    private string _buildCopyright = "";
    private string _buildDescription = "";
    private string _buildSplash = "";
    private string _buildVersion = "";
    private string _buildIcon = "";
    private string _buildConfiguration = "Release";
    private string _buildTextureQuality = nameof(Bc7Quality.Balanced);
    private string _buildRuntime = "";
    private string _buildStartup = "";
    private readonly HashSet<string> _buildScenes = new(StringComparer.Ordinal);
    private BuildWarning[]? _webWarnings;
    private BuildReport? _lastBuildReport;
    private bool _showBuildReport;
    private string _nodeName = "";
    private string _hierarchySearch = "";
    private string? _reloadTarget;
    private Guid? _inspected;
    private string? _activeField;
    private Guid? _draggedNode;
    private Guid[]? _pendingDelete;
    private bool _allowClose;
    private bool _confirmClose;

    private float BarHeight => 46 * Scale + ImGui.GetFrameHeight();
    private float StatusHeight => 32 * Scale;
    private float Scale => ImGui.GetIO().FontGlobalScale;

    private void RefreshLists()
    {
        _scenes = _project.ListScenes();
        _models = _assets.ListModels();
        _images = _assets.ListImages();
        _audioClips = _assets.ListAudio();
        RefreshAssetBrowser();
    }

    private EditorTheme? _styledTheme;
    private float _styledScale;

    private void StyleEditor()
    {
        if (_styledTheme == _preferences.Theme && _styledScale == Scale) return;
        EditorStyle.Apply(Palette);
        _styledTheme = _preferences.Theme;
        _styledScale = Scale;
    }

    private void DrawToolbar()
    {
        var width = ImGui.GetIO().DisplaySize.X;
        ImGui.SetNextWindowPos(Vector2.Zero);
        ImGui.SetNextWindowSize(new(width, BarHeight));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, EditorPalette.Color(Palette.Chrome));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12, 8) * Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0);
        ImGui.Begin("##toolbar", Panel | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.MenuBar);
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor();
        DrawFileMenu();
        // The buttons sit on one row, centred in the bar under the menu.
        var row = ImGui.GetFrameHeight();
        ImGui.SetCursorPosY(row + (BarHeight - 2 * row) / 2);

        var canEdit = Editing && _transformDrag is null;
        if (EditorWidgets.IconButton(EditorIcon.Save, "Save scene", canEdit)) Try(Save);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.RotateCw, "Reload scene", canEdit)) OpenScene(_sceneName);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Undo2, "Undo", canEdit && _history.CanUndo)) Try(() => Undo(redo: false));
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Redo2, "Redo", canEdit && _history.CanRedo)) Try(() => Undo(redo: true));

        if (width >= 820 * Scale)
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            var title = _project.Settings.Name + " / " + _sceneName + (_dirty ? " *" : "");
            ImGui.PushFont(EditorFonts.Semibold);
            var maxTitleWidth = width / 2 - 118 * Scale - ImGui.GetCursorPosX();
            ImGui.TextUnformatted(EditorWidgets.FitLabel(DisplayName(title), maxTitleWidth));
            ImGui.PopFont();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(title);
        }

        ImGui.SameLine(MathF.Max(0, width / 2 - 74 * Scale));
        var clock = _playClock;
        if (clock is not null)
        {
            if (EditorWidgets.Toolbar(EditorIcon.Square, "Stop", EditorTone.Danger)) StopPlay();
        }
        else if (EditorWidgets.Toolbar(EditorIcon.Play, "Play", EditorTone.Primary, canEdit)) Try(StartPlay);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled | ImGuiHoveredFlags.DelayShort))
            EditorWidgets.SetTooltip($"{(clock is null ? "Play" : "Stop")} ({ShortcutLabel(EditorCommand.PlayStop)})\n"
                + $"While playing, {ShortcutLabel(EditorCommand.ReleaseCursor)} releases the cursor without stopping.");
        ImGui.SameLine();
        if (EditorWidgets.IconButton(clock?.Paused == true ? EditorIcon.Play : EditorIcon.Pause,
            clock?.Paused == true ? "Resume" : "Pause", clock is not null)) clock?.TogglePause();
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.SkipForward, "Step", clock?.Paused == true)) clock?.Step();
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Maximize, $"Fullscreen ({ShortcutLabel(EditorCommand.GameFullscreen)})", clock is not null))
            _gameFullscreen.Toggle(_play is not null);

        ImGui.SameLine(MathF.Max(0, width - 190 * Scale));
        if (EditorWidgets.Toolbar(EditorIcon.Package, "Build settings", enabled: canEdit))
        {
            LoadBuildSettings();
            ImGui.OpenPopup("Build settings");
        }
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Settings, "Preferences")) _preferencesOpen = !_preferencesOpen;
        DrawBuildPopup();
        DrawBuildReport();
        ImGui.End();
    }

    private static readonly (EditorCommand Command, TransformTool Tool)[] ToolCommands =
    [
        (EditorCommand.ViewTool, TransformTool.View), (EditorCommand.MoveTool, TransformTool.Move),
        (EditorCommand.RotateTool, TransformTool.Rotate), (EditorCommand.ScaleTool, TransformTool.Scale),
        (EditorCommand.RectTool, TransformTool.Rect), (EditorCommand.TransformTool, TransformTool.Transform),
    ];

    private void SelectTool(TransformTool tool)
    {
        _transformTool = tool;
        _showColliderHandles = false;
    }

    private void HandleShortcuts()
    {
        // Checked first and without the usual guards: whatever a playing game does, this key gets the cursor back.
        if (_captureShortcut is null && _playInput?.ReleaseOnHotkey(_preferences.Shortcut(EditorCommand.ReleaseCursor)) == true)
        {
            ImGui.SetWindowFocus(null);
            Report("Cursor released. Click App to give it back to the game.");
        }
        _gameFullscreen.Sync(_play is not null);
        if (ShortcutPressed(EditorCommand.GameFullscreen)) _gameFullscreen.Toggle(_play is not null);
        if (_transformDrag is not null || _navigation != NavigationDrag.None || ImGui.IsMouseDown(ImGuiMouseButton.Right)) return;
        if (ShortcutPressed(EditorCommand.PlayStop))
        {
            if (_play is not null) StopPlay();
            else if (Editing) Try(StartPlay);
        }
        if (_playClock is { } clock)
        {
            if (ShortcutPressed(EditorCommand.PauseResume)) clock.TogglePause();
            if (ShortcutPressed(EditorCommand.Step)) clock.Step();
        }
        if (ShortcutPressed(EditorCommand.Grid)) _grid = !_grid;
        if (ShortcutPressed(EditorCommand.Focus))
        {
            _followed = null;
            FrameNodes(SelectedInView());
        }
        if (ShortcutPressed(EditorCommand.FollowSelection)) StartFollowing();
        foreach (var (command, tool) in ToolCommands)
            if (ShortcutPressed(command)) SelectTool(tool);
        if (ShortcutPressed(EditorCommand.TogglePivot))
            _pivotMode = _pivotMode == PivotMode.Pivot ? PivotMode.Center : PivotMode.Pivot;
        if (ShortcutPressed(EditorCommand.ToggleSpace)) _localAxes = !_localAxes;
        if (!Editing) return;
        if (ShortcutPressed(EditorCommand.NewEmpty)) CreateEmptyNode();
        if (ShortcutPressed(EditorCommand.ToggleActive)) ToggleSelectionActive();
        if (ShortcutPressed(EditorCommand.AlignWithView)) AlignWithView();
        if (ShortcutPressed(EditorCommand.MoveToView)) MoveToView();
        if (ShortcutPressed(EditorCommand.SnapToGrid)) SnapSelectionToGrid();
        if (ShortcutPressed(EditorCommand.Save)) Try(Save);
        if (ShortcutPressed(EditorCommand.Undo)) Try(() => Undo(redo: false));
        if (ShortcutPressed(EditorCommand.Redo)) Try(() => Undo(redo: true));
        if (ShortcutPressed(EditorCommand.Duplicate)) DuplicateSelection();
        if (ShortcutPressed(EditorCommand.Copy)) CopySelection();
        if (ShortcutPressed(EditorCommand.Paste)) Paste();
        if (ShortcutPressed(EditorCommand.Rename) && _selection.Active is { } id) BeginRename(id);
        if (ShortcutPressed(EditorCommand.Delete)) RequestGroupDelete();
        if (ShortcutPressed(EditorCommand.SelectAll)) SelectAll();
        if (ShortcutPressed(EditorCommand.Parent)) ParentSelectionToActive();
    }

    private void DrawHierarchy()
    {
        _hierarchyFocused = false;
        if (!_hierarchyOpen) return;
        if (!EditorWidgets.BeginPanel(EditorDock.Hierarchy, ref _hierarchyOpen))
        {
            EditorWidgets.EndPanel();
            return;
        }
        _hierarchyFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        ImGui.BeginDisabled(!Editing || _transformDrag is not null);
        if (EditorWidgets.Toolbar(EditorIcon.Plus, "Add object")) ImGui.OpenPopup("Add object");
        if (EditorWidgets.BeginPopup("Add object"))
        {
            foreach (var primitive in SceneEditing.Primitives) AddObjectItem(primitive, primitive);
            ImGui.Separator();
            if (ImGui.BeginMenu("Light"))
            {
                foreach (var light in SceneEditing.Entities.Where(entity => entity.EndsWith(" light", StringComparison.Ordinal)))
                    AddObjectItem(light, EditorWidgets.Label(LightIcon(light), light[..^" light".Length]));
                ImGui.EndMenu();
            }
            AddObjectItem("Camera", EditorWidgets.Label(EditorIcon.Camera, "Camera"));
            ImGui.EndPopup();
        }
        ImGui.SetNextItemWidth(-1);
        EditorWidgets.Search("##hierarchySearch", "Search nodes", ref _hierarchySearch, 128);
        var height = ImGui.GetContentRegionAvail().Y;
        ImGui.BeginChild("##tree", new Vector2(0, MathF.Max(100 * Scale, height * 0.42f)));
        var filter = HierarchyFilter.Create(_editScene.Root, _hierarchySearch);
        var showNodes = filter is null || filter.Shown.Count > 0;
        if (showNodes) DrawNode(_editScene.Root, filter);
        if (!showNodes) EditorWidgets.EmptyState("No matches.");
        ImGui.EndChild();
        if (_draggedNode is not null && ImGui.IsMouseReleased(ImGuiMouseButton.Left)) _draggedNode = null;
        ImGui.Separator();

        if (ImGui.BeginTabBar("##workspace"))
        {
            if (EditorWidgets.Tab("Scenes"))
            {
                DrawOpenScenes();
                ImGui.Spacing();
                ImGui.SetNextItemWidth(-1);
                if (EditorWidgets.InputTextWithHint("##newScene", "New scene name", ref _newScene, 64, ImGuiInputTextFlags.EnterReturnsTrue))
                    CreateScene();
                if (EditorWidgets.Action("Create scene")) CreateScene();
                if (EditorWidgets.Action("Set current as startup"))
                    Try(() => { _project.SetStartup(_sceneName); Report($"{_sceneName} is the startup scene"); });
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        ImGui.EndDisabled();
        EditorWidgets.EndPanel();
    }

    private void AddObjectItem(string kind, string label)
    {
        if (!ImGui.MenuItem(label)) return;
        Try(() => Mutate($"Add {kind.ToLowerInvariant()}", () =>
        {
            var node = SceneEditing.Add(_editScene, _selection.Active, kind, null);
            _graphics.Bind(_editScene);
            _selection.Replace(node.Id);
        }));
    }

    private static EditorIcon LightIcon(string kind) => kind switch
    {
        "Directional light" => EditorIcon.Sun,
        "Spot light" => EditorIcon.Spotlight,
        "Area light" => EditorIcon.RectangleHorizontal,
        _ => EditorIcon.Lightbulb,
    };

    private static EditorIcon NodeIcon(Node node) => node.Components switch
    {
        _ when node.Prefab is not null => EditorIcon.Package,
        { Camera: not null } => EditorIcon.Camera,
        { DirectionalLight: not null } => EditorIcon.Sun,
        { PointLight: not null } => EditorIcon.Lightbulb,
        { SpotLight: not null } => EditorIcon.Spotlight,
        { AreaLight: not null } => EditorIcon.RectangleHorizontal,
        { Projector: not null } => EditorIcon.Projector,
        { Decal: not null } => EditorIcon.Sticker,
        { Audio: not null } => EditorIcon.Volume2,
        { Particles: not null } => EditorIcon.Sparkles,
        { Flame: not null } => EditorIcon.Flame,
        { ElectricArc: not null } => EditorIcon.Zap,
        { Fluid: not null } => EditorIcon.GlassWater,
        { Path: not null } or { Follower: not null } => EditorIcon.Spline,
        { Widget: not null } => EditorIcon.PanelsTopLeft,
        { WorldText: not null } => EditorIcon.Type,
        { Animator: not null } => EditorIcon.Box,
        _ when node.Components?.MeshRenderer is not null => EditorIcon.Box,
        _ => EditorIcon.CircleDashed,
    };

    private unsafe void DrawNode(Node node, HierarchyFilter? filter)
    {
        var children = node.Children.Where(child => !child.Transient && (filter?.Shown.Contains(child.Id) ?? true)).ToArray();
        var renaming = _renaming == node.Id;
        var flags = ImGuiTreeNodeFlags.OpenOnArrow
            | (renaming ? ImGuiTreeNodeFlags.None : ImGuiTreeNodeFlags.SpanAvailWidth)
            | (_selection.Ids.Contains(node.Id) ? ImGuiTreeNodeFlags.Selected : ImGuiTreeNodeFlags.None)
            | (children.Length == 0 ? ImGuiTreeNodeFlags.Leaf : ImGuiTreeNodeFlags.None);
        if (node.Parent is null) flags |= ImGuiTreeNodeFlags.DefaultOpen;
        if (filter is not null && children.Length > 0) ImGui.SetNextItemOpen(true);
        var ancestorOfMatch = filter is not null && !filter.Matches.Contains(node.Id);
        if (ancestorOfMatch) ImGui.PushStyleColor(ImGuiCol.Text, Muted);
        var expanded = EditorWidgets.TreeRow(NodeIcon(node), renaming ? $"##{node.Id}" : $"{DisplayName(node.Name)}##{node.Id}", flags);
        if (ancestorOfMatch) ImGui.PopStyleColor();
        if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
            _selection.Apply([node.Id], MouseSelectionMode());
        // Double-click frames the node in the Scene View, as in Unity; F2 renames.
        if (MouseSelectionMode() == SelectionMode.Replace && node.Parent is not null && ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            _followed = null;
            FrameNodes([node]);
        }
        DrawNodeMenu(node);
        if (node.Parent is not null && ImGui.BeginDragDropSource())
        {
            _draggedNode = node.Id;
            ImGui.SetDragDropPayload("VULTURED_NODE", IntPtr.Zero, 0);
            ImGui.TextUnformatted(node.Name);
            ImGui.EndDragDropSource();
        }
        if (_draggedNode is { } moving && ImGui.BeginDragDropTarget())
        {
            var payload = ImGui.AcceptDragDropPayload("VULTURED_NODE");
            if (payload.NativePtr != null && payload.IsDelivery() && moving != node.Id)
                Try(() => Mutate($"Reparent {SceneEditing.Find(_editScene, moving).Name}", () => SceneEditing.Reparent(_editScene, moving, node.Id)));
            ImGui.EndDragDropTarget();
        }
        AcceptScriptDrop(node);
        AcceptHierarchyAssetDrop(node);
        if (renaming)
        {
            ImGui.SameLine();
            DrawRenameField(node);
        }
        if (!expanded) return;
        foreach (var child in children) DrawNode(child, filter);
        ImGui.TreePop();
    }

    private void DrawInspector()
    {
        if (!_inspectorOpen) { _inspectorDockId = 0; return; }
        var visible = EditorWidgets.BeginPanel(EditorDock.Inspector, ref _inspectorOpen);
        _inspectorDockId = ImGui.GetWindowDockID();
        if (!visible)
        {
            EditorWidgets.EndPanel();
            return;
        }
        ImGui.BeginDisabled(!Editing || _transformDrag is not null);
        if (ImGui.BeginTabBar("##inspectorTabs"))
        {
            if (EditorWidgets.Tab("Object"))
            {
                DrawObjectInspector();
                ImGui.EndTabItem();
            }
            if (EditorWidgets.Tab("Scene"))
            {
                DrawSceneInspector();
                ImGui.EndTabItem();
            }
            if (EditorWidgets.Tab("Project"))
            {
                DrawProjectInspector();
                ImGui.EndTabItem();
            }
            if (EditorWidgets.Tab("Asset"))
            {
                DrawAssetInspector();
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        ImGui.EndDisabled();
        EditorWidgets.EndPanel();
    }

    private void DrawObjectInspector()
    {
        if (_selection.Ids.Count > 1)
        {
            ImGui.PushID("group");
            DrawGroupInspector();
            ImGui.PopID();
            return;
        }
        if (_selection.Active is { } id)
        {
            var node = SceneEditing.Find(_editScene, id);
            if (_inspected != id)
            {
                _inspected = id;
                _nodeName = node.Name;
            }
            ImGui.SetNextItemWidth(-1);
            if (EditorWidgets.InputText("##nodeName", ref _nodeName, 121, ImGuiInputTextFlags.EnterReturnsTrue))
                Try(() => MutateNode($"Rename {node.Name}", node, () => SceneEditing.Update(_editScene, id, name: _nodeName)));
            var visible = node.Visible;
            if (EditorWidgets.CheckProperty("Visible", ref visible))
                Try(() => MutateNode($"Change visibility of {node.Name}", node, () => SceneEditing.Update(_editScene, id, visible: visible)));
            EditorWidgets.Section(EditorIcon.Move, "Transform");
            var position = node.Transform.Position;
            var scale = node.Transform.Scale;
            var rotation = node.Transform.Rotation;
            DragEdit("position", EditorWidgets.DragFloat3("Position", ref position, 0.025f),
                () => SceneEditing.Update(_editScene, id, position: SceneEditing.Components(position)), [node], $"Move {node.Name}");
            DragEdit("rotation", EditorWidgets.RotationField("Rotation (°)", ref rotation),
                () => SceneEditing.Update(_editScene, id, rotation: [rotation.X, rotation.Y, rotation.Z, rotation.W]), [node], $"Rotate {node.Name}");
            DragEdit("scale", EditorWidgets.DragFloat3("Scale", ref scale, 0.025f),
                () => SceneEditing.Update(_editScene, id, scale: SceneEditing.Components(scale)), [node], $"Scale {node.Name}");
            ImGui.Spacing();
            DrawAssetLinks(node);
            DrawNodeLabels(node);
            if (node.Components?.Widget is not null && EditorWidgets.Action("GUI layout")) _guiLayoutOpen = true;
            DrawComponents(node);
            DrawBakeComponents(node);
            if (node.MeshRenderer?.Material is CustomMaterial custom) DrawCustomMaterial(custom);
            DrawTexturePaintControls(node);
            DrawBehaviours(node);
            if (node.Parent is not null)
            {
                ImGui.Spacing();
                if (EditorWidgets.Toolbar(EditorIcon.Trash2, "Delete node", EditorTone.Danger)) _pendingDelete = [id];
            }
        }
        else EditorWidgets.EmptyState("Select a node in the hierarchy or the Scene View. Scene and environment settings are in the Scene tab.");
    }

    /// <summary>
    /// The node's C# behaviours, each an accordion like a component, and one searchable picker of the compiled types, like
    /// Add component.
    /// </summary>
    private void DrawBehaviours(Node node)
    {
        EditorWidgets.Section(EditorIcon.FileCode, "C# behaviours");
        foreach (var type in node.Behaviours.ToArray())
        {
            ImGui.PushID(type);
            DrawBehaviour(node, type);
            ImGui.PopID();
        }
        if (EditorWidgets.Toolbar(EditorIcon.Plus, "Add behaviour"))
        {
            _behaviourSearch = "";
            ImGui.OpenPopup("Behaviours");
        }
        AcceptScriptDrop(node);
        ImGui.SetNextWindowSizeConstraints(new Vector2(250, 0) * Scale, new Vector2(340, 360) * Scale);
        if (!EditorWidgets.BeginPopup("Behaviours")) return;
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        EditorWidgets.Search("##behaviourSearch", "Search behaviours", ref _behaviourSearch, 64);
        var query = _behaviourSearch.Trim();
        var matches = _scriptTypes.Where(type => query.Length == 0 || type.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var type in matches)
        {
            var attached = node.Behaviours.Contains(type);
            if (ImGui.MenuItem(type, "", false, !attached))
                Try(() => MutateNode($"Attach {type} to {node.Name}", node, () => SceneEditing.Bind(_editScene, node.Id, type, true)));
            if (attached && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip("Already on this node.");
        }
        if (_scriptTypes.Length == 0)
            EditorWidgets.EmptyState(_scriptJob is null ? "No compiled behaviours. Create one in Assets with New → C# behaviour." : "Compiling C#…");
        else if (matches.Length == 0) ImGui.TextColored(EditorPalette.Muted, "No behaviours match.");
        ImGui.Separator();
        ImGui.BeginDisabled(_scriptJob is not null);
        if (EditorWidgets.Action("Compile")) StartScriptCompile();
        ImGui.EndDisabled();
        ImGui.EndPopup();
    }

    /// <summary>
    /// The accordion of one behaviour: its class name, the "⋯" menu with Edit script and Remove behaviour, and the type
    /// and script file while it is open. A double-click on the header opens the script, as in Assets.
    /// </summary>
    private void DrawBehaviour(Node node, string type)
    {
        var file = ScriptSources.SourceFile(type, _scriptFiles);
        var name = type[(type.LastIndexOf('.') + 1)..];
        var open = !_foldedBehaviours.Contains(type);
        EditorWidgets.Accordion(EditorIcon.FileCode, name, ref open, "Behaviour actions", out var actions, out var doubleClicked);
        if (open) _foldedBehaviours.Remove(type);
        else _foldedBehaviours.Add(type);
        if (doubleClicked) EditBehaviourScript(type);
        if (actions) ImGui.OpenPopup("Behaviour actions");
        if (EditorWidgets.BeginPopup("Behaviour actions"))
        {
            if (ImGui.MenuItem("Edit script", "", false, file is not null)) EditBehaviourScript(type);
            if (file is null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                EditorWidgets.SetTooltip($"No script under Assets is named {name}.cs.");
            if (ImGui.MenuItem("Remove behaviour"))
                Try(() => MutateNode($"Remove {type} from {node.Name}", node, () => SceneEditing.Bind(_editScene, node.Id, type, false)));
            ImGui.EndPopup();
        }
        if (!open) return;
        ImGui.Spacing();
        EditorWidgets.PropertyValue("Type");
        ImGui.TextUnformatted(type);
        EditorWidgets.PropertyValue("Script");
        if (file is null) ImGui.TextColored(EditorPalette.Muted, "Not found under Assets");
        else ImGui.TextUnformatted(file);
        ImGui.Spacing();
    }

    /// <summary>Opens the script that defines the behaviour <paramref name="type"/> in the IDE, the way a double-click in Assets does.</summary>
    private void EditBehaviourScript(string type) => Try(() =>
    {
        var file = ScriptSources.SourceFile(type, _scriptFiles)
            ?? throw new FileNotFoundException($"No script under Assets defines {type}. Name the file like the class.");
        Report($"Opening {file} in the IDE");
        ProjectIde.Open(_project, Path.Combine(_project.PathOnDisk, file));
    });

    /// <summary>Makes the last item a drop target for a C# behaviour file dragged from the asset browser.</summary>
    private unsafe void AcceptScriptDrop(Node node)
    {
        if (_draggedScript is not { } file || !ImGui.BeginDragDropTarget()) return;
        var payload = ImGui.AcceptDragDropPayload(ScriptPayload);
        if (payload.NativePtr != null && payload.IsDelivery()) AttachScript(file, [node]);
        ImGui.EndDragDropTarget();
    }

    private void DragEdit(string field, bool changed, Action change, IReadOnlyList<Node>? nodes = null, string? name = null)
    {
        if (ImGui.IsItemActivated()) _activeField = null;
        if (changed)
        {
            Try(() => Mutate(name ?? $"Change {char.ToLowerInvariant(field[0])}{field[1..]}", change,
                _activeField == field, nodes, settingsOnly: nodes is null));
            _activeField = field;
        }
        if (ImGui.IsItemDeactivated() && _activeField == field) _activeField = null;
    }

    private void DrawStatus()
    {
        var size = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(new(0, size.Y - StatusHeight));
        ImGui.SetNextWindowSize(new(size.X, StatusHeight));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, EditorPalette.Color(Palette.Chrome));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(12 * Scale, (StatusHeight - ImGui.GetFrameHeight()) / 2));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0);
        ImGui.Begin("##status", Panel | ImGuiWindowFlags.NoScrollbar);
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor();
        var counts = _console.Counts;
        if (EditorWidgets.IconButton(EditorIcon.Terminal, "Console")) _consoleOpen = !_consoleOpen;
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(counts.Errors > 0 ? Error : Muted, EditorWidgets.Label(EditorIcon.CircleX, counts.Errors.ToString()));
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(counts.Warnings > 0 ? Warning : Muted, EditorWidgets.Label(EditorIcon.TriangleAlert, counts.Warnings.ToString()));
        ImGui.SameLine(140 * Scale);
        var line = _playInput?.Captured == true ? $"{ShortcutLabel(EditorCommand.ReleaseCursor)} releases the cursor"
            : _status.Split('\n')[0].TrimEnd('\r');
        var state = _playClock is null ? line : (_playClock.Paused ? "Paused" : "Playing") + "  ·  " + line;
        var branch = _gitStatus is { } git ? EditorWidgets.Label(EditorIcon.GitBranch, DisplayName(git.Branch)) : "";
        var branchWidth = MathF.Min(size.X * .26f, ImGui.CalcTextSize(branch).X);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(_statusError ? Error : EditorPalette.Green, EditorWidgets.FitLabel(state, size.X - branchWidth - 180 * Scale));
        if (ImGui.IsItemClicked()) _consoleOpen = true;
        if (ImGui.IsItemHovered() && _status.Length > line.Length)
        {
            EditorWidgets.BeginTooltip();
            ImGui.PushTextWrapPos(640 * Scale);
            ImGui.TextUnformatted(_status);
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
        if (branch.Length > 0)
        {
            ImGui.SameLine(size.X - branchWidth - 16 * Scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Muted, EditorWidgets.FitLabel(branch, branchWidth));
        }
        ImGui.End();
    }

    private void LoadBuildSettings()
    {
        _webWarnings = null;
        _scenes = _project.ListScenes();
        var settings = _project.Settings;
        var build = settings.Build ?? new();
        _buildName = build.Name ?? settings.Name;
        _buildCompany = build.Company ?? "";
        _buildBundleId = build.BundleId ?? "";
        _buildCopyright = build.Copyright ?? "";
        _buildDescription = build.Description ?? "";
        _buildSplash = build.Splash ?? "";
        _buildVersion = settings.Build?.Version ?? settings.ReleaseVersion;
        _buildIcon = build.Icon ?? "";
        _buildConfiguration = build.Configuration;
        _buildTextureQuality = build.TextureQuality.ToString();
        _buildRuntime = build.Runtime ?? PlayerPublish.DefaultRid;
        _buildScenes.Clear();
        _buildScenes.UnionWith((build.Scenes ?? [settings.StartupScene]).Where(_scenes.Contains));
        _buildStartup = _buildScenes.Contains(build.Scenes?.FirstOrDefault() ?? "") ? build.Scenes![0] : settings.StartupScene;
    }

    private void DrawBuildPopup()
    {
        if (!ImGui.IsPopupOpen("Build settings")) return;
        ImGui.SetNextWindowSizeConstraints(new Vector2(490 * Scale, 0),
            new Vector2(float.MaxValue, MathF.Max(120 * Scale, ImGui.GetIO().DisplaySize.Y - 36 * Scale)));
        if (!EditorWidgets.BeginPopupModal("Build settings", ImGuiWindowFlags.AlwaysAutoResize)) return;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, EditorStyle.Padding(EditorDensity.Form, ImGui.GetFontSize()));
        EditorWidgets.TextProperty("Product name", ref _buildName, 256, width: 156);
        EditorWidgets.TextProperty("Company", ref _buildCompany, 256, width: 156);
        EditorWidgets.TextProperty("Version", ref _buildVersion, 64, width: 156);
        EditorWidgets.TextProperty("Bundle identifier", ref _buildBundleId, 256, width: 156);
        EditorWidgets.TextProperty("Copyright", ref _buildCopyright, 256, width: 156);
        EditorWidgets.TextProperty("Description", ref _buildDescription, 256, width: 156);
        EditorWidgets.PropertyValue("Configuration", 156);
        Choice("##Configuration", ref _buildConfiguration, ["Debug", "Release"]);
        EditorWidgets.PropertyValue("Target platform", 156);
        Choice("##Target platform", ref _buildRuntime, PlayerPublish.Rids, value => value == PlayerPublish.WebRid ? "Web" : value);
        if (_buildRuntime == PlayerPublish.WebRid)
            ImGui.TextUnformatted("WebGPU with RGBA8 textures and additive scenes");
        else
        {
            EditorWidgets.TextProperty("Application icon (Assets/)", ref _buildIcon, 512, width: 156);
            EditorWidgets.TextProperty("Startup splash (Assets/)", ref _buildSplash, 512, width: 156);
            EditorWidgets.PropertyValue("BC7 quality", 156);
            Choice("##BC7 quality", ref _buildTextureQuality, Enum.GetNames<Bc7Quality>());
        }
        EditorWidgets.Section(EditorIcon.Layers, "Included scenes");
        if (ImGui.BeginListBox("##buildScenes", new(430 * Scale, 112 * Scale)))
        {
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6, 2) * Scale);
            foreach (var scene in _scenes)
            {
                var included = _buildScenes.Contains(scene);
                if (!EditorWidgets.Toggle(scene, ref included)) continue;
                _webWarnings = null;
                if (included)
                {
                    _buildScenes.Add(scene);
                    if (_buildScenes.Count == 1) _buildStartup = scene;
                }
                else
                {
                    _buildScenes.Remove(scene);
                    if (_buildStartup == scene) _buildStartup = _scenes.FirstOrDefault(_buildScenes.Contains) ?? "";
                }
            }
            ImGui.PopStyleVar();
            ImGui.EndListBox();
        }
        EditorWidgets.PropertyValue("Startup scene", 156);
        Choice("##Startup scene", ref _buildStartup, _scenes.Where(_buildScenes.Contains));
        ImGui.SetNextItemWidth(430 * Scale);
        EditorWidgets.InputTextWithHint("##buildPath", "New directory (relative to project or absolute)", ref _buildPath, 1024);
        var canSave = _buildScenes.Contains(_buildStartup) && !string.IsNullOrWhiteSpace(_buildName);
        if (_buildRuntime == PlayerPublish.WebRid)
        {
            if (EditorWidgets.Dialog("Check saved scenes", enabled: canSave))
                Try(() => _webWarnings = BuildReport.Preflight(_project, BuildOptions().Scenes));
            if (_webWarnings is not null)
            {
                ImGui.SameLine();
                ImGui.TextUnformatted($"{_webWarnings.Length} web warnings");
                if (_webWarnings.Length > 0)
                {
                    if (ImGui.BeginChild("##webWarnings", new(430 * Scale, 124 * Scale)))
                        DrawBuildWarnings(_webWarnings);
                    ImGui.EndChild();
                }
            }
        }
        if (EditorWidgets.Dialog("Save settings", enabled: canSave)) Try(() => _project.SaveBuildSettings(BuildOptions()));
        ImGui.SameLine();
        var warned = _buildRuntime == PlayerPublish.WebRid && _webWarnings is { Length: > 0 };
        if (EditorWidgets.Dialog(warned ? "Export with warnings" : "Export player", EditorTone.Positive, canSave && !string.IsNullOrWhiteSpace(_buildPath)))
        {
            Try(() =>
            {
                SaveAllScenes();
                var target = _buildPath.Trim();
                var options = BuildOptions();
                if (options.Runtime == PlayerPublish.WebRid)
                {
                    var warnings = BuildReport.Preflight(_project, options.Scenes);
                    var confirmed = warned && warnings.SequenceEqual(_webWarnings!);
                    _webWarnings = warnings;
                    if (warnings.Length > 0 && !confirmed) return;
                }
                var additive = AdditiveSceneFiles().Select(file => file.Name)
                    .Where(name => options.Scenes!.Skip(1).Contains(name, StringComparer.Ordinal)).ToArray();
                options = options with { Additive = additive };
                _project.SaveBuildSettings(options);
                BeginJob(() => BuildExport.Build(_project, target, null, _shutdown.Token, options), _ =>
                {
                    var directory = Path.GetFullPath(target, _project.PathOnDisk);
                    Report($"Player exported to {directory}");
                    _lastBuildReport = System.Text.Json.JsonSerializer.Deserialize<BuildReport>(
                        File.ReadAllText(Path.Combine(directory, BuildReport.FileName)), Workspace.Json);
                    _showBuildReport = true;
                }, "Exporting player…");
                ImGui.CloseCurrentPopup();
            });
        }
        ImGui.SameLine();
        if (EditorWidgets.Dialog("Cancel")) ImGui.CloseCurrentPopup();
        ImGui.PopStyleVar();
        ImGui.EndPopup();

        BuildSettings BuildOptions() => new(_buildName.Trim(), _buildVersion.Trim(),
            string.IsNullOrWhiteSpace(_buildIcon) ? null : _buildIcon.Trim(), _buildConfiguration, _buildRuntime,
            [_buildStartup, .. _scenes.Where(scene => scene != _buildStartup && _buildScenes.Contains(scene))],
            _project.Settings.Build?.ExtraAssets,
            Company: Optional(_buildCompany), BundleId: Optional(_buildBundleId), Copyright: Optional(_buildCopyright),
            Description: Optional(_buildDescription), Splash: Optional(_buildSplash),
            TextureQuality: Enum.Parse<Bc7Quality>(_buildTextureQuality));

        static string? Optional(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        static void Choice(string label, ref string selected, IEnumerable<string> values, Func<string, string>? display = null)
        {
            if (!EditorWidgets.BeginCombo(label, display?.Invoke(selected) ?? selected)) return;
            foreach (var value in values)
                if (EditorWidgets.SelectionRow(display?.Invoke(value) ?? value, value == selected)) selected = value;
            ImGui.EndCombo();
        }
    }

    private static void DrawBuildWarnings(BuildWarning[] warnings)
    {
        foreach (var warning in warnings)
        {
            var location = warning.Node is null ? warning.Scene : $"{warning.Scene} / {warning.Node}";
            ImGui.TextWrapped($"{location} · {warning.Feature}");
            ImGui.TextWrapped(warning.Message);
            ImGui.Separator();
        }
    }

    private void DrawBuildReport()
    {
        if (!_showBuildReport || _lastBuildReport is not { } report) return;
        ImGui.SetNextWindowSize(new(560 * Scale, 440 * Scale), ImGuiCond.FirstUseEver);
        if (EditorWidgets.BeginPanel("Build report", ref _showBuildReport))
        {
            ImGui.TextUnformatted($"{report.Platform} · {report.PackBytes:N0} bytes in game.pack before transport compression");
            DrawBuildWarnings(report.Warnings);
            ImGui.TextUnformatted($"{report.Assets.Length} assets · {report.AssetBytes:N0} cooked bytes");
            if (ImGui.BeginTable("##buildAssets", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable))
            {
                ImGui.TableSetupColumn("Cooked bytes", ImGuiTableColumnFlags.WidthFixed, 112 * Scale);
                ImGui.TableSetupColumn("Asset");
                ImGui.TableHeadersRow();
                foreach (var asset in report.Assets)
                {
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    ImGui.TextUnformatted($"{asset.Bytes:N0}");
                    ImGui.TableSetColumnIndex(1);
                    ImGui.TextUnformatted(asset.Asset);
                    if (ImGui.IsItemHovered()) EditorWidgets.SetTooltip(asset.Asset);
                }
                ImGui.EndTable();
            }
        }
        EditorWidgets.EndPanel();
    }

    private void DrawConfirmations()
    {
        if (_reloadTarget is not null) ImGui.OpenPopup("Unsaved scene");
        if (EditorWidgets.BeginPopupModal("Unsaved scene", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted($"Discard local changes to {_sceneName}?");
            if (EditorWidgets.Dialog("Discard and open", EditorTone.Danger) && _reloadTarget is { } target)
            {
                Try(() => Load(target));
                _reloadTarget = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (EditorWidgets.Action("Cancel")) { _reloadTarget = null; ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
        if (_pendingDelete is not null) ImGui.OpenPopup("Delete node?");
        if (EditorWidgets.BeginPopupModal("Delete node?", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted($"Delete {_pendingDelete?.Length ?? 0} selected objects and their children?");
            if (EditorWidgets.Dialog("Delete", EditorTone.Danger) && _pendingDelete is { } ids)
            {
                Try(() => Mutate(ids.Length == 1 ? $"Delete {SceneEditing.Find(_editScene, ids[0]).Name}" : $"Delete {ids.Length} objects", () =>
                {
                    foreach (var id in ids) SceneEditing.Remove(_editScene, id);
                    PruneSelection();
                }));
                _pendingDelete = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (EditorWidgets.Action("Cancel")) { _pendingDelete = null; ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
        if (_confirmClose) ImGui.OpenPopup("Close editor?");
        if (EditorWidgets.BeginPopupModal("Close editor?", ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted("Open scenes have unsaved changes.");
            if (EditorWidgets.Dialog("Save and close", EditorTone.Primary)) Try(() => { SaveAllScenes(); Close(); });
            ImGui.SameLine();
            if (EditorWidgets.Dialog("Discard and close", EditorTone.Danger)) Close();
            ImGui.SameLine();
            if (EditorWidgets.Action("Cancel")) { NextProject = null; _confirmClose = false; ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
    }

    private void Close()
    {
        _allowClose = true;
        Window.Close();
        ImGui.CloseCurrentPopup();
    }

    private void CreateScene() => Try(() =>
    {
        var name = _newScene.Trim();
        _project.CreateScene(name, demo: false);
        _newScene = "";
        RefreshLists();
        SwitchScene(name, additive: false);
    });

    private void OpenScene(string name)
    {
        if (_dirty) _reloadTarget = name;
        else Try(() => Load(name));
    }

    private static string DisplayName(string name) => name.Replace("##", "# #");

}
