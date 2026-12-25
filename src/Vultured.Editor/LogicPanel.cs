using System.Numerics;
using ImGuiNET;
using Vultured.Logic;

namespace Vultured.Editor;

/// <summary>
/// The Logic graph window: a state machine or a behaviour tree as boxes and arrows with its blackboard and, while the game plays,
/// what a character does with it.
/// </summary>
internal sealed partial class EditorApp
{
    private const string LogicWindow = "Logic graph";

    private bool _logicOpen;
    private bool _logicFocused;
    private LogicDocument? _logic;
    private double _nextLogicSync, _nextLogicSave;
    /// <summary>What the project's scripts and the engine offer to the graphs.</summary>
    private LogicType[] _logicTypes = LogicType.BuiltIn;
    /// <summary>The same, or null while the scripts are not compiled and nothing can tell which classes are missing.</summary>
    private LogicType[]? KnownLogicTypes => _scriptFiles.Length == 0 || _compiledTypes is not null ? _logicTypes : null;
    private (LogicGraph Graph, LogicType[]? Types, LogicProblem[] Problems)? _logicProblems;
    /// <summary>The character the window follows when the selection has no graph, and which of the graphs inside its own is shown.</summary>
    private (Guid Node, bool IsTree)? _liveLogic;
    private string? _liveInner;

    /// <summary>Opens a graph, or the window alone for null.</summary>
    private void OpenLogic(string? key)
    {
        _logicOpen = true;
        ImGui.SetWindowFocus(LogicWindow);
        if (key is null || key == _logic?.Key) return;
        _textField.Commit();
        SaveLogic();
        _logic = new(_assets, key);
        ShowLogicMachine("");
    }

    private bool LogicEditable => Editing && _logic?.Error is null;

    private void SaveLogic()
    {
        if (_logic is not { Unsaved: true } document) return;
        // A file that something else holds is tried again, but not at every frame.
        _nextLogicSave = Time.UnscaledTotal + 1;
        using (_project.Lock()) document.Save();
        _nextLogicSave = 0;
        _scanProject = true;
    }

    private void SyncLogic()
    {
        if (_logic is null || Time.UnscaledTotal < _nextLogicSync) return;
        _nextLogicSync = Time.UnscaledTotal + .25;
        if (_logic.Sync())
        {
            if (_logic.Overtaken) Report(OpenFile.Overtaken(_logic.Key), error: true);
            return;
        }
        _logic = null;
        ShowLogicMachine("");
    }

    private void ChangeLogic(Func<LogicGraph, LogicGraph> change) => Try(() => _logic?.Change(change));

    private void ChangeStates(Func<StateMachineGraph, StateMachineGraph> change) => ChangeLogic(graph => change((StateMachineGraph)graph));

    private void ChangeTree(Func<BehaviourTreeGraph, BehaviourTreeGraph> change) => ChangeLogic(graph => change((BehaviourTreeGraph)graph));

    private void UndoLogic(bool redo)
    {
        if (Editing) _logic?.Undo(redo);
    }

    private void DrawLogic()
    {
        if (_logic is { Unsaved: true, Changed: false } && !ImGui.IsAnyItemActive() && Time.UnscaledTotal >= _nextLogicSave) Try(SaveLogic);
        Try(SyncLogic);
        _logicFocused = false;
        if (!_logicOpen) return;
        ImGui.SetNextWindowSize(new Vector2(1120, 620) * Scale, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(ImGui.GetIO().DisplaySize * .5f, ImGuiCond.FirstUseEver, new(.5f));
        if (EditorWidgets.BeginPanel(LogicWindow, ref _logicOpen, minimumWidth: 480))
        {
            _logicFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.ChildWindows);
            var live = LiveLogic();
            DrawLogicToolbar(live);
            var shown = live is null ? null : live.Executors.FirstOrDefault(item => item.Key == _liveInner) ?? live.Root;
            if (live is null && _logic?.Error is { } error) EditorWidgets.ErrorText($"{_logic.Key} cannot be read. {error}");
            ImGui.Separator();
            // A character in the game may run another graph than the one that was open.
            if ((shown?.Graph ?? _logic?.Graph) is not { } graph) EditorWidgets.EmptyState("Choose a graph above, or create a state machine or a behaviour tree in Assets with New asset.");
            else DrawLogicBody(graph, live, shown);
        }
        EditorWidgets.EndPanel();
    }

