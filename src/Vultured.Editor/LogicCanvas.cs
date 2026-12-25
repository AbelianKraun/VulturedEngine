using System.Numerics;
using System.Text.Json.Nodes;
using ImGuiNET;
using Vultured.Logic;

namespace Vultured.Editor;

/// <summary>The boxes and arrows of the Logic graph window.</summary>
internal sealed partial class EditorApp
{
    /// <summary>Where a tree node has the dot its children hang from.</summary>
    private static readonly Vector2 LowerPort = new(0, NodeCanvas.BoxSize.Y / 2);

    private readonly NodeCanvas _logicCanvas = new();
    /// <summary>The machine that is open, by the path of the state it is in.</summary>
    private string _logicPath = "";
    // What is selected: a state, a transition or a tree node.
    private string? _logicState;
    private int? _logicArrow;
    private int? _logicNode;
    private (string? State, int Node, bool Held)? _logicLink;
    private (string? State, int Node, Vector2 Start, Vector2 Pointer)? _logicDrag;
    private Vector2 _logicMenuAt;
    /// <summary>Whether the menu is for the box of any state, and the tree node that a node added with it goes below.</summary>
    private bool _logicMenuAny;
    private int? _logicMenuParent;

    private void ShowLogicMachine(string path)
    {
        (_logicPath, _logicState, _logicArrow, _logicNode, _logicLink) = (path, null, null, null, null);
        _logicCanvas.FrameNext = true;
    }

    /// <summary>Lets go of what an undo, another file or the game took away.</summary>
    private void ForgetMissingSelection(LogicGraph graph)
    {
        if (graph is BehaviourTreeGraph tree)
        {
            if (_logicPath.Length > 0 || _logicState is not null) ShowLogicMachine("");
            if (_logicNode is { } id && tree.Find(id) is null) _logicNode = null;
            if (_logicLink is { } link && tree.Find(link.Node) is null) _logicLink = null;
            return;
        }
        if (LogicGraphEditing.Machine((StateMachineGraph)graph, _logicPath) is null) ShowLogicMachine("");
        var machine = LogicGraphEditing.Machine((StateMachineGraph)graph, _logicPath)!;
        _logicNode = null;
        if (_logicState is { } name && machine.States.All(state => state.Name != name)) _logicState = null;
        if (_logicArrow >= machine.Transitions.Length) _logicArrow = null;
    }

    /// <summary>The steps from the outermost machine to the open one, each of them a way back.</summary>
    private void DrawLogicPath()
    {
        var steps = _logicPath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (EditorWidgets.TextButton("States##root", steps.Length == 0 ? EditorPalette.Color(Palette.Text) : Accent, "Show the outermost machine") && steps.Length > 0) ShowLogicMachine("");
        for (var index = 0; index < steps.Length; index++)
        {
            ImGui.SameLine();
            ImGui.TextColored(Muted, "/");
            ImGui.SameLine();
            var last = index == steps.Length - 1;
            if (EditorWidgets.TextButton($"{steps[index]}##{index}", last ? EditorPalette.Color(Palette.Text) : Accent, "Show this machine") && !last)
                ShowLogicMachine(string.Join('/', steps[..(index + 1)]));
        }
    }

