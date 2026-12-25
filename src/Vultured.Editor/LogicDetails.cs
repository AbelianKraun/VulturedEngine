using System.Text.Json;
using System.Text.Json.Nodes;
using ImGuiNET;
using Vultured.Logic;

namespace Vultured.Editor;

/// <summary>The right side of the Logic graph window: what is selected with its tasks and conditions. Also the fields of the two components.</summary>
internal sealed partial class EditorApp
{
    private void DrawLogicDetails(LogicGraph graph)
    {
        if (graph is BehaviourTreeGraph tree)
        {
            if (_logicNode is { } id && tree.Find(id) is { } node) DrawTreeNode(tree, node);
            else EditorWidgets.EmptyState("Select a node to edit it.");
        }
        else
        {
            var machine = LogicGraphEditing.Machine((StateMachineGraph)graph, _logicPath)!;
            if (Array.Find(machine.States, state => state.Name == _logicState) is { } state) DrawLogicState(machine, state);
            else if (_logicArrow is { } number && number < machine.Transitions.Length) DrawLogicTransition(machine, number);
            else EditorWidgets.EmptyState("Select a state or a transition to edit it.");
        }
        DrawLogicProblems(graph);
    }

    private void DrawLogicProblems(LogicGraph graph)
    {
        if (_logicProblems is not { } known || known.Graph != graph || known.Types != KnownLogicTypes)
            _logicProblems = known = (graph, KnownLogicTypes, [.. LogicProblems.Check(graph, KnownLogicTypes)]);
        if (known.Problems.Length == 0) return;
        EditorWidgets.Section(EditorIcon.TriangleAlert, "Will not work");
        foreach (var problem in known.Problems) PlainText(Muted, problem.ToString());
    }

    private void DrawTreeNode(BehaviourTreeGraph tree, TreeNode node)
    {
        ImGui.PushID(node.Id);
        EditorWidgets.Section(EditorIcon.GitBranch, TitleOf(node));
        _textField.Field("Name", node.Name ?? "", typed => Edit(now => now with { Name = typed.Trim() is { Length: > 0 } kept ? kept : null }));
        if (node.Kind != TreeNodeKind.Task)
        {
            var kind = node.Kind;
            if (EnumChoice("Kind", ref kind, LogicGraphEditing.KindsLike(node.Kind))) ChangeTree(now => LogicGraphEditing.ChangeKind(now, node.Id, kind));
        }
        switch (node.Kind)
        {
            case TreeNodeKind.Parallel:
                var parallel = node.Parallel;
                if (EnumChoice("Succeeds with", ref parallel)) Edit(now => now with { Parallel = parallel });
                break;
            case TreeNodeKind.Repeat:
                var count = node.Count;
                if (EditorWidgets.DragInt("Times (0 for ever)", ref count, 0.1f)) Edit(now => now with { Count = Math.Max(0, count) });
                var until = node.Until;
                if (EnumChoice("Until", ref until)) Edit(now => now with { Until = until });
                break;
            case TreeNodeKind.Cooldown or TreeNodeKind.TimeLimit:
                var seconds = node.Seconds;
                if (EditorWidgets.DragFloat("Seconds", ref seconds, 0.05f, 0, 3600)) Edit(now => now with { Seconds = MathF.Max(0, seconds) });
                break;
            case TreeNodeKind.Guard:
                var abort = node.Abort;
                if (EnumChoice("Breaks off", ref abort)) Edit(now => now with { Abort = abort });
                ImGui.SetItemTooltip("Self ends the node below once the conditions no longer hold.\nLower priority ends the later nodes of the selector around it once they begin to hold.");
                DrawParts("Conditions", node.Conditions, true, parts => Edit(now => now with { Conditions = parts }));
                break;
            case TreeNodeKind.Task:
                DrawTaskChoice(node.Task, task => Edit(now => now with { Task = task }));
                if (node.Task is { } part) DrawPartFields(part, changed => Edit(now => now with { Task = changed }));
                break;
        }
        ImGui.PopID();

        void Edit(Func<TreeNode, TreeNode> change) => ChangeTree(now => LogicGraphEditing.ChangeNode(now, node.Id, change));
    }

