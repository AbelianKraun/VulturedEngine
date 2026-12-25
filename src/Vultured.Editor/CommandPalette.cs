using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private bool _findCommands;
    private string _commandQuery = "";
    private int _commandIndex;
    private EditorCommand? _focusSearch;

    private string? CommandUnavailable(EditorCommand command)
    {
        if (_transformDrag is not null) return "Finish the transform first.";
        var selected = _selection.Ids.Count;
        var objects = selected - (_selection.Ids.Contains(_editScene.Root.Id) ? 1 : 0);
        return command switch
        {
            EditorCommand.FindCommands or EditorCommand.Preferences or EditorCommand.ShowConsole => null,
            EditorCommand.PlayStop when _play is not null => null,
            EditorCommand.PlayStop when _offered is not null => "Keep or discard the changes of the last Play first.",
            EditorCommand.PlayStop when EditingPrefab => "Close the prefab to play the scene.",
            EditorCommand.PauseResume or EditorCommand.GameFullscreen or EditorCommand.FreeCamera => _play is null ? "Start Play first." : null,
            EditorCommand.Step => _playClock?.Paused == true ? null : "Pause the game to step one frame.",
            EditorCommand.StepFixed => _playClock?.Paused != true ? "Pause the game to run one fixed step." : _tuned is null ? "Wait until the game runs." : null,
            EditorCommand.Grid or EditorCommand.TogglePivot or EditorCommand.ToggleSpace or EditorCommand.View2D => null,
            EditorCommand.Focus or EditorCommand.FollowSelection => selected == 0 ? "Select an object first." : null,
            EditorCommand.ViewTool or EditorCommand.MoveTool or EditorCommand.RotateTool or EditorCommand.ScaleTool
                or EditorCommand.RectTool or EditorCommand.TransformTool => null,
            _ when _drop is not null => "Keep or cancel the objects that are falling first.",
            _ when !Editing && !(Tuning && ChangesNodesOnly(command)) => _play is null ? "Wait for the current task to finish." : "Stop Play to edit the scene.",
            EditorCommand.BringForward or EditorCommand.SendBackward or EditorCommand.BringToFront or EditorCommand.SendToBack
                when SpriteOrder.Targets(SelectedInEditScene()).Length == 0 => "Select a sprite first.",
            EditorCommand.Undo when !FocusedHistory.CanUndo => "Nothing to undo.",
            EditorCommand.Redo when !FocusedHistory.CanRedo => "Nothing to redo.",
            EditorCommand.Parent when selected < 2 => "Select the children, then the new parent last.",
            EditorCommand.Group => EditorSelection.GroupIssue(objects < 2 ? [] : SelectedSubtrees()),
            EditorCommand.Rename when _selection.Active is null || _selection.Active == _editScene.Root.Id =>
                "Select an object other than the scene root.",
            EditorCommand.Duplicate or EditorCommand.Copy or EditorCommand.Delete or EditorCommand.ToggleActive
                or EditorCommand.AlignWithView or EditorCommand.MoveToView or EditorCommand.SnapToGrid or EditorCommand.SettleSelection when objects == 0 =>
                "Select an object other than the scene root.",
            EditorCommand.SnapToSurface when SelectedSubtrees().Length != 1 => "Select one object other than the scene root.",
            _ => null,
        };
    }

    /// <summary>The steps that Undo and Redo take: those of the window in front when it keeps its own, else the scene's.</summary>
    private (bool CanUndo, bool CanRedo) FocusedHistory => _animatorFocused ? (_animatorUndo.Count > 0, _animatorRedo.Count > 0)
        : _logicFocused ? (_logic?.CanUndo == true, _logic?.CanRedo == true)
        : _dialogueFocused ? (_dialogue?.CanUndo == true, _dialogue?.CanRedo == true)
        : (_history.CanUndo, _history.CanRedo);

    /// <summary>The commands that work on the running game too: they neither add nor remove objects.</summary>
    private static bool ChangesNodesOnly(EditorCommand command) => command is EditorCommand.Rename or EditorCommand.SelectAll or EditorCommand.ToggleActive
        or EditorCommand.AlignWithView or EditorCommand.MoveToView or EditorCommand.SnapToGrid or EditorCommand.SnapToSurface
        or EditorCommand.FindHierarchy or EditorCommand.ShowInspector;

    private void RunCommand(EditorCommand command)
    {
        switch (command)
        {
            case EditorCommand.FindCommands:
                _playInput?.ReleaseCursor();
                _findCommands = true;
                break;
            case EditorCommand.FindHierarchy:
                _hierarchyOpen = true;
                _focusSearch = command;
                break;
            case EditorCommand.FindAssets:
                _assetsOpen = true;
                _focusSearch = command;
                break;
            case EditorCommand.ShowInspector:
                _inspectorOpen = _focusInspector = true;
                break;
            case EditorCommand.NewScene: _showNewScene = true; break;
            case EditorCommand.SaveAll: Try(SaveAllScenes); break;
            case EditorCommand.BuildSettings: _showBuild = true; break;
            case EditorCommand.ShowConsole:
                _playInput?.ReleaseCursor();
                ShowConsole();
                break;
            case EditorCommand.Preferences:
                _playInput?.ReleaseCursor();
                _preferencesOpen = _focusPreferences = true;
                break;
            case EditorCommand.PlayStop:
                if (_play is not null) StopPlay();
                else Try(StartPlay);
                break;
            case EditorCommand.PauseResume: _playClock?.TogglePause(); break;
            case EditorCommand.Step: _playClock?.Step(); break;
            case EditorCommand.StepFixed: StepFixed(); break;
            case EditorCommand.FreeCamera: ToggleFreeCamera(); break;
            case EditorCommand.GameFullscreen: _gameFullscreen.Toggle(_play is not null); break;
            case EditorCommand.View2D: ToggleView2D(); break;
            case EditorCommand.BringForward: MoveSpriteOrder(SpriteOrderMove.Forward); break;
            case EditorCommand.SendBackward: MoveSpriteOrder(SpriteOrderMove.Backward); break;
            case EditorCommand.BringToFront: MoveSpriteOrder(SpriteOrderMove.Front); break;
            case EditorCommand.SendToBack: MoveSpriteOrder(SpriteOrderMove.Back); break;
            case EditorCommand.Grid: _grid = !_grid; break;
            case EditorCommand.Focus:
                _followed = null;
                FrameNodes(SelectedInView());
                break;
            case EditorCommand.FollowSelection: StartFollowing(); break;
            case EditorCommand.TogglePivot:
                _pivotMode = _pivotMode == PivotMode.Pivot ? PivotMode.Center : PivotMode.Pivot;
                break;
            case EditorCommand.ToggleSpace: _localAxes = !_localAxes; break;
            case EditorCommand.NewEmpty: CreateEmptyNode(); break;
            case EditorCommand.ToggleActive: ToggleSelectionActive(); break;
            case EditorCommand.AlignWithView: AlignWithView(); break;
            case EditorCommand.MoveToView: MoveToView(); break;
            case EditorCommand.SnapToGrid: SnapSelectionToGrid(); break;
            case EditorCommand.SnapToSurface: SnapToCursor(); break;
            case EditorCommand.SettleSelection: SettleSelection(); break;
            case EditorCommand.Save: Try(Save); break;
            case EditorCommand.Undo when _animatorFocused: UndoAnimator(redo: false); break;
            case EditorCommand.Redo when _animatorFocused: UndoAnimator(redo: true); break;
            case EditorCommand.Undo when _logicFocused: UndoLogic(redo: false); break;
            case EditorCommand.Redo when _logicFocused: UndoLogic(redo: true); break;
            case EditorCommand.Undo when _dialogueFocused: _dialogue?.Undo(); break;
            case EditorCommand.Redo when _dialogueFocused: _dialogue?.Redo(); break;
            case EditorCommand.Undo: Try(() => Undo(redo: false)); break;
            case EditorCommand.Redo: Try(() => Undo(redo: true)); break;
            case EditorCommand.Duplicate: DuplicateSelection(); break;
            case EditorCommand.Copy: CopySelection(); break;
            case EditorCommand.Paste: Paste(); break;
            case EditorCommand.Rename:
                if (_selection.Active is { } id) BeginRename(id);
                break;
            case EditorCommand.Delete: RequestGroupDelete(); break;
            case EditorCommand.SelectAll: SelectAll(); break;
            case EditorCommand.Parent: ParentSelectionToActive(); break;
            case EditorCommand.Group: GroupSelection(); break;
            default:
                foreach (var binding in ToolCommands)
                    if (command == binding.Command) SelectTool(binding.Tool);
                break;
        }
    }

    private void FocusSearch(EditorCommand command)
    {
        if (_focusSearch != command) return;
        _focusSearch = null;
        ImGui.SetKeyboardFocusHere();
    }

    private void CommandMenuItem(EditorCommand command, string? label = null)
    {
        var reason = CommandUnavailable(command);
        if (ImGui.MenuItem(label ?? EditorCommands.Info(command).Label, ShortcutLabel(command), false, reason is null))
            RunCommand(command);
        if (reason is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled | ImGuiHoveredFlags.DelayShort))
            EditorWidgets.SetTooltip(reason);
    }

    private void DrawCommandPalette()
    {
        const string popup = "##commands";
        if (_findCommands)
        {
            _findCommands = false;
            _commandQuery = "";
            _commandIndex = 0;
            ImGui.OpenPopup(popup);
        }
        if (!ImGui.IsPopupOpen(popup)) return;
        var screen = ImGui.GetIO().DisplaySize;
        var size = Vector2.Max(Vector2.One, Vector2.Min(new Vector2(510, 366) * Scale, screen - new Vector2(24 * Scale)));
        ImGui.SetNextWindowPos(new(screen.X / 2, (screen.Y - size.Y) * .28f), ImGuiCond.Always, new(.5f, 0));
        ImGui.SetNextWindowSize(size);
        if (!EditorWidgets.BeginPopup(popup)) return;
        var appearing = ImGui.IsWindowAppearing();
        if (appearing) ImGui.SetKeyboardFocusHere();
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, EditorStyle.Padding(EditorDensity.Form, ImGui.GetFontSize()));
        var previous = _commandQuery;
        var enter = EditorWidgets.CommandInput(ref _commandQuery);
        if (enter) ImGui.SetKeyboardFocusHere(-1);
        ImGui.PopStyleVar();

        var results = EditorCommands.Search(_commandQuery, _preferences).ToArray();
        var moved = appearing || previous != _commandQuery;
        if (moved) _commandIndex = 0;
        var delta = ImGui.IsKeyPressed(ImGuiKey.DownArrow) ? 1 : ImGui.IsKeyPressed(ImGuiKey.UpArrow) ? -1 : 0;
        _commandIndex = Math.Clamp(_commandIndex + delta, 0, Math.Max(0, results.Length - 1));
        var cancel = ImGui.IsKeyPressed(ImGuiKey.Escape, false);
        EditorCommand? run = null;
        ImGui.Separator();
        var height = MathF.Max(1, ImGui.GetContentRegionAvail().Y - ImGui.GetTextLineHeightWithSpacing() - 6 * Scale);
        if (ImGui.BeginChild("##commandsList", new Vector2(0, height), ImGuiChildFlags.None, ImGuiWindowFlags.NoNavInputs))
        {
            if (results.Length == 0) EditorWidgets.EmptyState("No commands found. Try a name like Rotate or a shortcut.");
            for (var index = 0; index < results.Length; index++)
            {
                var item = results[index];
                var reason = CommandUnavailable(item.Command);
                var current = _commandIndex == index;
                ImGui.BeginDisabled(reason is not null);
                if (EditorWidgets.CommandRow(item.Label, ShortcutLabel(item.Command), current) || current && enter && reason is null)
                    run = item.Command;
                if (current && (moved || delta != 0)) ImGui.SetScrollHereY(.5f);
                if (reason is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled | ImGuiHoveredFlags.DelayShort))
                    EditorWidgets.SetTooltip(reason);
                ImGui.EndDisabled();
            }
        }
        ImGui.EndChild();
        var hint = results.Length == 0 ? null : CommandUnavailable(results[_commandIndex].Command);
        EditorWidgets.ColoredText(Muted, hint ?? "↑ ↓  Navigate      Enter  Run      Esc  Close");
        if (cancel || run.HasValue) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
        if (!cancel && run is { } chosen) RunCommand(chosen);
    }
}
