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
    private bool _showBuild;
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
    /// <summary>What went wrong in the build dialog, shown above its buttons.</summary>
    private string _buildError = "";
    /// <summary>Counts how often the dialog opened, so that the end of a check only reaches the one that started it.</summary>
    private int _buildOpening;
    private bool _buildChecking;
    /// <summary>What the dialog does next, after a check of the scenes ended.</summary>
    private Action? _buildChecked;
    private string _buildRuntime = "";
    private string _buildStartup = "";
    private readonly HashSet<string> _buildScenes = new(StringComparer.Ordinal);
    private BuildWarning[]? _webWarnings;
    private BuildReport? _lastBuildReport;
    private bool _showBuildReport;
    private string _hierarchySearch = "";
    private bool _hierarchyVisible;
    private (EditorSelection? Source, long Revision) _presentedSelection;
    private Guid? _revealNode;
    private readonly HierarchyRows _hierarchyRows = new(MembersOf);
    private (Scene? Scene, long? Version, string Text) _filtered;
    private HierarchyFilter? _filter;
    /// <summary>A selected node under the pressed button. It becomes the only one when the button goes up without a drag.</summary>
    private Guid? _pressedNode;
    private enum InspectorPage { Object, Scene, Project, Asset }
    private InspectorPage? _inspectorRequest;
    private InspectorPage? _visibleInspector;
    private string? _reloadTarget;
    private string? _activeField;
    private Guid? _draggedNode;
    private Guid[]? _pendingDelete;
    private bool _allowClose;
    private bool _confirmClose;

    private float BarHeight => 40 * Scale + ImGui.GetFrameHeight() + TimelineHeight;
    private float StatusHeight => 32 * Scale;
    private float Scale => ImGui.GetIO().FontGlobalScale;

    private void RefreshLists()
    {
        _scenes = _project.ListScenes();
        _models = _assets.ListModels();
        _images = _assets.ListImages();
        _audioClips = _assets.ListAudio();
        _sharedClips = null;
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

    private void DrawDocumentTitle()
    {
        var width = ImGui.GetIO().DisplaySize.X;
        var start = ImGui.GetCursorPosX() + 16 * Scale;
        var available = width - start - 12 * Scale;
        if (available < 66 * Scale) return;
        var state = _history.FileMissing ? "Removed from disk" : _changedOnDisk ? "Changed on disk" : _dirty ? "Unsaved" : "";
        var trail = EditingPrefab ? [.. _prefabTrail, _sceneName] : new[] { _sceneName };
        var title = string.Join("   /   ", trail.Select(DocumentTitle).Prepend(_projectHeader.Name));
        var label = available < 250 * Scale ? DocumentTitle(_sceneName) : title;
        ImGui.PushFont(EditorFonts.Semibold);
        var statusWidth = state.Length == 0 ? 0 : ImGui.CalcTextSize(state).X + 14 * Scale;
        var visible = EditorWidgets.FitLabel(label, available - statusWidth);
        var extent = ImGui.CalcTextSize(visible).X + statusWidth;
        ImGui.SetCursorPosX(MathF.Max(start, (width - extent) * .5f));
        ImGui.TextUnformatted(visible);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(title);
        if (state.Length > 0) EditorWidgets.ColoredText(_changedOnDisk ? Error : Warning, state);
        ImGui.PopFont();
    }

    private void DrawToolbar()
    {
        UpdatePlayRecorder();
        var width = ImGui.GetIO().DisplaySize.X;
        ImGui.SetNextWindowPos(Vector2.Zero);
        ImGui.SetNextWindowSize(new(width, BarHeight));
        ImGui.PushStyleColor(ImGuiCol.WindowBg, EditorPalette.Color(Palette.TabStrip));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 6) * Scale);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0);
        ImGui.Begin("##toolbar", Panel | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.MenuBar);
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor();
        DrawFileMenu();
        ImGui.SetCursorPosY((BarHeight - TimelineHeight) / 2);
        var canEdit = Editing && _transformDrag is null;
        var clock = _playClock;
        var play = clock is null;
        var compact = width < 540 * Scale;
        var button = EditorWidgets.RowHeight * Scale;
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var starting = _job is Task<ScriptArtifact>;
        var playLabel = starting ? "Starting…" : play ? "Play" : "Stop";
        var playIcon = starting ? EditorIcon.Clock : play ? EditorIcon.Play : EditorIcon.Square;
        var playWidth = EditorWidgets.ToolbarWidth(playIcon, playLabel);
        var group = playWidth + (compact ? 2 : 6) * (button + gap);

        if (!compact)
        {
            if (EditorWidgets.IconButton(EditorIcon.Save, $"Save scene ({ShortcutLabel(EditorCommand.Save)})", canEdit)) Try(Save);
            ImGui.SameLine();
            if (EditorWidgets.IconButton(EditorIcon.RotateCw, "Reload scene from disk", canEdit)) OpenScene(_sceneName);
            ImGui.SameLine();
            EditorWidgets.SegmentSeparator();
            ImGui.SameLine();
        }
        var undo = _history.CanUndo ? $"Undo {_history.Steps[_history.Position - 1].Name}" : "Undo";
        var redo = _history.CanRedo ? $"Redo {_history.Steps[_history.Position].Name}" : "Redo";
        if (EditorWidgets.IconButton(EditorIcon.Undo2, $"{undo} ({ShortcutLabel(EditorCommand.Undo)})", canEdit && _history.CanUndo))
            RunCommand(EditorCommand.Undo);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Redo2, $"{redo} ({ShortcutLabel(EditorCommand.Redo)})", canEdit && _history.CanRedo))
            RunCommand(EditorCommand.Redo);

        var center = MathF.Max(ImGui.GetItemRectMax().X + gap, (width - group) / 2);
        ImGui.SameLine(center);
        if (EditorWidgets.Toolbar(playIcon, playLabel,
            play ? EditorTone.Primary : EditorTone.Danger, !play || canEdit && !EditingPrefab)) RunCommand(EditorCommand.PlayStop);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled | ImGuiHoveredFlags.DelayShort))
            EditorWidgets.SetTooltip(starting ? "Preparing scripts for Play…"
                : EditingPrefab ? "Close the prefab to play the scene." : $"{playLabel} ({ShortcutLabel(EditorCommand.PlayStop)})\n"
                + $"{ShortcutLabel(EditorCommand.ReleaseCursor)} releases the cursor during Play.");
        ImGui.SameLine();
        var paused = clock?.Paused == true;
        if (EditorWidgets.IconButton(paused ? EditorIcon.Play : EditorIcon.Pause,
            $"{(paused ? "Resume" : "Pause")} ({ShortcutLabel(EditorCommand.PauseResume)})", !play)) clock?.TogglePause();
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.SkipForward, $"Step ({ShortcutLabel(EditorCommand.Step)})", paused)) clock?.Step();
        if (!compact)
        {
            ImGui.SameLine();
            if (EditorWidgets.IconButton(EditorIcon.ArrowRightToLine, $"Fixed step: one step of physics and FixedUpdate ({ShortcutLabel(EditorCommand.StepFixed)})",
                CommandUnavailable(EditorCommand.StepFixed) is null)) RunCommand(EditorCommand.StepFixed);
            ImGui.SameLine();
            DrawRecordButton();
            ImGui.SameLine();
            DrawSessionButton();
            ImGui.SameLine();
            if (EditorWidgets.IconButton(EditorIcon.Maximize, $"Fullscreen ({ShortcutLabel(EditorCommand.GameFullscreen)})", !play))
                RunCommand(EditorCommand.GameFullscreen);
        }

        var buildWidth = EditorWidgets.ToolbarWidth(EditorIcon.Package, "Build settings");
        var shortcut = ShortcutLabel(EditorCommand.FindCommands);
        var commandLabel = $"Commands    {shortcut}";
        var commandWidth = EditorWidgets.ToolbarWidth(EditorIcon.Search, commandLabel);
        var room = width - center - group - 10 * Scale - 3 * gap - button;
        var fullBuild = room >= button + buildWidth;
        var fullSearch = room >= commandWidth + buildWidth;
        var right = width - 10 * Scale - (fullSearch ? commandWidth : button) - (fullBuild ? buildWidth : button) - button - 2 * gap;
        ImGui.SameLine(MathF.Max(center + group + gap, right));
        if (fullSearch ? EditorWidgets.Toolbar(EditorIcon.Search, commandLabel)
            : EditorWidgets.IconButton(EditorIcon.Search, $"Find commands ({shortcut})")) RunCommand(EditorCommand.FindCommands);
        ImGui.SameLine();
        if (fullBuild ? EditorWidgets.Toolbar(EditorIcon.Package, "Build settings", enabled: canEdit)
            : EditorWidgets.IconButton(EditorIcon.Package, $"Build settings ({ShortcutLabel(EditorCommand.BuildSettings)})", canEdit))
            RunCommand(EditorCommand.BuildSettings);
        if (fullBuild && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled | ImGuiHoveredFlags.DelayShort))
            EditorWidgets.SetTooltip($"Build settings ({ShortcutLabel(EditorCommand.BuildSettings)})");
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Settings, $"Preferences ({ShortcutLabel(EditorCommand.Preferences)})"))
            _preferencesOpen = !_preferencesOpen;
        DrawCommandPalette();
        DrawBuildPopup();
        DrawBuildReport();
        DrawModelImportDialog();
        DrawPlayTimeline();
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
        // Each of these hides the gizmo that the tool is chosen for.
        (_showColliderHandles, _showHitboxHandles, _showRagdollHandles, _paintAnchors, _outlineTool) = (false, false, false, false, null);
    }

    /// <summary>Save or Save all, pressed while a field was being typed in, and the frame it was pressed in.</summary>
    private (EditorCommand Command, int Frame)? _saveAfterField;

    /// <summary>Ends the typing in a field on Save, which then runs with what was typed. The field keeps its other keys, such as undo.</summary>
    private void SaveFromField()
    {
        if (_saveAfterField is { } waiting)
        {
            // Every field was drawn once more by now, and has written what was typed.
            if (ImGui.GetFrameCount() < waiting.Frame + 2) return;
            _saveAfterField = null;
            Try(_textField.Commit);
            if (CommandUnavailable(waiting.Command) is { } reason) Report(reason);
            else RunCommand(waiting.Command);
            return;
        }
        if (_captureShortcut is not null || !ImGui.GetIO().WantTextInput || _playInput?.GameFocused == true
            || ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel)) return;
        foreach (var command in (ReadOnlySpan<EditorCommand>)[EditorCommand.Save, EditorCommand.SaveAll])
        {
            if (!_preferences.Shortcut(command).IsPressed()) continue;
            ImGui.SetWindowFocus(null);
            _saveAfterField = (command, ImGui.GetFrameCount());
        }
    }

    private void HandleShortcuts()
    {
        SaveFromField();
        if (_captureShortcut is null && _playInput?.ReleaseOnHotkey(_preferences.Shortcut(EditorCommand.ReleaseCursor)) == true)
        {
            ImGui.SetWindowFocus(null);
            Report("Cursor released. Click App to give it back to the game.");
        }
        _gameFullscreen.Sync(_play is not null);
        if (ShortcutPressed(EditorCommand.GameFullscreen)) _gameFullscreen.Toggle(_play is not null);
        if (_transformDrag is not null || _navigation != NavigationDrag.None || ImGui.IsMouseDown(ImGuiMouseButton.Right)) return;
        if (HandleSlicerShortcuts() || HandleRigShortcuts()) return;
        foreach (var item in EditorCommands.All)
        {
            var command = item.Command;
            if (command is EditorCommand.GameFullscreen or EditorCommand.ReleaseCursor or EditorCommand.VertexSnap) continue;
            if (!ShortcutPressed(command)) continue;
            if (CommandUnavailable(command) is not { } reason) RunCommand(command);
            else if (command is not (EditorCommand.Undo or EditorCommand.Redo)) Report(reason);
            break;
        }
    }

    private void PresentSelection()
    {
        if (_presentedSelection == (_selection, _selection.Revision)) return;
        _presentedSelection = (_selection, _selection.Revision);
        _revealNode = _selection.Active;
        _activeField = null;
        _revealComponent = null;
        if (_selection.Active is not { } id) return;
        _inspectorRequest = InspectorPage.Object;
        for (var parent = SceneEditing.Find(_editScene, id).Parent; parent is not null; parent = parent.Parent)
            _hierarchyRows.Open(parent, true);
    }

    private void DrawHierarchy()
    {
        RunPrefabAction();
        PresentSelection();
        _hierarchyFocused = _hierarchyVisible = false;
        if (!_hierarchyOpen) return;
        if (_renameFocus || _focusSearch == EditorCommand.FindHierarchy) ImGui.SetNextWindowFocus();
        if (!EditorWidgets.BeginPanel(EditorDock.Hierarchy, ref _hierarchyOpen))
        {
            EditorWidgets.EndPanel();
            return;
        }
        _hierarchyVisible = true;
        _hierarchyFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
        ImGui.BeginDisabled(!CanInspect || _transformDrag is not null);
        var compact = ImGui.GetContentRegionAvail().X < 200 * Scale;
        var addWidth = compact ? EditorWidgets.RowHeight * Scale : EditorWidgets.ToolbarWidth(EditorIcon.Plus, "Add");
        ImGui.SetNextItemWidth(-addWidth - ImGui.GetStyle().ItemSpacing.X);
        ImGui.SetNextWindowSizeConstraints(new(228 * Scale, 0), new(float.MaxValue, 350 * Scale));
        if (_play is not null) DrawRunningScenes();
        else if (EditorWidgets.BeginCombo("##scene", EditorWidgets.Label(EditingPrefab ? EditorIcon.Package : EditorIcon.Layers, DocumentTitle(_sceneName) + (_dirty ? " *" : ""))))
        {
            DrawOpenScenes();
            ImGui.Separator();
            CommandMenuItem(EditorCommand.NewScene, "New scene…");
            if (ImGui.MenuItem("Set current as startup", "", false, !EditingPrefab && _sceneName != _projectHeader.StartupScene))
                Try(() =>
                {
                    _projectHeader = _project.SetStartup(_sceneName);
                    _projectStartup = _projectHeader.StartupScene;
                    Report($"{_sceneName} is the startup scene");
                });
            ImGui.EndCombo();
        }
        else if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort))
            EditorWidgets.SetTooltip($"Switch scene · {_sceneName}\nRight-click a scene for more actions.");
        ImGui.SameLine();
        if (compact ? EditorWidgets.IconButton(EditorIcon.Plus, "Add object", _play is null) : EditorWidgets.Toolbar(EditorIcon.Plus, "Add", enabled: _play is null))
            ImGui.OpenPopup("Add object");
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
            AddObjectItem("Sprite", EditorWidgets.Label(EditorIcon.Image, "Sprite"));
            AddObjectItem("Tilemap", EditorWidgets.Label(EditorIcon.BrickWall, "Tilemap"));
            AddObjectItem("Camera", EditorWidgets.Label(EditorIcon.Camera, "Camera"));
            ImGui.EndPopup();
        }
        FocusSearch(EditorCommand.FindHierarchy);
        var changed = EditorWidgets.Search("##hierarchySearch", "Find name, t:type, tag:tag", ref _hierarchySearch, 128, out var enter);
        if (_hierarchySearch.Length == 0 && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort))
            EditorWidgets.SetTooltip("Search names, components or scripts (t:light), or tags (tag:player).");
        var filter = CurrentFilter();
        if (enter && filter?.Matches.Count == 1) _selection.Replace(filter.Matches.Single());
        if (changed) ImGui.SetNextWindowScroll(new(0, 0));
        if (ImGui.BeginChild(filter is null ? "##tree" : "##filteredTree", Vector2.Zero))
        {
            if (filter is null || filter.Shown.Count > 0) DrawRows(_hierarchyRows.Update(_editScene.Root, filter), filter);
            else EditorWidgets.EmptyState("No matching objects.");
            if (ImGui.IsWindowHovered() && !ImGui.IsAnyItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                _selection.Replace();
            _revealNode = null;
        }
        ImGui.EndChild();
        DrawSortingPopup();
        if (_draggedNode is not null && ImGui.IsMouseReleased(ImGuiMouseButton.Left)) _draggedNode = null;
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Left)) _pressedNode = null;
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
        "Directional light" or "2D global light" => EditorIcon.Sun,
        "Spot light" or "2D spot light" => EditorIcon.Spotlight,
        "Area light" => EditorIcon.RectangleHorizontal,
        _ => EditorIcon.Lightbulb,
    };

    private static EditorIcon NodeIcon(Node node) => node.Components switch
    {
        _ when node.Prefab is not null => EditorIcon.Package,
        { Camera: not null } => EditorIcon.Camera,
        { VirtualCamera: not null } => EditorIcon.Film,
        { DirectionalLight: not null } => EditorIcon.Sun,
        { PointLight: not null } => EditorIcon.Lightbulb,
        { SpotLight: not null } => EditorIcon.Spotlight,
        { AreaLight: not null } => EditorIcon.RectangleHorizontal,
        { Light2D: not null } => EditorIcon.Lightbulb,
        { Projector: not null } => EditorIcon.Projector,
        { Decal: not null } => EditorIcon.Sticker,
        { Sprite: not null } => EditorIcon.Image,
        { SpriteRig: not null } => EditorIcon.Bone,
        { Tilemap: not null } => EditorIcon.BrickWall,
        { Audio: not null } => EditorIcon.Volume2,
        { Particles: not null } => EditorIcon.Sparkles,
        { Flame: not null } => EditorIcon.Flame,
        { ElectricArc: not null } => EditorIcon.Zap,
        { Fluid: not null } => EditorIcon.GlassWater,
        { WindZone: not null } => EditorIcon.Wind,
        { WeatherRegion: not null } => EditorIcon.Droplets,
        { Path: not null } or { Follower: not null } or { Cable: not null } => EditorIcon.Spline,
        { Widget: not null } or { WorldCanvas: not null } => EditorIcon.PanelsTopLeft,
        { WorldText: not null } => EditorIcon.Type,
        { Animator: not null } => EditorIcon.Box,
        _ when node.Components?.MeshRenderer is not null => EditorIcon.Box,
        _ => EditorIcon.CircleDashed,
    };

    /// <summary>The filter typed over the hierarchy. The edited scene is searched again only after a change; in Play anything can change it.</summary>
    private HierarchyFilter? CurrentFilter()
    {
        var now = (_editScene, SceneVersion, _hierarchySearch);
        if (now.SceneVersion is not null && _filtered == now) return _filter;
        _filtered = now;
        return _filter = HierarchyFilter.Create(_editScene.Root, _hierarchySearch);
    }

    /// <summary>Draws the rows in view, and those that need a widget wherever they are.</summary>
    private unsafe void DrawRows(IReadOnlyList<HierarchyRow> rows, HierarchyFilter? filter)
    {
        var clipper = new ImGuiListClipperPtr(ImGuiNative.ImGuiListClipper_ImGuiListClipper());
        clipper.Begin(rows.Count);
        if ((_revealNode ?? _renaming ?? _draggedNode) is not null)
            for (var index = 0; index < rows.Count; index++)
                if (rows[index].Node.Id is var id && (id == _revealNode || id == _renaming || id == _draggedNode)) clipper.IncludeItemByIndex(index);
        while (clipper.Step())
            for (var index = clipper.DisplayStart; index < clipper.DisplayEnd; index++) DrawRow(rows[index], filter);
        clipper.Destroy();
    }

    private unsafe void DrawRow(HierarchyRow row, HierarchyFilter? filter)
    {
        var (node, added) = (row.Node, row.Added);
        var indent = row.Depth * ImGui.GetStyle().IndentSpacing;
        if (indent > 0) ImGui.Indent(indent);
        var renaming = _renaming == node.Id;
        var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.NoTreePushOnOpen
            | (renaming ? ImGuiTreeNodeFlags.None : ImGuiTreeNodeFlags.SpanAvailWidth)
            | (_selection.Ids.Contains(node.Id) ? ImGuiTreeNodeFlags.Selected : ImGuiTreeNodeFlags.None)
            | (row.HasChildren ? ImGuiTreeNodeFlags.None : ImGuiTreeNodeFlags.Leaf);
        if (row.HasChildren) ImGui.SetNextItemOpen(row.Open);
        var muted = !node.Visible || filter is not null && !filter.Matches.Contains(node.Id);
        if (muted) ImGui.PushStyleColor(ImGuiCol.Text, Muted);
        var label = renaming ? "" : added ? EditorWidgets.Label(EditorIcon.Plus, DisplayName(node.Name)) : DisplayName(node.Name);
        var canHide = !renaming && node.Parent is not null;
        var sorting = canHide && _sceneViewState.SortingLabels && node.Components is { Sprite: not null } or { SpriteRig: not null } ? SortingLabel(SpriteOrder.Of(node)) : null;
        var sortingWidth = sorting is null ? 0 : ImGui.CalcTextSize(sorting).X + 8 * Scale;
        // A narrow panel keeps its room for the names.
        if (sortingWidth > ImGui.GetContentRegionAvail().X * 0.45f) (sorting, sortingWidth) = (null, 0);
        var expanded = EditorWidgets.TreeRow(NodeIcon(node), $"{label}###{node.Id}", flags, canHide ? EditorWidgets.RowHeight + sortingWidth / Scale : 0);
        if (muted) ImGui.PopStyleColor();
        if (row.HasChildren && filter is null && expanded != row.Open) _hierarchyRows.Open(node, expanded);
        if (added && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip("Added to this instance. The prefab does not have it.");
        if (_revealNode == node.Id && !ImGui.IsItemVisible()) ImGui.SetScrollHereY(.5f);
        var overEye = canHide && EditorWidgets.DrawVisibilityAndCheckHover(node.Visible);
        var overSorting = sorting is not null && DrawSortingLabel(sorting, sortingWidth);
        if (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen())
        {
            if (overEye) ToggleVisibility(node);
            else if (overSorting && MouseSelectionMode() == SelectionMode.Replace) _sortingNode = node.Id;
            else if (MouseSelectionMode() == SelectionMode.Replace && _selection.Ids.Count > 1 && _selection.Ids.Contains(node.Id)) _pressedNode = node.Id;
            else _selection.Apply([node.Id], MouseSelectionMode());
        }
        // A press on a selected row can begin a drag of the whole selection.
        if (_pressedNode == node.Id && _draggedNode is null && ImGui.IsMouseReleased(ImGuiMouseButton.Left) && ImGui.IsItemHovered()) _selection.Replace(node.Id);
        // Double-click frames the node in the Scene View, as in Unity; F2 renames.
        if (!overEye && !overSorting && MouseSelectionMode() == SelectionMode.Replace && node.Parent is not null && ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            _followed = null;
            FrameNodes([node]);
        }
        DrawNodeMenu(node);
        if (_play is null && node.Parent is not null && ImGui.BeginDragDropSource())
        {
            _draggedNode = node.Id;
            ImGui.SetDragDropPayload("VULTURED_NODE", IntPtr.Zero, 0);
            ImGui.TextUnformatted(_selection.Ids.Count > 1 && _selection.Ids.Contains(node.Id) ? $"{_selection.Ids.Count} objects" : node.Name);
            ImGui.EndDragDropSource();
        }
        if (_draggedNode is { } moving && ImGui.BeginDragDropTarget())
        {
            var payload = ImGui.AcceptDragDropPayload("VULTURED_NODE");
            if (payload.NativePtr != null && payload.IsDelivery())
            {
                var dropped = EditorSelection.Dropped(_editScene, _selection.Ids, moving, node);
                Reparent(dropped, node, dropped.Length == 1 ? $"Reparent {dropped[0].Name}" : $"Reparent {dropped.Length} objects");
            }
            ImGui.EndDragDropTarget();
        }
        AcceptScriptDrop([node]);
        AcceptHierarchyAssetDrop(node);
        if (renaming)
        {
            ImGui.SameLine();
            DrawRenameField(node);
        }
        if (indent > 0) ImGui.Unindent(indent);
    }

    private void ToggleVisibility(Node node) => Try(() =>
        MutateNode($"{(node.Visible ? "Hide" : "Show")} {node.Name}", node,
            () => SceneEditing.Update(_editScene, node.Id, visible: !node.Visible)));

    private static readonly (InspectorPage Page, string Name, EditorIcon Icon)[] InspectorTabs =
    [
        (InspectorPage.Object, "Object", EditorIcon.Box),
        (InspectorPage.Scene, "Scene", EditorIcon.Layers),
        (InspectorPage.Project, "Project", EditorIcon.Settings),
        (InspectorPage.Asset, "Asset", EditorIcon.File),
    ];

    private void DrawInspector()
    {
        var revealAsset = _inspectorRequest == InspectorPage.Asset && _visibleInspector is null;
        _visibleInspector = null;
        if (!_inspectorOpen) { _inspectorDockId = 0; return; }
        if (revealAsset || _focusInspector)
        {
            ImGui.SetNextWindowFocus();
            _focusInspector = false;
        }
        var visible = EditorWidgets.BeginPanel(EditorDock.Inspector, ref _inspectorOpen,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        _inspectorDockId = ImGui.GetWindowDockID();
        if (!visible)
        {
            EditorWidgets.EndPanel();
            return;
        }
        ImGui.BeginDisabled(!CanInspect || _transformDrag is not null);
        var compact = ImGui.GetContentRegionAvail().X < 250 * Scale;
        if (ImGui.BeginTabBar("##inspectorTabs"))
        {
            foreach (var (page, name, icon) in InspectorTabs)
            {
                var requested = _inspectorRequest == page;
                var label = compact ? $"{EditorWidgets.Glyph(icon)}###{name}" : $"{name}###{name}";
                var selected = EditorWidgets.Tab(label, requested ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None);
                if (compact && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(name);
                if (!selected) continue;
                _visibleInspector = page;
                if (requested) _inspectorRequest = null;
                var scenePage = page == InspectorPage.Scene;
                var searching = scenePage && EditorWidgets.Search("##sceneSearch", "Find a scene section", ref _sceneSearch, 128);
                var filtered = scenePage && !string.IsNullOrWhiteSpace(_sceneSearch);
                if (requested || searching && filtered) ImGui.SetNextWindowScroll(Vector2.Zero);
                if (ImGui.BeginChild(filtered ? "##filtered" : "##contents", Vector2.Zero))
                {
                    var locked = _play is not null && (page == InspectorPage.Project || page == InspectorPage.Asset && _materialDraft is null);
                    if (locked) EditorWidgets.EmptyState("Stop Play to change this.");
                    ImGui.BeginDisabled(locked);
                    switch (page)
                    {
                        case InspectorPage.Object: DrawObjectInspector(); break;
                        case InspectorPage.Scene: DrawSceneInspector(); break;
                        case InspectorPage.Project: DrawProjectInspector(); break;
                        case InspectorPage.Asset: DrawAssetInspector(); break;
                    }
                    ImGui.EndDisabled();
                }
                ImGui.EndChild();
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        ImGui.EndDisabled();
        EditorWidgets.EndPanel();
    }

    private void DrawEmptyInspector()
    {
        EditorWidgets.Section(EditorIcon.MousePointerClick, "No object selected");
        EditorWidgets.EmptyState("Select an object in the Hierarchy or Scene View to edit its transform and components.");
        EditorWidgets.Section(EditorIcon.Keyboard, "Quick actions");
        QuickAction(EditorCommand.NewEmpty);
        QuickAction(EditorCommand.FindCommands);
        Settings(InspectorPage.Scene, EditorIcon.Layers, "Scene settings");
        Settings(InspectorPage.Project, EditorIcon.Settings, "Project settings");

        void Settings(InspectorPage page, EditorIcon icon, string label)
        {
            ImGui.PushID(label);
            if (EditorWidgets.IconSelectionRow(icon, label, height: 30)) _inspectorRequest = page;
            ImGui.PopID();
        }

        void QuickAction(EditorCommand command)
        {
            var reason = CommandUnavailable(command);
            if (EditorWidgets.CommandRow(EditorCommands.Info(command).Label, ShortcutLabel(command), false, reason is null)) RunCommand(command);
            if (reason is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) EditorWidgets.SetTooltip(reason);
        }
    }

    /// <summary>The selected nodes of the open scene, the active one first: the inspector shows its values.</summary>
    private Node[] InspectedNodes()
    {
        var nodes = SelectedInEditScene();
        return [.. nodes.OrderByDescending(node => node.Id == _selection.Active)];
    }

    /// <summary>The Object tab. With several nodes selected, every field it shows writes to all of them.</summary>
    private void DrawObjectInspector()
    {
        DrawPresetDialog();
        if (InspectedNodes() is not [var node, ..] nodes)
        {
            DrawEmptyInspector();
            return;
        }
        using var live = _tuned is { } tuned ? _live!.ShowFields(tuned.Runtime, nodes) : null;
        var single = nodes.Length == 1;
        ImGui.PushID(single ? node.Id.ToString() : "group");
        if (single) DrawNodeName(node);
        else DrawSelectionHeader(nodes);

        EditorWidgets.Section(EditorIcon.Move, "Transform", 30);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Ellipsis, "Transform actions")) ImGui.OpenPopup("Transform actions");
        DrawTransformMenu(nodes);
        EditorWidgets.TransformAxes();
        DrawTransformField(nodes, TransformPart.Position, "Position", 0.025f, "Move");
        DrawTransformField(nodes, TransformPart.Rotation, "Rotation (°)", 0.5f, "Rotate");
        DrawTransformField(nodes, TransformPart.Scale, "Scale", 0.025f, "Scale");
        ImGui.Spacing();
        if (single) DrawAssetLinks(node);
        if (single) DrawModelVariant(node);
        DrawNodeLabels(nodes);
        if (_play is null && single && node.Components?.Widget is not null && EditorWidgets.Action("GUI layout")) _guiLayoutOpen = true;
        DrawComponents(nodes);
        DrawBakeComponents(nodes);
        if (single)
        {
            if (node.MeshRenderer?.Material is CustomMaterial custom && (_play is null || custom.Pipelines.Asset is null)) DrawCustomMaterial(custom);
            if (_play is null) DrawTexturePaintControls(node);
        }
        DrawBehaviours(nodes);
        if (_play is null && (!single || node.Parent is not null))
        {
            ImGui.Spacing();
            if (EditorWidgets.Toolbar(EditorIcon.Trash2, single ? "Delete node" : "Delete selection", EditorTone.Danger)) RequestGroupDelete();
        }
        ImGui.PopID();
    }

    private void DrawNodeName(Node node)
    {
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        ImGui.AlignTextToFramePadding();
        EditorWidgets.ColoredText(Accent, EditorWidgets.Glyph(NodeIcon(node)));
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-EditorWidgets.RowHeight * Scale - ImGui.GetStyle().ItemSpacing.X);
        var name = node.Name;
        var changed = EditorWidgets.InputText("##nodeName", ref name, 481);
        var invalid = !SceneEditing.IsValidName(name);
        if (invalid) EditorWidgets.OutlineInvalid();
        DragEdit("name", changed && !invalid && name.Trim() != node.Name,
            () => SceneEditing.Update(_editScene, node.Id, name: name), [node], "Rename object");
        ImGui.SameLine();
        if (EditorWidgets.IconButton(node.Visible ? EditorIcon.Eye : EditorIcon.EyeOff, node.Visible ? "Hide object" : "Show object"))
            ToggleVisibility(node);
        MarkOverride(start, [node], "name");
        MarkOverride(start, [node], "visible");
        if (OverridesAt([node], "name").Concat(OverridesAt([node], "visible")).ToArray() is { Length: > 0 } items && BeginFieldMenu(start, width))
        {
            DrawOverrideItems(items);
            ImGui.EndPopup();
        }
        if (_play is not null && BeginFieldMenu(start, width))
        {
            DrawKeepItem([node], "name");
            DrawKeepItem([node], "visible");
            ImGui.EndPopup();
        }
        if (invalid) EditorWidgets.ErrorText("Use 1–120 printable characters.");
    }

    private void DrawSelectionHeader(IReadOnlyList<Node> nodes)
    {
        ImGui.TextUnformatted($"{nodes.Count} objects selected");
        EditorWidgets.EmptyState($"Active: {nodes[0].Name}. A dash marks a value that differs. Dragging a transform moves every object by the same amount.");
        var visible = nodes[0].Visible;
        var mixed = nodes.Any(node => node.Visible != visible);
        if (EditorWidgets.CheckProperty("Visible", ref visible)) Try(() => Mutate($"{(visible ? "Show" : "Hide")} {nodes.Count} objects", () =>
        {
            foreach (var node in nodes) node.Visible = visible;
        }, nodes: nodes));
        if (mixed) EditorWidgets.MarkMixed();
    }

    /// <summary>
    /// The C# behaviours every selected node has, each an accordion like a component, and one searchable picker of the compiled types, like
    /// Add component.
    /// </summary>
    private void DrawBehaviours(IReadOnlyList<Node> nodes)
    {
        EditorWidgets.Section(EditorIcon.FileCode, "C# behaviours");
        var attachedTypes = nodes.SelectMany(node => node.Behaviours).Distinct().ToArray();
        var shared = Array.FindAll(attachedTypes, type => nodes.All(node => node.Behaviours.Contains(type)));
        foreach (var type in shared)
        {
            ImGui.PushID(type);
            DrawBehaviour(nodes, type);
            ImGui.PopID();
        }
        if (shared.Length < attachedTypes.Length)
            EditorWidgets.EmptyState($"Not on every selected object: {string.Join(", ", attachedTypes.Except(shared))}.");
        if (_play is not null) return;
        if (EditorWidgets.Toolbar(EditorIcon.Plus, "Add behaviour"))
        {
            _behaviourSearch = "";
            ImGui.OpenPopup("Behaviours");
        }
        AcceptScriptDrop(nodes);
        ImGui.SetNextWindowSizeConstraints(new Vector2(250, 0) * Scale, new Vector2(340, 360) * Scale);
        if (!EditorWidgets.BeginPopup("Behaviours")) return;
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        EditorWidgets.Search("##behaviourSearch", "Search behaviours", ref _behaviourSearch, 64);
        var query = _behaviourSearch.Trim();
        if (query.Length == 0) DrawPasteBehaviourAsNew(nodes);
        var matches = _scriptTypes.Where(type => query.Length == 0 || type.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var type in matches)
        {
            var attached = shared.Contains(type);
            if (ImGui.MenuItem(type, "", false, !attached))
                Try(() => Mutate($"Attach {type} to {MixedValues.Subject(nodes)}", () =>
                {
                    foreach (var node in nodes) SceneEditing.Bind(_editScene, node.Id, type, true);
                }, nodes: nodes));
            if (attached && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                EditorWidgets.SetTooltip(nodes.Count == 1 ? "Already on this node." : "Already on every selected object.");
        }
        if (_scriptTypes.Length == 0)
            EditorWidgets.EmptyState(_scriptJob is null ? "No compiled behaviours. Create one in Assets with New → C# behaviour." : "Compiling C#…");
        else if (matches.Length == 0) ImGui.TextColored(EditorPalette.Muted, "No behaviours match.");
        ImGui.Separator();
        ImGui.BeginDisabled(_scriptJob is not null);
        if (EditorWidgets.Action("Compile")) StartScriptCompile(force: true);
        ImGui.EndDisabled();
        ImGui.EndPopup();
    }

    /// <summary>
    /// The accordion of one behaviour: its class name, the "⋯" menu with Edit script and Remove behaviour, and the type
    /// and script file while it is open. A double-click on the header opens the script, as in Assets.
    /// </summary>
    private void DrawBehaviour(IReadOnlyList<Node> nodes, string type)
    {
        var file = ScriptSources.SourceFile(type, _scriptFiles);
        var name = type[(type.LastIndexOf('.') + 1)..];
        var open = !_foldedBehaviours.Contains(type);
        var start = ImGui.GetCursorScreenPos();
        EditorWidgets.Accordion(EditorIcon.FileCode, name, ref open, "Behaviour actions", out var actions, out var doubleClicked);
        MarkOverride(start, nodes, $"behaviours/{type}");
        if (open) _foldedBehaviours.Remove(type);
        else _foldedBehaviours.Add(type);
        if (doubleClicked) EditBehaviourScript(type);
        if (actions) ImGui.OpenPopup("Behaviour actions");
        if (EditorWidgets.BeginPopup("Behaviour actions"))
        {
            if (ImGui.MenuItem("Edit script", "", false, file is not null)) EditBehaviourScript(type);
            if (file is null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                EditorWidgets.SetTooltip($"No script under Assets is named {name}.cs.");
            DrawBehaviourClipboard(nodes, type);
            DrawOverrideMenu(nodes, $"behaviours/{type}");
            if (ImGui.MenuItem("Reset fields to script defaults", "", false, nodes.Any(node => node.BehaviourFields?.ContainsKey(type) == true)))
                Try(() => Mutate($"Reset fields of {type} on {MixedValues.Subject(nodes)}", () =>
                {
                    foreach (var node in nodes) node.ClearBehaviourFields(type);
                }, nodes: nodes));
            if (_play is null && ImGui.MenuItem("Remove behaviour"))
                Try(() => Mutate($"Remove {type} from {MixedValues.Subject(nodes)}", () =>
                {
                    foreach (var node in nodes) SceneEditing.Bind(_editScene, node.Id, type, false);
                }, nodes: nodes));
            ImGui.EndPopup();
        }
        if (!open || nodes.Any(node => !node.Behaviours.Contains(type))) return;
        ImGui.Spacing();
        EditorWidgets.PropertyValue("Type");
        ImGui.TextUnformatted(type);
        EditorWidgets.PropertyValue("Script");
        if (file is null) ImGui.TextColored(EditorPalette.Muted, "Not found under Assets");
        else ImGui.TextUnformatted(file);
        DrawScriptFields(nodes, type);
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
    private unsafe void AcceptScriptDrop(IReadOnlyList<Node> nodes)
    {
        if (_draggedScript is not { } file || !ImGui.BeginDragDropTarget()) return;
        var payload = ImGui.AcceptDragDropPayload(ScriptPayload);
        if (payload.NativePtr != null && payload.IsDelivery()) AttachScript(file, nodes);
        ImGui.EndDragDropTarget();
    }

    private void DragEdit(string field, bool changed, Action change, IReadOnlyList<Node>? nodes = null, string? name = null)
    {
        if (ImGui.IsItemActivated()) _activeField = null;
        if (changed && nodes is not null && Escaped(nodes)) _cancelEdit |= _activeField == field;
        else if (changed)
        {
            Try(() => Mutate(name ?? $"Change {ComponentEditing.InSentence(field)}", change,
                _activeField == field, nodes, settingsOnly: nodes is null));
            _activeField = field;
        }
        if (ImGui.IsItemDeactivated() && _activeField == field) _activeField = null;
    }

    /// <summary>
    /// Whether Escape just ended the typing in a field that writes to several nodes. ImGui reports that as one more change,
    /// back to the value of the first node, which must not reach the others.
    /// </summary>
    private static bool Escaped(IReadOnlyList<Node> nodes) =>
        nodes.Count > 1 && ImGui.GetIO().WantTextInput && ImGui.IsKeyPressed(ImGuiKey.Escape);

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
        if (EditorWidgets.IconButton(EditorIcon.Terminal, $"Console ({ShortcutLabel(EditorCommand.ShowConsole)})"))
        {
            if (_consoleVisible) _consoleOpen = false;
            else ShowConsole();
        }
        ImGui.SameLine();
        if (EditorWidgets.TextButton(EditorWidgets.Label(EditorIcon.CircleX, counts.Errors.ToString()) + "###errors",
            counts.Errors > 0 ? Error : Muted, "Show errors in Console")) ShowConsole(LogLevel.Error);
        ImGui.SameLine(0, 0);
        if (EditorWidgets.TextButton(EditorWidgets.Label(EditorIcon.TriangleAlert, counts.Warnings.ToString()) + "###warnings",
            counts.Warnings > 0 ? Warning : Muted, "Show warnings in Console")) ShowConsole(LogLevel.Warning);
        ImGui.SameLine();
        DrawProblemStatus();
        ImGui.SameLine();
        EditorWidgets.SegmentSeparator();
        ImGui.SameLine();
        var line = _playInput?.Captured == true ? $"{ShortcutLabel(EditorCommand.ReleaseCursor)} releases the cursor"
            : _status.Split('\n')[0].TrimEnd('\r');
        var state = _playClock is null ? line : (_playClock.Paused ? "Paused" : "Playing") + "  ·  " + line;
        var branch = _gitStatus is { } git ? EditorWidgets.Label(EditorIcon.GitBranch, DisplayName(git.Branch)) : "";
        var right = size.X - 12 * Scale;
        var branchWidth = size.X < 420 * Scale ? 0 : MathF.Min(size.X * .24f, ImGui.CalcTextSize(branch).X);
        var mode = _playClock is null ? (_selection.Ids.Count > 0 ? $"{_selection.Ids.Count} selected" : "") : "";
        var selectionWidth = size.X >= 720 * Scale && mode.Length > 0 ? ImGui.CalcTextSize(mode).X + 24 * Scale : 0;
        var room = right - branchWidth - selectionWidth - ImGui.GetCursorPosX() - 12 * Scale;
        var visible = EditorWidgets.FitLabel(state, room);
        ImGui.AlignTextToFramePadding();
        ImGui.PushStyleColor(ImGuiCol.Text, _statusError ? Error : _playClock is not null ? Accent : Muted);
        ImGui.TextUnformatted(visible);
        ImGui.PopStyleColor();
        if (ImGui.IsItemClicked()) ShowConsole();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort))
        {
            EditorWidgets.BeginTooltip();
            ImGui.PushTextWrapPos(MathF.Min(size.X * .8f, 640 * Scale));
            ImGui.TextUnformatted(visible != state || _status.Length > line.Length ? _status : "Open Console");
            ImGui.PopTextWrapPos();
            ImGui.EndTooltip();
        }
        if (selectionWidth > 0)
        {
            ImGui.SameLine(right - branchWidth - selectionWidth);
            EditorWidgets.ColoredText(Muted, mode);
        }
        if (branchWidth > 0)
        {
            ImGui.SameLine(right - branchWidth - 8 * Scale);
            if (EditorWidgets.TextButton(EditorWidgets.FitLabel(branch, branchWidth) + "###branch", Muted, "Open source control"))
            {
                _sourceControlOpen = true;
                ImGui.SetWindowFocus(EditorDock.SourceControl);
            }
        }
        ImGui.End();
    }

    private void LoadBuildSettings()
    {
        _webWarnings = null;
        _buildError = "";
        _buildOpening++;
        _buildChecking = false;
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
        _buildWeb = build.Web ?? new();
        _buildRuntime = build.Runtime ?? PlayerPublish.DefaultRid;
        _buildScenes.Clear();
        _buildScenes.UnionWith((build.Scenes ?? [settings.StartupScene]).Where(_scenes.Contains));
        _buildStartup = BuildChoices.Startup(build.Scenes, _buildScenes, settings.StartupScene);
    }

    private void DrawBuildPopup()
    {
        if (_showBuild)
        {
            _showBuild = false;
            Try(() =>
            {
                LoadBuildSettings();
                ImGui.OpenPopup("Build settings");
            });
        }
        if (!ImGui.IsPopupOpen("Build settings"))
        {
            _buildChecked = null;
            return;
        }
        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowSize(Vector2.Min(new Vector2(510, 818) * Scale, display - new Vector2(24 * Scale)));
        ImGui.SetNextWindowPos(display / 2, ImGuiCond.Appearing, new(.5f));
        if (!EditorWidgets.BeginPopupModal("Build settings", ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoSavedSettings)) return;
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, EditorStyle.Padding(EditorDensity.Form, ImGui.GetFontSize()));
        if (_buildChecked is { } checkedScenes)
        {
            _buildChecked = null;
            _buildChecking = false;
            TryBuild(checkedScenes);
        }
        var missing = BuildMissing;
        var note = _buildError.Length > 0 ? _buildError : missing ?? "";
        var footer = 2 * ImGui.GetFrameHeightWithSpacing();
        if (note.Length > 0) footer += ImGui.CalcTextSize(note, false, ImGui.GetContentRegionAvail().X).Y + ImGui.GetStyle().ItemSpacing.Y;
        // An export goes on with these settings when the check of its scenes ends.
        ImGui.BeginDisabled(_buildChecking);
        if (ImGui.BeginChild("##buildForm", new(0, -footer))) DrawBuildForm();
        ImGui.EndChild();

        ImGui.SetNextItemWidth(-1);
        EditorWidgets.InputTextWithHint("##buildPath", "Export to a new directory (relative to project or absolute)", ref _buildPath, 1024);
        ImGui.EndDisabled();
        if (_buildError.Length > 0) EditorWidgets.ErrorText(note);
        else if (note.Length > 0) EditorWidgets.EmptyState(note);
        var canSave = missing is null;
        if (EditorWidgets.Dialog("Save settings", enabled: canSave)) TryBuild(() =>
        {
            var options = BuildOptions();
            _project.SaveBuildSettings(options);
            Report("Build settings saved");
            try { BuildExport.CheckOptions(_project, options); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                _buildError = $"Saved, but not ready to export. {error.GetBaseException().Message}";
                return;
            }
            ImGui.CloseCurrentPopup();
        });
        ImGui.SameLine();
        var warned = _buildRuntime == PlayerPublish.WebRid && _webWarnings is { Length: > 0 };
        if (EditorWidgets.Dialog(warned ? "Export with warnings" : "Export player", EditorTone.Positive, canSave && !string.IsNullOrWhiteSpace(_buildPath)))
        {
            TryBuild(() =>
            {
                var options = BuildOptions();
                BuildExport.CheckOptions(_project, options);
                SaveAllScenes();
                var seen = warned ? _webWarnings : null;
                if (options.Runtime != PlayerPublish.WebRid) ExportPlayer(options);
                else CheckWebScenes(options.Scenes!, () =>
                {
                    if (_webWarnings!.Length == 0 || seen is not null && _webWarnings.SequenceEqual(seen)) ExportPlayer(options);
                });
            });
        }
        ImGui.SameLine();
        if (EditorWidgets.CancelDialog()) ImGui.CloseCurrentPopup();
        ImGui.PopStyleVar();
        ImGui.EndPopup();
    }

    /// <summary>Exports with <paramref name="options"/> and closes the dialog, which is the current popup.</summary>
    private void ExportPlayer(BuildSettings options)
    {
        var target = _buildPath.Trim();
        _project.SaveBuildSettings(options);
        // The scenes that are open beside the active one belong to this export, not to the project.
        var open = BuildChoices.Additive(options.Scenes!, AdditiveSceneFiles().Select(file => file.Name));
        if (open.Length > 0) options = options with { Additive = open };
        BeginJob(() => BuildExport.Build(_project, target, null, _shutdown.Token, options), _ =>
        {
            var directory = Path.GetFullPath(target, _project.PathOnDisk);
            Report($"Player exported to {directory}");
            _lastBuildReport = System.Text.Json.JsonSerializer.Deserialize<BuildReport>(
                File.ReadAllText(Path.Combine(directory, BuildReport.FileName)), Workspace.Json);
            _showBuildReport = true;
        }, "Exporting player…");
        ImGui.CloseCurrentPopup();
    }

    /// <summary>Reads the saved scenes in the background, then sets <see cref="_webWarnings"/> and runs <paramref name="then"/> in the dialog, if it is still open.</summary>
    private void CheckWebScenes(string[] scenes, Action? then = null)
    {
        var opening = _buildOpening;
        _buildChecking = true;
        BeginJob(async () =>
        {
            var check = Task.Run(() => BuildReport.Preflight(_project, scenes));
            await Task.WhenAny(check);
            return check;
        }, check =>
        {
            Report("Checked the saved scenes");
            if (opening != _buildOpening) return;
            _buildChecked = () =>
            {
                _webWarnings = check.GetAwaiter().GetResult();
                then?.Invoke();
            };
        }, "Checking the saved scenes…");
    }

    /// <summary>As <see cref="Try"/>, with the error in the dialog, which covers the status bar.</summary>
    private void TryBuild(Action action)
    {
        _buildError = "";
        try { action(); }
        catch (Exception error)
        {
            _buildError = error.GetBaseException().Message;
            Report(_buildError, error: true);
        }
    }

    private BuildSettings BuildOptions()
    {
        var saved = _project.Settings.Build;
        string[] scenes = [_buildStartup, .. _scenes.Where(scene => scene != _buildStartup && _buildScenes.Contains(scene))];
        return new(_buildName.Trim(), _buildVersion.Trim(),
            string.IsNullOrWhiteSpace(_buildIcon) ? null : _buildIcon.Trim(), _buildConfiguration, _buildRuntime,
            scenes, saved?.ExtraAssets, Additive: saved?.Additive is { } additive ? BuildChoices.Additive(scenes, additive) : null,
            Company: Optional(_buildCompany), BundleId: Optional(_buildBundleId), Copyright: Optional(_buildCopyright),
            Description: Optional(_buildDescription), Splash: Optional(_buildSplash),
            TextureQuality: Enum.Parse<Bc7Quality>(_buildTextureQuality), Web: WebBuildOptions());

        static string? Optional(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>Why the build can be neither saved nor exported now, or null when it can.</summary>
    private string? BuildMissing => _buildChecking ? "Checking the saved scenes…"
        : _job is not null ? "Wait for the current task to finish."
        : _buildScenes.Count == 0 ? "Include a scene to save or export."
        : !_buildScenes.Contains(_buildStartup) ? "Choose a startup scene to save or export."
        : string.IsNullOrWhiteSpace(_buildName) ? "Enter a product name to save or export." : null;

    private void DrawBuildForm()
    {
        EditorWidgets.Section(EditorIcon.Package, "Player");
        EditorWidgets.TextProperty("Product name", ref _buildName, 256, width: 156);
        EditorWidgets.TextProperty("Company", ref _buildCompany, 256, width: 156);
        EditorWidgets.TextProperty("Version", ref _buildVersion, 64, width: 156);
        EditorWidgets.TextProperty("Bundle identifier", ref _buildBundleId, 256, width: 156);
        EditorWidgets.TextProperty("Copyright", ref _buildCopyright, 256, width: 156);
        EditorWidgets.TextProperty("Description", ref _buildDescription, 256, width: 156);
        EditorWidgets.Section(EditorIcon.Settings, "Platform");
        EditorWidgets.PropertyValue("Configuration", 156);
        Choice("##Configuration", ref _buildConfiguration, ["Debug", "Release"]);
        EditorWidgets.PropertyValue("Target platform", 156);
        Choice("##Target platform", ref _buildRuntime, PlayerPublish.Rids, value => value == PlayerPublish.WebRid ? "Web" : value);
        if (_buildRuntime == PlayerPublish.WebRid)
        {
            ImGui.TextWrapped("WebGPU with RGBA8 textures and additive scenes");
            DrawWebBuildForm();
        }
        else
        {
            EditorWidgets.TextProperty("Application icon (Assets/)", ref _buildIcon, 512, width: 156);
            EditorWidgets.TextProperty("Startup splash (Assets/)", ref _buildSplash, 512, width: 156);
            EditorWidgets.PropertyValue("BC7 quality", 156);
            Choice("##BC7 quality", ref _buildTextureQuality, Enum.GetNames<Bc7Quality>());
        }
        EditorWidgets.Section(EditorIcon.Layers, "Included scenes");
        if (ImGui.BeginListBox("##buildScenes", new(-1, 112 * Scale)))
        {
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(6, 2) * Scale);
            foreach (var scene in _scenes)
            {
                var included = _buildScenes.Contains(scene);
                if (!EditorWidgets.Toggle(DisplayName(scene), ref included)) continue;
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
        if (_buildRuntime == PlayerPublish.WebRid)
        {
            if (EditorWidgets.Dialog("Check saved scenes", enabled: BuildMissing is null))
                TryBuild(() => CheckWebScenes(BuildOptions().Scenes!));
            if (_webWarnings is not null)
            {
                ImGui.SameLine();
                ImGui.TextUnformatted(_webWarnings.Length == 1 ? "1 web warning" : $"{_webWarnings.Length} web warnings");
                if (_webWarnings.Length > 0)
                {
                    if (ImGui.BeginChild("##webWarnings", new(-1, 124 * Scale)))
                        DrawBuildWarnings(_webWarnings);
                    ImGui.EndChild();
                }
            }
        }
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
            EditorWidgets.WrappedText($"{location} · {warning.Feature}");
            EditorWidgets.WrappedText(warning.Message);
            ImGui.Separator();
        }
    }

    private void DrawBuildReport()
    {
        if (!_showBuildReport || _lastBuildReport is not { } report) return;
        ImGui.SetNextWindowSize(new(560 * Scale, 440 * Scale), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(ImGui.GetIO().DisplaySize / 2, ImGuiCond.FirstUseEver, new(.5f));
        if (EditorWidgets.BeginPanel("Build report", ref _showBuildReport))
        {
            ImGui.TextUnformatted($"{report.Platform} · {Count(report.PackBytes)} bytes in game.pack before transport compression");
            DrawBuildWarnings(report.Warnings);
            ImGui.TextUnformatted($"{report.Assets.Length} assets · {Count(report.AssetBytes)} cooked bytes");
            if (ImGui.BeginTable("##buildAssets", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable))
            {
                ImGui.TableSetupColumn("Cooked bytes", ImGuiTableColumnFlags.WidthFixed, 112 * Scale);
                ImGui.TableSetupColumn("Asset");
                ImGui.TableHeadersRow();
                foreach (var asset in report.Assets)
                {
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    ImGui.TextUnformatted(Count(asset.Bytes));
                    ImGui.TableSetColumnIndex(1);
                    ImGui.TextUnformatted(asset.Asset);
                    if (ImGui.IsItemHovered()) EditorWidgets.SetTooltip(asset.Asset);
                }
                ImGui.EndTable();
            }
        }
        EditorWidgets.EndPanel();

        static string Count(long bytes) => bytes.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
    }

    private void DrawConfirmations()
    {
        DrawKeepDialog();
        DrawRecovery();
        if (_reloadTarget is not null) ImGui.OpenPopup("Unsaved scene");
        if (EditorWidgets.BeginDialog("Unsaved scene", 368))
        {
            EditorWidgets.WrappedText($"Discard local changes to {_sceneName}? Reloading also clears its undo history, so this cannot be undone.");
            if (EditorWidgets.Dialog("Discard and reload", EditorTone.Danger) && _reloadTarget is { } target)
            {
                Try(() => Load(target));
                _reloadTarget = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (EditorWidgets.CancelDialog()) { _reloadTarget = null; ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
        DrawLeavePrefab();
        if (_pendingDelete is not null) ImGui.OpenPopup("Delete objects");
        if (EditorWidgets.BeginDialog("Delete objects", 368))
        {
            var target = _pendingDelete is [var id] ? SceneEditing.Traverse(_editScene.Root).FirstOrDefault(n => n.Id == id) : null;
            EditorWidgets.WrappedText(target is not null
                ? $"Delete “{target.Name}”{(target.Children.Count > 0 ? " and its children" : "")}?"
                : $"Delete {_pendingDelete?.Length ?? 0} objects and their children?");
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
            if (EditorWidgets.CancelDialog()) { _pendingDelete = null; ImGui.CloseCurrentPopup(); }
            ImGui.EndPopup();
        }
        if (_confirmClose) ImGui.OpenPopup("Close editor?");
        if (EditorWidgets.BeginDialog("Close editor?", 410))
        {
            foreach (var unsaved in UnsavedWork()) EditorWidgets.WrappedText(unsaved);
            foreach (var failure in _closeFailures) EditorWidgets.ErrorText(failure);
            if (EditorWidgets.Dialog("Save and close", EditorTone.Primary))
            {
                _closeFailures = [.. SaveDocuments([_sceneName, .. _openScenes.Keys]).Failures];
                Attempt(() => { if (SlicerDirty) ApplySlicer(); });
                Attempt(SaveRig);
                Attempt(SaveRagdolls);
                Attempt(SaveProjectPage);
                SaveWindowFiles();
                _closeFailures.AddRange(UnsavedWindowFiles());
                if (_closeFailures.Count == 0) Close();
                else Report(string.Join(" ", _closeFailures), error: true);
            }
            ImGui.SameLine();
            if (EditorWidgets.Dialog("Discard and close", EditorTone.Danger)) Close();
            ImGui.SameLine();
            if (EditorWidgets.CancelDialog())
            {
                if (_createdProject) Report($"Created {NextProject!.Settings.Name} in {NextProject.PathOnDisk}. Open it with File, Open project.");
                (NextProject, _createdProject, _confirmClose) = (null, false, false);
                _closeFailures.Clear();
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }

        void Attempt(Action save)
        {
            try { save(); }
            catch (Exception error) when (error is not OutOfMemoryException) { _closeFailures.Add(error.GetBaseException().Message); }
        }
    }

    /// <summary>What the last try to save everything before closing could not save.</summary>
    private List<string> _closeFailures = [];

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
        GoToScene(name);
    });

    private void OpenScene(string name)
    {
        if (_dirty) _reloadTarget = name;
        else Try(() => Load(name));
    }

    private static string DisplayName(string name) => name.Replace("##", "# #").Replace("##", "# #");

}