    private void DrawLogicState(LogicMachine machine, LogicState state)
    {
        var path = _logicPath;
        ImGui.PushID(LogicGraphEditing.Into(path, state.Name));
        EditorWidgets.Section(EditorIcon.CircleDot, state.Name);
        _textField.Field("Name", state.Name, typed => RenameLogicState(path, state.Name, typed.Trim()));
        if (state.History != StateHistory.None)
        {
            var history = state.History;
            if (EnumChoice("Goes back", ref history, [StateHistory.Shallow, StateHistory.Deep])) Edit(now => now with { History = history });
            ImGui.SetItemTooltip("Shallow goes to the state of this machine that was active last; deep also to the ones inside it.");
            ImGui.PopID();
            return;
        }
        var final = state.Final;
        if (EditorWidgets.CheckProperty("Ends the machine", ref final)) Edit(now => now with { Final = final });
        if (state.Machine is null)
        {
            if (EditorWidgets.Action("Put states inside")) Edit(now => now with { Machine = new() { States = [new("State") { Position = new(200, 0) }] } });
        }
        else
        {
            if (EditorWidgets.Action("Open machine")) ShowLogicMachine(LogicGraphEditing.Into(_logicPath, state.Name));
            ImGui.SameLine();
            if (EditorWidgets.Action("Remove machine", EditorTone.Danger)) ChangeStates(now => LogicGraphEditing.RemoveMachine(now, path, state.Name));
        }
        DrawParts("When it begins", state.Enter, false, parts => Edit(now => now with { Enter = parts }));
        DrawParts("While it is active", state.Update, false, parts => Edit(now => now with { Update = parts }));
        DrawParts("When it ends", state.Exit, false, parts => Edit(now => now with { Exit = parts }));
        EditorWidgets.Section(EditorIcon.ArrowRightFromLine, "Transitions");
        for (var number = 0; number < machine.Transitions.Length; number++)
            if (machine.Transitions[number] is { } transition && transition.From == state.Name
                && EditorWidgets.SelectionRow($"{transition.To}: {Describe(transition)}###transition{number}")) (_logicState, _logicArrow) = (null, number);
        ImGui.PopID();

        void Edit(Func<LogicState, LogicState> change) => ChangeStates(now => LogicGraphEditing.ChangeState(now, path, state.Name, change));
    }

    /// <summary>Renames a state, and what the canvas holds of it follows. A name that is refused leaves everything as it was.</summary>
    private void RenameLogicState(string path, string name, string next)
    {
        ChangeStates(now => LogicGraphEditing.RenameState(now, path, name, next));
        if (path != _logicPath || _logic?.Graph is not StateMachineGraph graph || LogicGraphEditing.Machine(graph, path)?.States.Any(state => state.Name == name) != false) return;
        if (_logicState == name) _logicState = next;
        if (_logicDrag is { } drag && drag.State == name) _logicDrag = drag with { State = next };
        if (_logicLink is { } link && link.State == name) _logicLink = link with { State = next };
    }

