using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

/// <summary>The boxes and arrows of the Animator window.</summary>
internal sealed partial class EditorApp
{
    private static readonly Vector2 StateSize = new(156, 40);
    /// <summary>How near the pointer must be to an arrow, in points.</summary>
    private const float ArrowReach = 7;

    private Vector2 _animatorPan;
    private float _animatorZoom = 1;
    private bool _animatorFrame = true;
    /// <summary>The state an arrow is being drawn from, null inside for any state. Held is while the pointer drags it.</summary>
    private (string? From, bool Held)? _animatorLink;
    private (string? State, Vector2 Start, Vector2 Pointer)? _animatorDrag;
    private bool _animatorPanning;
    private Vector2 _animatorMenuAt;
    /// <summary>Whether the menu is for the box of any state.</summary>
    private bool _animatorMenuAny;

    /// <summary>An arrow in points of the canvas. A loop leaves a box and comes back to it at <see cref="Start"/>.</summary>
    private readonly record struct Arrow(Vector2 Start, Vector2 End, bool Loop);

    private void DrawAnimatorCanvas(AnimatorController controller, AnimatorStateMachine? live, bool editable)
    {
        var machine = AnimatorControllerEditing.Machine(controller, _animatorPlace)!;
        var origin = ImGui.GetCursorScreenPos();
        var size = Vector2.Max(ImGui.GetContentRegionAvail(), new(40 * Scale));
        if (_animatorFrame) FrameMachine(machine, size);
        ImGui.InvisibleButton("##canvas", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        var (hovered, held) = (ImGui.IsItemHovered(), ImGui.IsItemActive());
        var io = ImGui.GetIO();
        var middle = origin + size / 2;
        var pointer = (io.MousePos - middle) / (_animatorZoom * Scale) - _animatorPan;
        if (hovered && io.MouseWheel != 0)
        {
            _animatorZoom = Math.Clamp(_animatorZoom * MathF.Pow(1.15f, io.MouseWheel), .3f, 2);
            // The point under the pointer stays there.
            _animatorPan = (io.MousePos - middle) / (_animatorZoom * Scale) - pointer;
        }

        var arrows = Arrows(machine);
        var over = hovered ? BoxAt(machine, pointer) : default;
        var overArrow = hovered && !over.Hit ? ArrowAt(arrows, pointer) : null;
        if (hovered) HandleCanvas(machine, pointer, over, overArrow, editable);
        if (_animatorPanning)
        {
            if (held) _animatorPan += io.MouseDelta / (_animatorZoom * Scale);
            else _animatorPanning = false;
        }
        if (_animatorDrag is { } drag)
        {
            if (!held) _animatorDrag = null;
            else if (editable && (io.MousePos - drag.Pointer).Length() > 3 * Scale) MoveBox(drag.State, drag.Start + (io.MousePos - drag.Pointer) / (_animatorZoom * Scale));
        }
        if (_animatorLink is { Held: true } link && !held)
        {
            _animatorLink = null;
            if (over.Hit && over.State is { } target) Connect(link.From, target);
        }
        if (_animatorFocused && !io.WantTextInput)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.Escape)) _animatorLink = null;
            if (editable && ImGui.IsKeyPressed(ImGuiKey.Delete)) DeleteSelected();
        }

        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(origin, origin + size, true);
        draw.AddRectFilled(origin, origin + size, Paint(Palette.Canvas), 5 * Scale);
        DrawCanvasGrid(draw, origin, size, middle);
        var running = live?.Arrow is { } moving && moving.Machine == _animatorPlace.Path ? moving.Number : -1;
        for (var number = 0; number < arrows.Length; number++)
        {
            var chosen = number == _animatorArrow;
            var color = number == running ? ImGui.GetColorU32(EditorPalette.Green) : chosen ? ImGui.GetColorU32(Accent) : number == overArrow ? Paint(Palette.Text) : ImGui.GetColorU32(Muted);
            DrawArrow(draw, arrows[number], middle, color, number == running || chosen ? 2.5f : 1.5f, number == running ? live!.Transition?.Progress : null);
        }
        if (_animatorLink is { } drawing)
        {
            var from = drawing.From is null ? machine.AnyPosition : Array.Find(machine.States, state => state.Name == drawing.From)?.Position ?? pointer;
            DrawArrow(draw, new(from, pointer, false), middle, ImGui.GetColorU32(Accent), 2, null);
        }
        DrawBox(draw, middle, null, machine.AnyPosition, "Any state", null, false, live, over);
        foreach (var state in machine.States) DrawBox(draw, middle, state, state.Position, state.Name, state == machine.Start ? "Starts here" : null, state.Name == _animatorState, live, over);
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
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Middle)) _animatorPanning = true;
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
            _animatorPanning = arrow is null;
            return;
        }
        var position = over.State is { } name ? Array.Find(machine.States, state => state.Name == name)!.Position : machine.AnyPosition;
        if (editable && OnPort(position, pointer))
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
                    if (ImGui.MenuItem($"{clip}##{clip}")) AddState(new() { Name = clip.Replace('/', ' '), Clip = clip, Position = _animatorMenuAt });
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

    private void FrameMachine(AnimatorMachineSettings machine, Vector2 size)
    {
        _animatorFrame = false;
        var places = machine.States.Select(state => state.Position).Append(machine.AnyPosition).ToArray();
        var margin = StateSize / 2 + new Vector2(18);
        var (low, high) = (places.Aggregate(Vector2.Min) - margin, places.Aggregate(Vector2.Max) + margin);
        var fit = size / Scale / (high - low);
        _animatorZoom = Math.Clamp(MathF.Min(fit.X, fit.Y), .3f, 1.1f);
        _animatorPan = -(low + high) / 2;
    }

    private static (bool Hit, string? State) BoxAt(AnimatorMachineSettings machine, Vector2 pointer)
    {
        // The last one drawn is on top.
        for (var index = machine.States.Length - 1; index >= 0; index--)
            if (Within(machine.States[index].Position)) return (true, machine.States[index].Name);
        return (Within(machine.AnyPosition), null);

        bool Within(Vector2 place) => Vector2.Abs(pointer - place) is var gap && gap.X <= StateSize.X / 2 + 6 && gap.Y <= StateSize.Y / 2;
    }

    private static bool OnPort(Vector2 box, Vector2 pointer) => Vector2.Distance(pointer, box + new Vector2(StateSize.X / 2, 0)) < 9;

    /// <summary>The arrows between the boxes. What a transition names inside a nested machine ends at the box of that machine.</summary>
    private static Arrow[] Arrows(AnimatorMachineSettings machine)
    {
        var places = machine.States.ToDictionary(state => state.Name, state => state.Position, StringComparer.Ordinal);
        var drawn = new Dictionary<(string? From, string To), int>();
        return [.. machine.Transitions.Select(transition =>
        {
            var (from, to) = (transition.From?.Split('/')[0], transition.To.Split('/')[0]);
            var count = drawn[(from, to)] = drawn.GetValueOrDefault((from, to)) + 1;
            var (start, end) = (from is null ? machine.AnyPosition : places[from], places[to]);
            if (from == to || start == end) return new Arrow(end + new Vector2(StateSize.X / 2 - 24 * count, -StateSize.Y / 2), default, true);
            // Arrows the other way and further ones between the same boxes run beside each other.
            var along = Vector2.Normalize(end - start);
            var beside = new Vector2(-along.Y, along.X) * (7 + 13 * (count - 1));
            return new Arrow(Edge(start, along) + beside, Edge(end, -along) + beside, false);
        })];

        static Vector2 Edge(Vector2 middle, Vector2 way)
        {
            var reach = StateSize / 2 / Vector2.Max(Vector2.Abs(way), new(1e-4f));
            return middle + way * MathF.Min(reach.X, reach.Y);
        }
    }

    private static int? ArrowAt(Arrow[] arrows, Vector2 pointer)
    {
        var (nearest, reach) = ((int?)null, ArrowReach);
        for (var number = 0; number < arrows.Length; number++)
        {
            var (start, end, loop) = arrows[number];
            float distance;
            if (loop) distance = MathF.Abs(Vector2.Distance(pointer, start) - 10);
            else
            {
                var line = end - start;
                var share = line.LengthSquared() > 0 ? Math.Clamp(Vector2.Dot(pointer - start, line) / line.LengthSquared(), 0, 1) : 0;
                distance = Vector2.Distance(pointer, start + line * share);
            }
            if (distance < reach) (nearest, reach) = (number, distance);
        }
        return nearest;
    }

    private static uint Paint(uint rgb) => ImGui.GetColorU32(EditorPalette.Color(rgb));

    private Vector2 OnCanvas(Vector2 middle, Vector2 point) => middle + (point + _animatorPan) * _animatorZoom * Scale;

    private void DrawCanvasGrid(ImDrawListPtr draw, Vector2 origin, Vector2 size, Vector2 middle)
    {
        var step = 40 * _animatorZoom * Scale;
        var color = ImGui.GetColorU32(EditorPalette.Color(Palette.Border) with { W = .35f });
        var first = OnCanvas(middle, Vector2.Zero) - origin;
        for (var x = first.X % step; x < size.X; x += step) draw.AddLine(origin + new Vector2(x, 0), origin + new Vector2(x, size.Y), color);
        for (var y = first.Y % step; y < size.Y; y += step) draw.AddLine(origin + new Vector2(0, y), origin + new Vector2(size.X, y), color);
    }

    private void DrawArrow(ImDrawListPtr draw, Arrow arrow, Vector2 middle, uint color, float width, float? progress)
    {
        var unit = _animatorZoom * Scale;
        var start = OnCanvas(middle, arrow.Start);
        if (arrow.Loop)
        {
            draw.AddCircle(start, 10 * unit, color, 0, width * Scale);
            Head(start - new Vector2(0, 10 * unit), Vector2.UnitX);
            if (progress is { } turned) draw.AddCircleFilled(start + 10 * unit * new Vector2(MathF.Sin(turned * MathF.Tau), -MathF.Cos(turned * MathF.Tau)), 5 * unit, color);
            return;
        }
        var end = OnCanvas(middle, arrow.End);
        draw.AddLine(start, end, color, width * Scale);
        if ((end - start).LengthSquared() < 1) return;
        Head((start + end) / 2, Vector2.Normalize(end - start));
        if (progress is { } share) draw.AddCircleFilled(Vector2.Lerp(start, end, share), 6 * unit, color);

        void Head(Vector2 at, Vector2 way)
        {
            var side = new Vector2(-way.Y, way.X) * 5 * unit;
            draw.AddTriangleFilled(at + way * 7 * unit, at - way * 5 * unit + side, at - way * 5 * unit - side, color);
        }
    }

    private void DrawBox(ImDrawListPtr draw, Vector2 middle, AnimatorStateSettings? state, Vector2 position, string title, string? note, bool selected, AnimatorStateMachine? live, (bool Hit, string? State) over)
    {
        var unit = _animatorZoom * Scale;
        var (low, high) = (OnCanvas(middle, position - StateSize / 2), OnCanvas(middle, position + StateSize / 2));
        var path = state is null ? null : _animatorPlace.Into(state.Name).Path;
        var active = path is not null && live?.IsIn(path) == true;
        var leaving = path is not null && live?.Transition is { } transition && AnimatorGraph.Inside(transition.From, path);
        var hovered = over.Hit && over.State == state?.Name;
        var rounding = (state is null ? StateSize.Y / 2 : 6) * unit;
        if (state?.Machine is not null) draw.AddRect(low + new Vector2(4, -4) * unit, high + new Vector2(4, -4) * unit, Paint(Palette.InputBorder), rounding, ImDrawFlags.None, 1.5f * Scale);
        draw.AddRectFilled(low, high, Paint(selected ? Palette.Selected : hovered ? Palette.Hover : Palette.Card), rounding);
        if (active && live is not null)
        {
            var share = Pass(live);
            draw.AddRectFilled(new(low.X + 6 * unit, high.Y - 7 * unit), new(low.X + 6 * unit + (high.X - low.X - 12 * unit) * share, high.Y - 4 * unit), ImGui.GetColorU32(EditorPalette.Green), 2 * unit);
        }
        var edge = active ? ImGui.GetColorU32(EditorPalette.Green) : leaving ? ImGui.GetColorU32(EditorPalette.Green with { W = .45f }) : selected ? ImGui.GetColorU32(Accent) : Paint(Palette.InputBorder);
        draw.AddRect(low, high, edge, rounding, ImDrawFlags.None, (active || selected ? 2 : 1) * Scale);
        if (note is not null) draw.AddRectFilled(low + new Vector2(0, 8 * unit), new(low.X + 4 * unit, high.Y - 8 * unit), ImGui.GetColorU32(Accent), 2 * unit);

        var font = ImGui.GetFont();
        var (large, small) = (ImGui.GetFontSize() * _animatorZoom, ImGui.GetFontSize() * _animatorZoom * .8f);
        var detail = note is not null && live is null ? note : state switch { null => null, { Clip: { } clip } => clip, { Blend: { } blend } => $"Blend of {blend.Points.Length}", { Machine: { } nested } => $"{nested.States.Length} states", _ => "No motion" };
        draw.PushClipRect(low, high, true);
        Text(title, large, detail is null ? 0 : -7, Paint(Palette.Text));
        if (detail is not null) Text(detail, small, 8, ImGui.GetColorU32(Muted));
        draw.PopClipRect();
        if (live is null) draw.AddCircleFilled(new(high.X, (low.Y + high.Y) / 2), (hovered ? 5 : 3) * unit, ImGui.GetColorU32(hovered ? Accent : Muted));

        void Text(string text, float height, float down, uint color)
        {
            var width = ImGui.CalcTextSize(text).X * height / ImGui.GetFontSize();
            var at = new Vector2(MathF.Max(low.X + 9 * unit, (low.X + high.X - width) / 2), (low.Y + high.Y - height) / 2 + down * unit);
            draw.AddText(font, height, at, color, text);
        }
    }
}