    private void DrawMachineCanvas(StateMachineGraph graph, StateMachineExecutor? live, bool editable)
    {
        if (LogicGraphEditing.Machine(graph, _logicPath) is not { } machine) return;
        var canvas = _logicCanvas;
        canvas.Begin(Palette, machine.States.Select(state => state.Position).Append(machine.AnyPosition));
        var places = machine.States.ToDictionary(state => state.Name, state => state.Position, StringComparer.Ordinal);
        var drawn = new Dictionary<(string? From, string To), int>();
        NodeArrow[] arrows = [.. machine.Transitions.Select(transition =>
        {
            var to = transition.To.Split('/')[0];
            var count = drawn[(transition.From, to)] = drawn.GetValueOrDefault((transition.From, to)) + 1;
            return NodeCanvas.Between(transition.From is null ? machine.AnyPosition : places[transition.From], places[to], transition.From == to, count);
        })];
        var over = canvas.Hovered ? Array.FindLast(machine.States, state => NodeCanvas.Within(state.Position, canvas.Pointer)) : null;
        var overAny = canvas.Hovered && over is null && NodeCanvas.Within(machine.AnyPosition, canvas.Pointer);
        var overArrow = canvas.Hovered && over is null && !overAny ? canvas.ArrowAt(arrows) : null;
        if (canvas.Hovered) PressMachine(machine, over, overAny, overArrow, editable);
        canvas.Pan();
        if (_logicDrag is { } drag)
        {
            if (!canvas.Held) _logicDrag = null;
            else if (editable && canvas.DraggedFrom(drag.Pointer) is { } way)
            {
                var place = Vector2.Round(drag.Start + way);
                if (drag.State is null) ChangeStates(now => LogicGraphEditing.With(now, _logicPath, item => item with { AnyPosition = place }));
                else ChangeStates(now => LogicGraphEditing.ChangeState(now, _logicPath, drag.State, state => state with { Position = place }));
            }
        }
        if (_logicLink is { Held: true } link && !canvas.Held)
        {
            _logicLink = null;
            if (over is not null) ConnectStates(link.State, over.Name);
        }
        HandleLogicKeys(editable);

        var draw = canvas.BeginDraw();
        for (var number = 0; number < arrows.Length; number++)
            canvas.DrawArrow(draw, arrows[number], ImGui.GetColorU32(number == _logicArrow ? Accent : number == overArrow ? EditorPalette.Color(Palette.Text) : Muted), number == _logicArrow ? 2.5f : 1.5f);
        if (_logicLink is { } drawing)
            canvas.DrawArrow(draw, new(drawing.State is { } from ? places.GetValueOrDefault(from, canvas.Pointer) : machine.AnyPosition, canvas.Pointer), ImGui.GetColorU32(Accent), 2);
        canvas.DrawBox(draw, new(machine.AnyPosition, "Any state") { Round = true, Hovered = overAny, Port = editable ? NodeCanvas.RightPort : null });
        var start = machine.States.FirstOrDefault(state => state.Name == machine.Entry) ?? machine.States.FirstOrDefault();
        foreach (var state in machine.States)
            canvas.DrawBox(draw, new(state.Position, state.Name)
            {
                Detail = StateDetail(state), Selected = state.Name == _logicState, Hovered = state == over, Marked = state == start, Stacked = state.Machine is not null, Round = state.History != StateHistory.None,
                Edge = live?.StateOf(LogicGraphEditing.Into(_logicPath, state.Name)) == LogicNodeState.Running ? EditorPalette.Green : null,
                Port = editable && state.History == StateHistory.None ? NodeCanvas.RightPort : null,
            });
        draw.PopClipRect();

        if (overArrow is { } tip && !ImGui.IsPopupOpen("Logic"))
            EditorWidgets.SetTooltip($"{machine.Transitions[tip].From ?? "Any state"} to {machine.Transitions[tip].To}\n{Describe(machine.Transitions[tip])}");
        DrawMachineMenu(machine);
    }

    private string StateDetail(LogicState state) => state switch
    {
        { History: StateHistory.Shallow } => "Last state",
        { History: StateHistory.Deep } => "Last state, all the way in",
        { Machine: { } inner } => $"{inner.States.Length} states",
        { Final: true } => "Ends the machine",
        { Update: [var first, ..] } => state.Update.Length > 1 ? $"{LabelOf(first)} and {state.Update.Length - 1} more" : LabelOf(first),
        _ => "No update task",
    };

    /// <summary>What a task or a condition is called in the editor.</summary>
    private string LabelOf(GraphPart part) => LogicProblems.Find(_logicTypes, part.Type)?.Label ?? part.ShortType;