    private void DrawLogicTransition(LogicMachine machine, int number)
    {
        var (transition, path) = (machine.Transitions[number], _logicPath);
        ImGui.PushID($"{path}/{number}");
        EditorWidgets.Section(EditorIcon.ArrowRightFromLine, $"{transition.From ?? "Any state"} to {transition.To}");
        string? to = transition.To;
        if (NameCombo("To", null, ref to, LogicGraphEditing.Paths(machine))) Edit(now => now with { To = to! });
        _textField.Field("On event", transition.Event ?? "", typed => Edit(now => now with { Event = typed.Trim() is { Length: > 0 } kept ? kept : null }));
        var outcome = transition.Outcome;
        if (EnumChoice("When the state is", ref outcome)) Edit(now => now with { Outcome = outcome });
        var after = transition.After;
        if (EditorWidgets.DragFloat("After (s)", ref after, 0.05f, 0, 3600)) Edit(now => now with { After = MathF.Max(0, after) });
        if (transition.From is null)
        {
            var self = transition.ToSelf;
            if (EditorWidgets.CheckProperty("Also from the same state", ref self)) Edit(now => now with { ToSelf = self });
        }
        DrawParts("Conditions", transition.Conditions, true, parts => Edit(now => now with { Conditions = parts }));
        if (EditorWidgets.IconButton(EditorIcon.ChevronUp, "Move up: try it earlier", LogicGraphEditing.CanMove(machine, number, earlier: true))) Move(earlier: true);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.ChevronDown, "Move down: try it later", LogicGraphEditing.CanMove(machine, number, earlier: false))) Move(earlier: false);
        ImGui.SameLine();
        if (EditorWidgets.Action("Remove transition", EditorTone.Danger)) DeleteLogic();
        ImGui.PopID();

        void Edit(Func<LogicTransition, LogicTransition> change) => ChangeStates(now => LogicGraphEditing.ChangeTransition(now, path, number, change));

        void Move(bool earlier) => ChangeStates(now =>
        {
            now = LogicGraphEditing.MoveTransition(now, _logicPath, number, earlier, out var moved);
            _logicArrow = moved;
            return now;
        });
    }

    /// <summary>A list of tasks or conditions.</summary>
    private void DrawParts(string label, GraphPart[] parts, bool condition, Action<GraphPart[]> store)
    {
        ImGui.PushID(label);
        EditorWidgets.Section(condition ? EditorIcon.Filter : EditorIcon.List, label);
        for (var index = 0; index < parts.Length; index++)
        {
            var (place, part) = (index, parts[index]);
            ImGui.PushID(index);
            var open = EditorWidgets.TreeSection(condition ? EditorIcon.CircleDashed : EditorIcon.Zap, $"{(part.Not ? "Not " : "")}{PartSummary(part)}###part");
            if (EditorWidgets.BeginPopupContextItem("Part"))
            {
                if (ImGui.MenuItem("Move up", "", false, place > 0)) store([.. parts[..(place - 1)], part, parts[place - 1], .. parts[(place + 1)..]]);
                if (ImGui.MenuItem("Remove")) store([.. parts[..place], .. parts[(place + 1)..]]);
                ImGui.EndPopup();
            }
            if (open)
            {
                if (condition)
                {
                    var not = part.Not;
                    if (EditorWidgets.CheckProperty("Not", ref not)) Replace(part with { Not = not });
                }
                DrawPartFields(part, Replace);
                if (EditorWidgets.Action("Remove", EditorTone.Danger)) store([.. parts[..place], .. parts[(place + 1)..]]);
                ImGui.TreePop();
            }
            ImGui.PopID();

            void Replace(GraphPart changed) => store([.. parts[..place], changed, .. parts[(place + 1)..]]);
        }
        if (EditorWidgets.Action(condition ? "Add condition" : "Add task")) ImGui.OpenPopup("Add part");
        if (EditorWidgets.BeginPopup("Add part"))
        {
            if (PickPart(condition) is { } added) store([.. parts, added]);
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    private void DrawTaskChoice(GraphPart? task, Action<GraphPart> store)
    {
        EditorWidgets.PropertyValue("Task");
        if (EditorWidgets.Action($"{(task is null ? "Choose a task" : LabelOf(task))}##task")) ImGui.OpenPopup("Task");
        if (!EditorWidgets.BeginPopup("Task")) return;
        if (PickPart(condition: false) is { } picked) store(picked);
        ImGui.EndPopup();
    }

    /// <summary>The script fields of a task or a condition.</summary>
    private void DrawPartFields(GraphPart part, Action<GraphPart> store)
    {
        if (LogicProblems.Find(_logicTypes, part.Type) is not { } type)
        {
            if (KnownLogicTypes is null) PlainText(Muted, $"The fields of {part.ShortType} show when the scripts have compiled.");
            else PlainText(EditorPalette.Red, $"The project has no class {part.Type}.");
            return;
        }
        if (type.Description.Length > 0) PlainText(Muted, type.Description);
        foreach (var field in type.Fields.Where(field => !field.Hidden))
        {
            if (field.Header is { } header) EditorWidgets.Section(EditorIcon.List, header);
            ImGui.PushID(field.Name);
            var label = ComponentEditing.FieldLabel(field.Name);
            JsonNode? current;
            try { current = part.Fields?[field.Name] is { } saved ? field.Parse(saved, entered: false) : field.Initial; }
            catch (ArgumentException) { current = field.Initial; }
            if (field.BlackboardKey is { } allowed)
            {
                var key = (string?)current is { Length: > 0 } named ? named : null;
                if (NameCombo(label, "None", ref key, _logic?.Graph.Blackboard.Where(entry => allowed.Length == 0 || allowed.Contains(entry.Type)).Select(entry => entry.Name) ?? [])) Store(key ?? "");
            }
            else if (field.Kind == ScriptFieldKind.Node)
            {
                EditorWidgets.PropertyValue(label);
                ImGui.TextColored(Muted, "Scenes share the graph: use the blackboard");
            }
            else if (EditScriptValue(_editScene.Root, field, label, current, out var value)) Store(value);
            if (field.Tooltip is { } tooltip) EditorWidgets.SetItemTooltip(tooltip);
            ImGui.PopID();

            void Store(JsonNode? value) => Try(() => store(LogicGraphEditing.SetField(part, field, value)));
        }
        if (part.Type == typeof(RunGraph).FullName && part.Fields?[nameof(RunGraph.Graph)] is { } graph && ScriptValue.Read(ScriptFieldKind.Asset, graph) is string { Length: > 0 } inner && EditorWidgets.Action("Open this graph")) Try(() => OpenLogic(inner));
    }

    private static bool EnumChoice<T>(string label, ref T value, IEnumerable<T>? choices = null) where T : struct, Enum
    {
        if (!EditorWidgets.BeginCombo(label, ComponentEditing.FieldLabel(value.ToString()))) return false;
        var before = value;
        foreach (var choice in choices ?? Enum.GetValues<T>())
            if (EditorWidgets.SelectionRow(ComponentEditing.FieldLabel(choice.ToString()), choice.Equals(before))) value = choice;
        ImGui.EndCombo();
        return !value.Equals(before);
    }

    /// <summary>The file and the start values of the State machine and Behaviour tree components.</summary>
    private bool DrawLogicField(Node node, ComponentType type, string name, JsonObject settings)
    {
        var tree = type.Name == "behaviourTree";
        var key = settings["graph"]?.GetValue<string>();
        if (name == "graph")
        {
            if (PickAsset("Graph", "None", ref key, _assetFiles.Where(asset => ProjectAssets.IsGraph(asset) && asset.EndsWith(BehaviourTreeGraph.Extension, StringComparison.OrdinalIgnoreCase) == tree))) settings[name] = key;
            if (key is not null && ProjectAssets.IsGraph(key) && EditorWidgets.Action("Open the graph")) Try(() => OpenLogic(key));
            return true;
        }
        if (name != "values") return false;
        if (key is null || !ProjectAssets.IsGraph(key) || !_assetFiles.Contains(key)) return true;
        LogicGraph graph;
        // The Problems list names a file that is damaged.
        try { graph = _assets.ReadGraph(key); }
        catch (Exception error) when (error is IOException or InvalidDataException) { return true; }
        if (graph.Blackboard.Length == 0 || !EditorWidgets.TreeSection(EditorIcon.SlidersVertical, "Blackboard###values")) return true;
        var values = settings[name] as JsonObject;
        foreach (var entry in graph.Blackboard)
        {
            ImGui.PushID(entry.Name);
            var field = ValueField(entry.Name, entry.Type);
            var saved = values?.ContainsKey(entry.Name) == true;
            JsonNode? current;
            try { current = saved ? BlackboardEntry.Check(entry.Name, entry.Type, values![entry.Name]) : entry.Default ?? field.Initial; }
            catch (ArgumentException) { current = field.Initial; }
            if (EditScriptValue(node, field, entry.Name, current, out var value)) Store(value);
            // As with script fields, a dot marks a value that the object saves.
            if (saved)
                ImGui.GetWindowDrawList().AddCircleFilled(new(ImGui.GetItemRectMin().X - 5 * Scale, (ImGui.GetItemRectMin().Y + ImGui.GetItemRectMax().Y) / 2), 2 * Scale, ImGui.GetColorU32(Accent));
            if (entry.Note is { } note) EditorWidgets.SetItemTooltip(note);
            if (EditorWidgets.BeginPopupContextItem("Value"))
            {
                if (ImGui.MenuItem("Use the graph's value", "", false, saved)) Store(null);
                ImGui.EndPopup();
            }
            ImGui.PopID();

            void Store(JsonNode? next)
            {
                var changed = (settings["values"] as JsonObject)?.DeepClone().AsObject() ?? [];
                if (next is null) changed.Remove(entry.Name);
                else changed[entry.Name] = next.DeepClone();
                settings["values"] = changed.Count == 0 ? null : changed;
            }
        }
        ImGui.TreePop();
        return true;
    }
}
