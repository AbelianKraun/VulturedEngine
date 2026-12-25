using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>The boxes and arrows of the Animator window.</summary>
internal sealed partial class EditorApp
{
    private readonly NodeCanvas _animatorCanvas = new();
    /// <summary>The state an arrow is being drawn from, null inside for any state. Held is while the pointer drags it.</summary>
    private (string? From, bool Held)? _animatorLink;
    private (string? State, Vector2 Start, Vector2 Pointer)? _animatorDrag;
    private Vector2 _animatorMenuAt;
    /// <summary>Whether the menu is for the box of any state.</summary>
    private bool _animatorMenuAny;

    private void DrawAnimatorCanvas(AnimatorController controller, AnimatorStateMachine? live, bool editable)
    {
        var machine = AnimatorControllerEditing.Machine(controller, _animatorPlace)!;
        var (canvas, io) = (_animatorCanvas, ImGui.GetIO());
        canvas.Begin(Palette, machine.States.Select(state => state.Position).Append(machine.AnyPosition));
        var pointer = canvas.Pointer;

        var arrows = Arrows(machine);
        var over = canvas.Hovered ? BoxAt(machine, pointer) : default;
        var overArrow = canvas.Hovered && !over.Hit ? canvas.ArrowAt(arrows) : null;
        if (canvas.Hovered) HandleCanvas(machine, pointer, over, overArrow, editable);
        canvas.Pan();
        if (_animatorDrag is { } drag)
        {
            if (!canvas.Held) _animatorDrag = null;
            else if (editable && canvas.DraggedFrom(drag.Pointer) is { } way) MoveBox(drag.State, drag.Start + way);
        }
        if (_animatorLink is { Held: true } link && !canvas.Held)
        {
            _animatorLink = null;
            if (over.Hit && over.State is { } target) Connect(link.From, target);
        }
        if (_animatorFocused && !io.WantTextInput)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Escape)) _animatorLink = null;
            if (editable && ImGui.IsKeyPressed(ImGuiKey.Delete)) DeleteSelected();
        }

        var draw = canvas.BeginDraw();
        var running = live?.Arrow is { } moving && moving.Machine == _animatorPlace.Path ? moving.Number : -1;
        for (var number = 0; number < arrows.Length; number++)
        {
            var chosen = number == _animatorArrow;
            var color = number == running ? ImGui.GetColorU32(EditorPalette.Green) : chosen ? ImGui.GetColorU32(Accent) : number == overArrow ? Paint(Palette.Text) : ImGui.GetColorU32(Muted);
            canvas.DrawArrow(draw, arrows[number], color, number == running || chosen ? 2.5f : 1.5f, number == running ? live!.Transition?.Progress : null);
        }
        if (_animatorLink is { } drawing)
        {
            var from = drawing.From is null ? machine.AnyPosition : Array.Find(machine.States, state => state.Name == drawing.From)?.Position ?? pointer;
            canvas.DrawArrow(draw, new(from, pointer), ImGui.GetColorU32(Accent), 2);
        }
        DrawBox(draw, null, machine.AnyPosition, "Any state", null, false, live, over);
        foreach (var state in machine.States) DrawBox(draw, state, state.Position, state.Name, state == machine.Start ? "Starts here" : null, state.Name == _animatorState, live, over);
        draw.PopClipRect();

        if (overArrow is { } tip && !ImGui.IsPopupOpen("Canvas"))
            EditorWidgets.SetTooltip($"{AnimatorController.Name(machine.Transitions[tip])}\n{Describe(machine.Transitions[tip])}");
        DrawCanvasMenu(machine);
    }

    private static string Describe(AnimatorTransitionSettings transition)
    {
        var parts = transition.Conditions.Select(condition => condition.ToString());
        if (transition.ExitTime is { } exit) parts = parts.Append(FormattableString.Invariant($"after {exit:0.##} passes"));
        var when = string.Join(", ", parts);
        return FormattableString.Invariant($"{(when.Length > 0 ? when : "Never starts: add a condition or an exit time")}; {transition.Duration:0.##} s");
    }

    private void HandleCanvas(AnimatorMachineSettings machine, Vector2 pointer, (bool Hit, string? State) over, int? arrow, bool editable)
    {
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Middle)) _animatorCanvas.StartPan();
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            _animatorLink = null;
            (_animatorState, _animatorArrow, _animatorMenuAt) = (over.State, arrow, pointer);
            _animatorMenuAny = over is { Hit: true, State: null };
            if (editable) ImGui.OpenPopup("Canvas");
        }
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left)) return;
        if (_animatorLink is { Held: false } link)
        {
            _animatorLink = null;
            if (over.State is { } target) Connect(link.From, target);
            return;
        }
        if (!over.Hit)
        {
            (_animatorState, _animatorArrow) = (null, arrow);
            if (arrow is null) _animatorCanvas.StartPan();
            return;
        }
        var position = over.State is { } name ? Array.Find(machine.States, state => state.Name == name)!.Position : machine.AnyPosition;
        if (editable && NodeCanvas.OnPort(position, NodeCanvas.RightPort, pointer))
        {
            _animatorLink = (over.State, true);
            return;
        }
        (_animatorState, _animatorArrow) = (over.State, null);
        if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && over.State is { } opened && Array.Find(machine.States, state => state.Name == opened)?.Machine is not null)
        {
            ShowMachine(_animatorPlace.Into(opened));
            return;
        }
        _animatorDrag = (over.State, position, ImGui.GetIO().MousePos);
    }

    private void DrawCanvasMenu(AnimatorMachineSettings machine)
    {
        if (!EditorWidgets.BeginPopup("Canvas")) return;
        var selected = Array.Find(machine.States, state => state.Name == _animatorState);
        if (selected is not null || _animatorMenuAny)
        {
            if (ImGui.MenuItem("Add transition")) _animatorLink = (selected?.Name, false);
            if (selected is not null)
            {
                if (ImGui.MenuItem("Start here", "", selected == machine.Start)) ChangeMachine(now => now with { Entry = selected.Name });
                if (selected.Machine is not null && ImGui.MenuItem("Open machine")) ShowMachine(_animatorPlace.Into(selected.Name));
                if (ImGui.MenuItem("Duplicate")) AddState(selected with { Position = selected.Position + new Vector2(24, 60) });
                ImGui.Separator();
                if (ImGui.MenuItem("Remove", "Del")) DeleteSelected();
            }
        }
        else if (_animatorArrow is not null)
        {
            if (ImGui.MenuItem("Remove transition", "Del")) DeleteSelected();
        }
        else
        {
            if (ImGui.MenuItem("Add empty state")) AddState(new() { Name = "State", Position = _animatorMenuAt });
            if (ImGui.BeginMenu("Add clip", AnimatorClips.Length > 0))
            {
                foreach (var clip in AnimatorClips)
                    if (ImGui.MenuItem($"{clip}##{clip}")) AddState(new() { Name = (AnimationLibrary.Split(clip)?.Clip ?? clip).Replace('/', ' '), Clip = clip, Position = _animatorMenuAt });
                ImGui.EndMenu();
            }
            if (ImGui.MenuItem("Add blend space")) AddBlendState(_animatorMenuAt);
            if (ImGui.MenuItem("Add nested machine"))
                AddState(new() { Name = "Machine", Machine = new() { States = [new() { Name = "State" }] }, Position = _animatorMenuAt });
        }
        ImGui.EndPopup();
    }

    private void AddState(AnimatorStateSettings state)
    {
        var name = "";
        ChangeAnimator(now => AnimatorControllerEditing.AddState(now, _animatorPlace, state, out name));
        (_animatorState, _animatorArrow) = (name, null);
    }

    private void AddBlendState(Vector2 position)
    {
        var name = "";
        ChangeAnimator(now =>
        {
            if (!now.Parameters.Any(IsNumber)) now = AnimatorControllerEditing.AddParameter(now, AnimatorParameterKind.Float);
            return AnimatorControllerEditing.AddState(now, _animatorPlace, new()
            {
                Name = "Blend", Position = position,
                Blend = NewBlend(now, null),
            }, out name);
        });
        (_animatorState, _animatorArrow) = (name, null);
    }

    private static bool IsNumber(AnimatorControllerParameter parameter) => parameter.Kind is AnimatorParameterKind.Float or AnimatorParameterKind.Int;

    private BlendSpaceSettings NewBlend(AnimatorController controller, string? clip) =>
        new() { ParameterX = controller.Parameters.First(IsNumber).Name, Points = [new() { Clip = clip ?? AnimatorClips.FirstOrDefault("") }] };

    private void Connect(string? from, string to)
    {
        var number = 0;
        ChangeAnimator(now => AnimatorControllerEditing.AddTransition(now, _animatorPlace, from, to, out number));
        (_animatorState, _animatorArrow) = (null, number);
    }

    private void DeleteSelected()
    {
        if (_animatorState is { } state) ChangeAnimator(now => AnimatorControllerEditing.RemoveState(now, _animatorPlace, state));
        else if (_animatorArrow is { } number) ChangeAnimator(now => AnimatorControllerEditing.RemoveTransition(now, _animatorPlace, number));
        (_animatorState, _animatorArrow) = (null, null);
    }

    private void MoveBox(string? name, Vector2 position)
    {
        position = new(MathF.Round(position.X), MathF.Round(position.Y));
        if (name is null) ChangeMachine(now => now.AnyPosition == position ? now : now with { AnyPosition = position });
        else if (AnimatorControllerEditing.Machine(_animatorController!, _animatorPlace)!.Find(name)?.Position != position)
            ChangeAnimator(now => AnimatorControllerEditing.ChangeState(now, _animatorPlace, name, state => state with { Position = position }));
    }

    private void ChangeMachine(Func<AnimatorMachineSettings, AnimatorMachineSettings> change) => ChangeAnimator(now => AnimatorControllerEditing.With(now, _animatorPlace, change));

    private static (bool Hit, string? State) BoxAt(AnimatorMachineSettings machine, Vector2 pointer)
    {
        // The last one drawn is on top.
        for (var index = machine.States.Length - 1; index >= 0; index--)
            if (Within(machine.States[index].Position)) return (true, machine.States[index].Name);
        return (Within(machine.AnyPosition), null);

        bool Within(Vector2 place) => NodeCanvas.Within(place, pointer);
    }

    /// <summary>The arrows between the boxes. What a transition names inside a nested machine ends at the box of that machine.</summary>
    private static NodeArrow[] Arrows(AnimatorMachineSettings machine)
    {
        var places = machine.States.ToDictionary(state => state.Name, state => state.Position, StringComparer.Ordinal);
        var drawn = new Dictionary<(string? From, string To), int>();
        return [.. machine.Transitions.Select(transition =>
        {
            var (from, to) = (transition.From?.Split('/')[0], transition.To.Split('/')[0]);
            var count = drawn[(from, to)] = drawn.GetValueOrDefault((from, to)) + 1;
            var (start, end) = (from is null ? machine.AnyPosition : places[from], places[to]);
            return NodeCanvas.Between(start, end, from == to, count);
        })];
    }

    private static uint Paint(uint rgb) => ImGui.GetColorU32(EditorPalette.Color(rgb));

    private void DrawBox(ImDrawListPtr draw, AnimatorStateSettings? state, Vector2 position, string title, string? note, bool selected, AnimatorStateMachine? live, (bool Hit, string? State) over)
    {
        var path = state is null ? null : _animatorPlace.Into(state.Name).Path;
        var active = path is not null && live?.IsIn(path) == true;
        var leaving = path is not null && live?.Transition is { } transition && AnimatorGraph.Inside(transition.From, path);
        _animatorCanvas.DrawBox(draw, new(position, title)
        {
            Detail = note is not null && live is null ? note : state switch { null => null, { Clip: { } clip } => clip, { Blend: { } blend } => $"Blend of {blend.Points.Length}", { Machine: { } nested } => $"{nested.States.Length} states", _ => "No motion" },
            Selected = selected, Hovered = over.Hit && over.State == state?.Name, Marked = note is not null, Stacked = state?.Machine is not null, Round = state is null,
            Edge = active ? EditorPalette.Green : leaving ? EditorPalette.Green with { W = .45f } : null,
            Progress = active ? Pass(live!) : null, Port = live is null ? NodeCanvas.RightPort : null,
        });
    }
}