    private string Describe(LogicTransition transition)
    {
        var parts = new List<string>();
        if (transition.Event is { } heard) parts.Add($"on the event {heard}");
        if (transition.Outcome != StateOutcome.Any) parts.Add($"when it is {ComponentEditing.FieldLabel(transition.Outcome.ToString()).ToLowerInvariant()}");
        if (transition.After > 0) parts.Add(FormattableString.Invariant($"after {transition.After:0.##} s"));
        parts.AddRange(transition.Conditions.Select(condition => (condition.Not ? "not " : "") + LabelOf(condition)));
        return parts.Count == 0 ? "At once" : string.Join(", ", parts);
    }

    private void PressMachine(LogicMachine machine, LogicState? over, bool any, int? arrow, bool editable)
    {
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Middle)) _logicCanvas.StartPan();
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            (_logicLink, _logicState, _logicArrow, _logicMenuAt, _logicMenuAny) = (null, over?.Name, arrow, _logicCanvas.Pointer, any);
            if (editable) ImGui.OpenPopup("Logic");
        }
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left)) return;
        if (_logicLink is { Held: false } link)
        {
            _logicLink = null;
            if (over is not null) ConnectStates(link.State, over.Name);
            return;
        }
        (_logicState, _logicArrow) = (over?.Name, arrow);
        if (over is null && !any)
        {
            if (arrow is null) _logicCanvas.StartPan();
            return;
        }
        var position = over?.Position ?? machine.AnyPosition;
        if (editable && over?.History is null or StateHistory.None && NodeCanvas.OnPort(position, NodeCanvas.RightPort, _logicCanvas.Pointer))
        {
            _logicLink = (over?.Name, 0, true);
            return;
        }
        if (over?.Machine is not null && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)) ShowLogicMachine(LogicGraphEditing.Into(_logicPath, over.Name));
        else _logicDrag = (over?.Name, 0, position, ImGui.GetIO().MousePos);
    }

    private void DrawMachineMenu(LogicMachine machine)
    {
        if (!EditorWidgets.BeginPopup("Logic")) return;
        var selected = Array.Find(machine.States, state => state.Name == _logicState);
        if (selected is not null || _logicMenuAny)
        {
            if (selected is not { History: not StateHistory.None } && ImGui.MenuItem("Add transition")) _logicLink = (selected?.Name, 0, false);
            if (selected is not null)
            {
                if (ImGui.MenuItem("Start here", "", selected.Name == machine.Entry)) ChangeStates(now => LogicGraphEditing.With(now, _logicPath, item => item with { Entry = selected.Name }));
                if (selected.Machine is not null && ImGui.MenuItem("Open machine")) ShowLogicMachine(LogicGraphEditing.Into(_logicPath, selected.Name));
                if (ImGui.MenuItem("Duplicate")) AddLogicState(selected with { Position = selected.Position + new Vector2(24, 60) });
                ImGui.Separator();
                if (ImGui.MenuItem("Remove", "Del")) DeleteLogic();
            }
        }
        else if (_logicArrow is not null)
        {
            if (ImGui.MenuItem("Remove transition", "Del")) DeleteLogic();
        }
        else
        {
            if (ImGui.MenuItem("Add state")) AddLogicState(new("State") { Position = _logicMenuAt });
            if (ImGui.MenuItem("Add nested machine")) AddLogicState(new("Machine") { Position = _logicMenuAt, Machine = new() { States = [new("State") { Position = new(200, 0) }] } });
            if (ImGui.MenuItem("Add final state")) AddLogicState(new("End") { Position = _logicMenuAt, Final = true });
            if (ImGui.MenuItem("Add history state")) AddLogicState(new("History") { Position = _logicMenuAt, History = StateHistory.Shallow });
        }
        ImGui.EndPopup();
    }

    private void AddLogicState(LogicState state)
    {
        string? name = null;
        ChangeStates(now => LogicGraphEditing.AddState(now, _logicPath, state, out name));
        (_logicState, _logicArrow) = (name, null);
    }

    private void ConnectStates(string? from, string to)
    {
        int? number = null;
        ChangeStates(now =>
        {
            now = LogicGraphEditing.AddTransition(now, _logicPath, from, to, out var added);
            number = added;
            return now;
        });
        (_logicState, _logicArrow) = (null, number);
    }

    private void DeleteLogic()
    {
        if (_logicState is { } state) ChangeStates(now => LogicGraphEditing.RemoveState(now, _logicPath, state));
        else if (_logicNode is { } id) ChangeTree(now => LogicGraphEditing.RemoveNode(now, id));
        else if (_logicArrow is { } arrow && _logic!.Graph is BehaviourTreeGraph) ChangeTree(now => LogicGraphEditing.Disconnect(now, arrow));
        else if (_logicArrow is { } number) ChangeStates(now => LogicGraphEditing.RemoveTransition(now, _logicPath, number));
        (_logicState, _logicArrow, _logicNode) = (null, null, null);
    }

    private void HandleLogicKeys(bool editable)
    {
        if (!_logicFocused || ImGui.GetIO().WantTextInput) return;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape)) _logicLink = null;
        if (editable && ImGui.IsKeyPressed(ImGuiKey.Delete)) DeleteLogic();
    }

    /// <summary>A behaviour tree from the top down. <see cref="_logicArrow"/> is the child that a selected line leads to.</summary>
    private void DrawTreeCanvas(BehaviourTreeGraph tree, BehaviourTreeExecutor? live, bool editable)
    {
        var canvas = _logicCanvas;
        canvas.Begin(Palette, tree.Nodes.Select(node => node.Position));
        var lines = tree.Nodes.SelectMany(node => node.Children.Select(child => (Child: child, Arrow: new NodeArrow(node.Position + LowerPort, tree.Find(child)!.Position - LowerPort)))).ToArray();
        var over = canvas.Hovered ? Array.FindLast(tree.Nodes, node => NodeCanvas.Within(node.Position, canvas.Pointer) || HasPort(node) && NodeCanvas.OnPort(node.Position, LowerPort, canvas.Pointer)) : null;
        var overLine = canvas.Hovered && over is null && canvas.ArrowAt([.. lines.Select(line => line.Arrow)]) is { } index ? lines[index].Child : (int?)null;
        if (canvas.Hovered) PressTree(over, overLine, editable);
        canvas.Pan();
        if (_logicDrag is { } drag)
        {
            if (!canvas.Held) _logicDrag = null;
            else if (editable && canvas.DraggedFrom(drag.Pointer) is { } way) ChangeTree(now => LogicGraphEditing.MoveNode(now, drag.Node, Vector2.Round(drag.Start + way)));
        }
        if (_logicLink is { Held: true } link && !canvas.Held)
        {
            _logicLink = null;
            if (over is not null && over.Id != link.Node) ChangeTree(now => LogicGraphEditing.Connect(now, link.Node, over.Id));
            else if (over is null && canvas.Hovered)
            {
                // Let go over nothing: the menu adds the node to put there.
                (_logicMenuAt, _logicMenuParent, _logicNode, _logicArrow) = (canvas.Pointer + LowerPort, link.Node, null, null);
                ImGui.OpenPopup("Logic");
            }
        }
        HandleLogicKeys(editable);

        var draw = canvas.BeginDraw();
        foreach (var (child, arrow) in lines)
        {
            var state = live?.StateOf(child) ?? LogicNodeState.Idle;
            canvas.DrawArrow(draw, arrow, ImGui.GetColorU32(state == LogicNodeState.Running ? EditorPalette.Green : child == _logicArrow ? Accent : child == overLine ? EditorPalette.Color(Palette.Text) : Muted),
                state == LogicNodeState.Running || child == _logicArrow ? 2.5f : 1.5f);
        }
        if (_logicLink is { } drawing && tree.Find(drawing.Node) is { } from) canvas.DrawArrow(draw, new(from.Position + LowerPort, canvas.Pointer), ImGui.GetColorU32(Accent), 2);
        var reached = LogicGraphEditing.Reached(tree);
        foreach (var node in tree.Nodes)
        {
            var state = live?.StateOf(node.Id) ?? LogicNodeState.Idle;
            canvas.DrawBox(draw, new(node.Position, TitleOf(node))
            {
                Detail = state is LogicNodeState.Idle or LogicNodeState.Running ? reached.Contains(node.Id) ? DetailOf(node) : "Not in the tree" : NodeStateText(state),
                Selected = node.Id == _logicNode, Hovered = node == over, Marked = node.Id == tree.Root, Round = TreeNode.IsDecorator(node.Kind),
                Edge = StateColor(state), Port = editable && HasPort(node) ? LowerPort : null,
            });
        }
        draw.PopClipRect();
        DrawTreeMenu(tree);
    }

    private static bool HasPort(TreeNode node) => node.Kind != TreeNodeKind.Task;

    private static Vector4? StateColor(LogicNodeState state) => state switch
    {
        LogicNodeState.Running => EditorPalette.Green,
        LogicNodeState.Succeeded => EditorPalette.Green with { W = .45f },
        LogicNodeState.Failed => EditorPalette.Red,
        LogicNodeState.Aborted => EditorPalette.Red with { W = .45f },
        _ => null,
    };

    private static string NodeStateText(LogicNodeState state) => state == LogicNodeState.Aborted ? "Broken off" : state.ToString();

    private string TitleOf(TreeNode node) => node.Name is { Length: > 0 } name ? name : node.Task is { } task ? LabelOf(task) : ComponentEditing.FieldLabel(node.Kind.ToString());

    private string? DetailOf(TreeNode node)
    {
        var detail = node.Kind switch
        {
            TreeNodeKind.Guard => node.Conditions.Length == 0 ? "No condition" : string.Join(", ", node.Conditions.Select(part => $"{(part.Not ? "not " : "")}{PartSummary(part)}")),
            TreeNodeKind.Cooldown or TreeNodeKind.TimeLimit => FormattableString.Invariant($"{node.Seconds:0.##} s"),
            TreeNodeKind.Repeat => $"{(node.Count > 0 ? $"{node.Count} times" : "For ever")}{(node.Until == TreeUntil.Never ? "" : $", until {node.Until.ToString().ToLowerInvariant()}")}",
            TreeNodeKind.Parallel => node.Parallel == TreeParallel.All ? "All succeed" : "One succeeds",
            TreeNodeKind.Task => node.Task is { } task ? PartSummary(task, node.Name is { Length: > 0 }) : "Choose a task",
            _ => null,
        };
        return detail ?? (node.Name is { Length: > 0 } ? ComponentEditing.FieldLabel(node.Kind.ToString()) : null);
    }

    /// <summary>A part in a few words: its label, and the first fields that say more than their defaults.</summary>
    private string? PartSummary(GraphPart part, bool label = true)
    {
        var values = (part.Fields ?? []).Select(entry => entry.Value switch
        {
            JsonValue value => value.ToString(),
            JsonObject asset when asset["asset"] is JsonValue key => Path.GetFileNameWithoutExtension(key.ToString()),
            _ => "",
        }).Where(value => value.Length > 0).Take(2);
        var said = string.Join(" ", values);
        return !label ? said.Length > 0 ? said : null : said.Length > 0 ? $"{LabelOf(part)}: {said}" : LabelOf(part);
    }

    private void PressTree(TreeNode? over, int? line, bool editable)
    {
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Middle)) _logicCanvas.StartPan();
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            (_logicLink, _logicNode, _logicArrow, _logicMenuAt, _logicMenuParent) = (null, over?.Id, line, _logicCanvas.Pointer, null);
            if (editable) ImGui.OpenPopup("Logic");
        }
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left)) return;
        if (over is not null && editable && HasPort(over) && NodeCanvas.OnPort(over.Position, LowerPort, _logicCanvas.Pointer))
        {
            _logicLink = (null, over.Id, true);
            return;
        }
        (_logicNode, _logicArrow) = (over?.Id, line);
        if (over is not null) _logicDrag = (null, over.Id, over.Position, ImGui.GetIO().MousePos);
        else if (line is null) _logicCanvas.StartPan();
    }

    private void DrawTreeMenu(BehaviourTreeGraph tree)
    {
        if (!EditorWidgets.BeginPopup("Logic")) return;
        if (_logicNode is { } id && tree.Find(id) is { } node)
        {
            if (HasPort(node) && ImGui.BeginMenu("Add below"))
            {
                // To the right of what is there, so that it runs last.
                var right = node.Children.Select(child => tree.Find(child)!.Position.X + NodeCanvas.BoxSize.X + 24).DefaultIfEmpty(node.Position.X).Max();
                TreeNodeItems(id, new(right, node.Position.Y + NodeCanvas.BoxSize.Y + 44));
                ImGui.EndMenu();
            }
            if (ImGui.MenuItem("Make it the root", "", id == tree.Root, LogicGraphEditing.ParentOf(tree, id) is null)) ChangeTree(now => now with { Root = id });
            if (ImGui.MenuItem("Take out of its parent", "", false, LogicGraphEditing.ParentOf(tree, id) is not null)) ChangeTree(now => LogicGraphEditing.Disconnect(now, id));
            if (ImGui.MenuItem("Duplicate")) AddTreeNode(node with { Position = node.Position + new Vector2(24, 60) }, null);
            ImGui.Separator();
            if (ImGui.MenuItem("Remove", "Del")) DeleteLogic();
        }
        else if (_logicArrow is not null)
        {
            if (ImGui.MenuItem("Remove connection", "Del")) DeleteLogic();
        }
        else TreeNodeItems(_logicMenuParent, _logicMenuAt);
        ImGui.EndPopup();
    }

    private void TreeNodeItems(int? parent, Vector2 position)
    {
        foreach (var kind in LogicGraphEditing.KindsLike(TreeNodeKind.Sequence)) Kind(kind);
        if (ImGui.BeginMenu("Decorator"))
        {
            foreach (var kind in LogicGraphEditing.KindsLike(TreeNodeKind.Guard)) Kind(kind);
            ImGui.EndMenu();
        }
        ImGui.Separator();
        if (PickPart(condition: false) is { } task) AddTreeNode(new(0, TreeNodeKind.Task) { Task = task, Position = position }, parent);

        void Kind(TreeNodeKind kind)
        {
            if (ImGui.MenuItem(ComponentEditing.FieldLabel(kind.ToString())))
                AddTreeNode(new(0, kind) { Position = position, Seconds = kind is TreeNodeKind.Cooldown or TreeNodeKind.TimeLimit ? 1 : 0, Abort = kind == TreeNodeKind.Guard ? TreeAbort.Both : default }, parent);
        }
    }

    /// <summary>Menus with the task or condition classes by category. The one that was clicked, or null.</summary>
    private GraphPart? PickPart(bool condition)
    {
        GraphPart? picked = null;
        foreach (var group in _logicTypes.Where(type => type.IsCondition == condition).GroupBy(type => type.Category).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            if (!ImGui.BeginMenu(group.Key)) continue;
            foreach (var type in group.OrderBy(type => type.Label, StringComparer.Ordinal))
            {
                if (ImGui.MenuItem($"{type.Label}##{type.Type}")) picked = new(type.Type);
                if (type.Description.Length > 0) EditorWidgets.SetItemTooltip(type.Description);
            }
            ImGui.EndMenu();
        }
        return picked;
    }

    private void AddTreeNode(TreeNode node, int? parent)
    {
        int? id = null;
        ChangeTree(now =>
        {
            now = LogicGraphEditing.AddNode(now, node, parent, out var added);
            id = added;
            return now;
        });
        (_logicNode, _logicArrow) = (id, null);
    }
}