    private void DrawLogicBody(LogicGraph graph, LogicRunner? live, LogicExecutor? shown)
    {
        ForgetMissingSelection(graph);
        var space = ImGui.GetContentRegionAvail();
        var (left, right) = (MathF.Min(230 * Scale, space.X * .24f), MathF.Min(320 * Scale, space.X * .36f));
        var gap = ImGui.GetStyle().ItemSpacing.X;
        ImGui.BeginChild("##logicData", new Vector2(left, 0));
        if (live is not null) DrawLiveBlackboard(live);
        else
        {
            ImGui.BeginDisabled(!LogicEditable);
            DrawBlackboard(graph);
            ImGui.EndDisabled();
        }
        ImGui.EndChild();
        graph = Current();
        ImGui.SameLine();
        ImGui.BeginChild("##logicCanvas", new Vector2(MathF.Max(120 * Scale, space.X - left - right - gap * 2), 0), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (graph is BehaviourTreeGraph tree) DrawTreeCanvas(tree, shown as BehaviourTreeExecutor, live is null && LogicEditable);
        else
        {
            DrawLogicPath();
            DrawMachineCanvas((StateMachineGraph)graph, shown as StateMachineExecutor, live is null && LogicEditable);
        }
        ImGui.EndChild();
        graph = Current();
        ImGui.SameLine();
        ImGui.BeginChild("##logicDetails");
        if (live is not null) DrawLogicLive(live);
        ImGui.BeginDisabled(live is not null || !LogicEditable);
        DrawLogicDetails(graph);
        ImGui.EndDisabled();
        ImGui.EndChild();

        // What was drawn before may have changed it.
        LogicGraph Current()
        {
            if (shown is not null) return shown.Graph;
            ForgetMissingSelection(_logic!.Graph);
            return _logic.Graph;
        }
    }

    private void DrawLogicToolbar(LogicRunner? live)
    {
        if (live is not null)
        {
            ImGui.SetNextItemWidth(240 * Scale);
            if (EditorWidgets.BeginCombo("##character", RunnerName(live)))
            {
                foreach (var runner in _play!.Graphs)
                    if (EditorWidgets.SelectionRow($"{RunnerName(runner)}##{runner.Node.Id}{runner.IsTree}", runner == live))
                    {
                        (_liveLogic, _liveInner) = ((runner.Node.Id, runner.IsTree), null);
                        // A spawned character is not in the edited scene. The selection would hide it, so it goes.
                        if (SceneEditing.Traverse(_editScene.Root).Any(item => item.Id == runner.Node.Id)) _selection.Replace(runner.Node.Id);
                        else _selection.Replace();
                    }
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            var graphs = live.Executors.Select(item => item.Key).Distinct().ToArray();
            if (graphs.Length > 1)
            {
                var inner = graphs.Contains(_liveInner) ? _liveInner : graphs[0];
                ImGui.SetNextItemWidth(200 * Scale);
                if (NameCombo("##inner", null, ref inner, graphs))
                {
                    _liveInner = inner;
                    ShowLogicMachine("");
                }
                ImGui.SameLine();
            }
            if (EditorWidgets.IconButton(live.IsRunning ? EditorIcon.Square : EditorIcon.Play, live.IsRunning ? "Stop this graph" : "Start this graph"))
            {
                if (live.IsRunning) live.Stop();
                else live.Start();
            }
            ImGui.SameLine();
            if (EditorWidgets.IconButton(live.IsPaused ? EditorIcon.SkipForward : EditorIcon.Pause, live.IsPaused ? "Go on" : "Hold this graph where it is")) live.IsPaused = !live.IsPaused;
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            EditorWidgets.ColoredText(live.IsRunning && !live.IsPaused ? EditorPalette.Green : Muted, live.IsPaused ? "Held" : live.IsRunning ? "Live" : $"Ended: {live.Status}");
            ImGui.SameLine();
            ImGui.TextColored(Muted, "The blackboard can be changed until Stop.");
            return;
        }
        var key = _logic?.Key;
        ImGui.SetNextItemWidth(240 * Scale);
        if (EditorWidgets.BeginCombo("##graph", key ?? "Choose a graph"))
        {
            foreach (var asset in _assetFiles.Where(ProjectAssets.IsGraph))
                if (EditorWidgets.SelectionRow(asset, asset == key)) key = asset;
            ImGui.EndCombo();
        }
        if (key != _logic?.Key) Try(() => OpenLogic(key));
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Undo2, $"Undo ({ShortcutLabel(EditorCommand.Undo)} in this window)", Editing && _logic?.CanUndo == true)) UndoLogic(redo: false);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Redo2, $"Redo ({ShortcutLabel(EditorCommand.Redo)} in this window)", Editing && _logic?.CanRedo == true)) UndoLogic(redo: true);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Maximize, "Show every box")) _logicCanvas.FrameNext = true;
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.LayoutGrid, "Arrange the boxes", LogicEditable && _logic is not null))
        {
            ChangeLogic(LogicGraphEditing.Arrange);
            _logicCanvas.FrameNext = true;
        }
        if (_logic is null) return;
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        EditorWidgets.ColoredText(Muted, _play is not null ? "No object in the game runs a graph."
            : _logic.Graph is BehaviourTreeGraph ? "Right-click to add. Drag from the dot below a node to another to put it there. Nodes run from left to right."
            : "Right-click to add. Drag from the dot of a state to another to connect them.");
    }

    private static string RunnerName(LogicRunner runner) => $"{runner.Node.Name} ({(runner.IsTree ? "tree" : "states")})";

    /// <summary>
    /// The graph the window follows while the game plays: that of the selected object or of one above it, else the one chosen here,
    /// else the first that runs the open file.
    /// </summary>
    private LogicRunner? LiveLogic()
    {
        var runners = _play?.Graphs.Where(runner => runner.Root is not null).ToArray() ?? [];
        if (runners.Length == 0) return null;
        LogicRunner? On(Guid id) => runners.Where(runner => runner.Node.Id == id).OrderByDescending(runner => _liveLogic == (id, runner.IsTree)).FirstOrDefault();
        if (_selection.Active is { } active)
            for (var node = SceneEditing.Traverse(_editScene.Root).FirstOrDefault(node => node.Id == active); node is not null; node = node.Parent)
                if (On(node.Id) is { } selected) return selected;
        return (_liveLogic is { } chosen ? On(chosen.Node) : null) ?? Array.Find(runners, runner => runner.Graph == _logic?.Key) ?? runners[0];
    }

    private void DrawBlackboard(LogicGraph graph)
    {
        EditorWidgets.Section(EditorIcon.SlidersVertical, "Blackboard");
        foreach (var entry in graph.Blackboard)
        {
            ImGui.PushID(entry.Name);
            var field = ValueField(entry.Name, entry.Type);
            if (entry.Type == BlackboardType.Node)
            {
                EditorWidgets.PropertyValue(entry.Name);
                ImGui.TextColored(Muted, "A node of the scene");
            }
            else if (EditScriptValue(_editScene.Root, field, entry.Name, entry.Default ?? field.Initial, out var value))
                ChangeLogic(now => LogicGraphEditing.ChangeValue(now, entry.Name, item => item with { Default = value }));
            EditorWidgets.SetItemTooltip($"{entry.Type}{(entry.Type == BlackboardType.Node ? ". The component on an object or a script gives it" : ". The value it starts with")}. Right-click for more.{(entry.Note is null ? "" : "\n" + entry.Note)}");
            DrawValueMenu(entry);
            ImGui.PopID();
        }
        if (EditorWidgets.BeginCombo("##add", "Add value"))
        {
            foreach (var type in Enum.GetValues<BlackboardType>())
                if (EditorWidgets.SelectionRow(type.ToString())) ChangeLogic(now => LogicGraphEditing.AddValue(now, type, out _));
            ImGui.EndCombo();
        }
    }

    private void DrawValueMenu(BlackboardEntry entry)
    {
        if (!EditorWidgets.BeginPopupContextItem("Value")) return;
        _textField.Field("Name", entry.Name, typed => ChangeLogic(now => LogicGraphEditing.RenameValue(now, entry.Name, typed.Trim(), _logicTypes)));
        _textField.Field("Note", entry.Note ?? "", typed => ChangeLogic(now => LogicGraphEditing.ChangeValue(now, entry.Name, item => item with { Note = typed.Trim() is { Length: > 0 } kept ? kept : null })));
        foreach (var type in Enum.GetValues<BlackboardType>())
            if (ImGui.MenuItem(type.ToString(), "", type == entry.Type) && type != entry.Type)
                ChangeLogic(now => LogicGraphEditing.ChangeValue(now, entry.Name, item => item with { Type = type, Default = null }));
        ImGui.Separator();
        if (ImGui.MenuItem("Start empty", "", entry.Default is null)) ChangeLogic(now => LogicGraphEditing.ChangeValue(now, entry.Name, item => item with { Default = null }));
        if (ImGui.MenuItem("Remove")) ChangeLogic(now => now with { Blackboard = [.. now.Blackboard.Where(item => item.Name != entry.Name)] });
        ImGui.EndPopup();
    }

    private static ScriptField ValueField(string name, BlackboardType type) => new(name, BlackboardEntry.KindOf(type));

    private void DrawLiveBlackboard(LogicRunner live)
    {
        EditorWidgets.Section(EditorIcon.SlidersVertical, "Blackboard");
        var board = live.Blackboard;
        foreach (var name in board.Names)
        {
            ImGui.PushID(name);
            var field = ValueField(name, board.TypeOf(name)!.Value);
            if (field.Kind == ScriptFieldKind.Node && board.Get<Node?>(name) is { } node && SceneEditing.Traverse(_editScene.Root).All(item => item.Id != node.Id))
            {
                EditorWidgets.PropertyValue(name);
                ImGui.TextUnformatted($"{node.Name} (spawned)");
            }
            else if (EditScriptValue(live.Node, field, name, board.Read(name) ?? field.Initial, out var value)) Try(() =>
            {
                board.Write(name, value);
                Session.Touch($"the value {name}");
            });
            if (!board.IsSet(name)) ImGui.SetItemTooltip("Empty.");
            if (EditorWidgets.BeginPopupContextItem("Value"))
            {
                if (ImGui.MenuItem("Empty it", "", false, board.IsSet(name)))
                {
                    board.Clear(name);
                    Session.Touch($"the value {name}");
                }
                ImGui.EndPopup();
            }
            ImGui.PopID();
        }
        if (board.Names.Count == 0) EditorWidgets.EmptyState("The graph has no values.");
    }

    private void DrawLogicLive(LogicRunner live)
    {
        EditorWidgets.Section(EditorIcon.Play, "Now");
        var text = ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
        if (live.IsTree)
        {
            var running = live.RunningNodes;
            PlainText(text, running.Count == 0 ? "Nothing runs." : string.Join(" > ", running));
        }
        else PlainText(text, live.ActiveState is { } state ? FormattableString.Invariant($"{state} for {live.StateSeconds:0.0} s") : "No state.");
        string? sent = null;
        var events = LogicEvents(live).ToArray();
        if (events.Length > 0 && NameCombo("Send event", "Choose", ref sent, events) && sent is not null)
        {
            live.Send(sent);
            Session.Touch($"the event {sent}");
        }
        DrawChanges(live.History.Reverse().Select(change => (live.Seconds - change.Time,
            (change.From, change.To) switch { (null, var to) => to ?? "", (var from, null) => $"{from} ended", var (from, to) => $"{from} to {to}" }, change.Reason)));
    }

    /// <summary>The events that the graphs of a character listen for.</summary>
    private static IEnumerable<string> LogicEvents(LogicRunner live) => live.Executors.SelectMany(executor => executor.Graph.Parts
        .Where(part => part.Type == typeof(EventSent).FullName).Select(part => (string?)part.Fields?[nameof(EventSent.Event)])
        .Concat(executor.Graph is StateMachineGraph machine ? StateMachineGraph.All(machine.Machine).SelectMany(item => item.Machine.Transitions).Select(transition => transition.Event) : []))
        .OfType<string>().Where(name => name.Length > 0).Distinct().Order(StringComparer.Ordinal);
}
