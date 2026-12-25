using System.Numerics;
using ImGuiNET;
using Vultured.Player;

namespace Vultured.Editor;

/// <summary>What is selected in the Animator window, and its preview on a character of the scene.</summary>
internal sealed partial class EditorApp
{
    private static readonly string[] Motions = ["Clip", "Blend space", "Nested machine", "None"];

    // Source is what the scene view bound to the character; the Animator may pose another instance over the same nodes.
    private (Node Node, ModelInstance Source, Animator Animator, AnimatorStateSettings State)? _animatorPreview;
    private readonly List<(Node Node, Vector3 Position, Quaternion Rotation, Vector3 Scale)> _animatorPreviewRest = [];
    private Vector2 _animatorPreviewAt;

    /// <summary>The clips of the model the open controller is made for, or of a character in the scene that uses it, and those of other characters that it can play.</summary>
    private string[] AnimatorClips => AnimatorModel is var model ? [.. model.Clips, .. SharedClips(model.Model, model.Data)] : [];

    private (string Model, ImportedModel? Data, string[] Clips, string[] Bones) AnimatorModel
    {
        get
        {
            var model = _animatorController?.PreviewModel ?? AnimatorCharacter()?.Components?.Animator?.Asset ?? "";
            if (_animatorModel is { } known && known.Model == model) return known;
            ImportedModel? data = null;
            string[] clips = [], bones = [];
            if (model.Length > 0)
                Try(() =>
                {
                    var read = data = _assets.Read(model);
                    clips = [.. read.Animations.Select(clip => clip.Name).Distinct()];
                    bones = [.. read.Nodes.Select(node => node.Name).Where(name => name.Length > 0).Distinct()];
                });
            _animatorModel = (model, data, clips, bones);
            return _animatorModel.Value;
        }
    }

    /// <summary>The object of the open scene that shows the preview: the selected one, else the first with this controller.</summary>
    private Node? AnimatorCharacter()
    {
        if (_selection.Active is { } id)
            for (var node = SceneEditing.Traverse(_editScene.Root).FirstOrDefault(node => node.Id == id); node is not null; node = node.Parent)
                if (node.Components?.Animator?.Asset is not null) return node;
        return SceneEditing.Traverse(_editScene.Root).FirstOrDefault(node => node.Components?.Animator is { Asset: not null, Controller: { } key } && key == _animatorKey);
    }

    private void DrawAnimatorDetails(AnimatorController controller)
    {
        var machine = AnimatorControllerEditing.Machine(controller, _animatorPlace)!;
        // The fields of each state are their own: what was typed for one must not end up in the one that is clicked next.
        ImGui.PushID($"{(_animatorPlace.Layer == 0 ? "" : controller.Layers[_animatorPlace.Layer - 1].Name)}/{_animatorPlace.Path}");
        if (_animatorState is { } name && Array.Find(machine.States, state => state.Name == name) is { } state)
        {
            ImGui.PushID(name);
            DrawStateDetails(controller, machine, state);
            ImGui.PopID();
        }
        else if (_animatorArrow is { } number && number < machine.Transitions.Length)
        {
            ImGui.PushID(number);
            DrawTransitionDetails(controller, machine, number);
            ImGui.PopID();
        }
        else DrawControllerDetails(controller);
        ImGui.PopID();
    }

    private void DrawControllerDetails(AnimatorController controller)
    {
        if (_animatorPlace.Layer > 0)
        {
            var layer = controller.Layers[_animatorPlace.Layer - 1];
            EditorWidgets.Section(EditorIcon.Layers, "Layer");
            _textField.Field("Name", layer.Name, typed => ChangeAnimator(now => now with { Layers = [.. now.Layers.Select(item => item.Name == layer.Name ? item with { Name = typed.Trim() } : item)] }));
            var weight = layer.Weight;
            if (EditorWidgets.SliderFloat("Weight", ref weight, 0, 1)) ChangeLayer(layer with { Weight = Math.Clamp(weight, 0, 1) });
            var additive = layer.Additive;
            if (EditorWidgets.CheckProperty("Additive", ref additive)) ChangeLayer(layer with { Additive = additive });
            ImGui.SetItemTooltip("Adds the movement to the pose below instead of replacing it.");
            var (mask, bones) = (layer.Mask ?? [], AnimatorModel.Bones);
            for (var index = 0; index < mask.Length; index++)
            {
                ImGui.PushID(index);
                string? bone = mask[index];
                if (NameCombo("Bone and below", "Remove from mask", ref bone, bones))
                    ChangeLayer(layer with { Mask = [.. mask[..index], .. bone is null ? Array.Empty<string>() : [bone], .. mask[(index + 1)..]] });
                ImGui.PopID();
            }
            string? added = null;
            if (NameCombo(mask.Length == 0 ? "Mask" : "Add to mask", mask.Length == 0 ? "Whole body" : "Choose a bone", ref added, bones.Except(mask)) && added is not null)
                ChangeLayer(layer with { Mask = [.. mask, added] });
            var up = EditorWidgets.IconButton(EditorIcon.ChevronUp, "Move up", _animatorPlace.Layer > 1);
            ImGui.SameLine();
            var down = EditorWidgets.IconButton(EditorIcon.ChevronDown, "Move down", _animatorPlace.Layer < controller.Layers.Length);
            if (up || down)
            {
                // The two layers that trade places, by their index.
                var first = _animatorPlace.Layer - (up ? 2 : 1);
                ChangeAnimator(now => now with { Layers = [.. now.Layers[..first], now.Layers[first + 1], now.Layers[first], .. now.Layers[(first + 2)..]] });
                ShowMachine(new(up ? first + 1 : first + 2));
                return;
            }
            ImGui.SameLine();
            if (EditorWidgets.Action("Remove layer", EditorTone.Danger))
            {
                var index = _animatorPlace.Layer - 1;
                ShowMachine(default);
                ChangeAnimator(now => now with { Layers = [.. now.Layers[..index], .. now.Layers[(index + 1)..]] });
                return;
            }
        }
        EditorWidgets.Section(EditorIcon.PersonStanding, "Controller");
        var model = controller.PreviewModel;
        if (PickAsset("Preview model", "Any", ref model, _assetFiles.Where(asset => ProjectAssets.IsModel(asset) || ProjectAssets.IsSpriteRig(asset)))) ChangeAnimator(now => now with { PreviewModel = string.IsNullOrEmpty(model) ? null : model });
        ImGui.SetItemTooltip("Its clips and bones are offered here and checked. The game does not use it.");
        if (_animatorProblems?.Controller != controller)
        {
            var found = Array.Empty<AnimatorControllerProblem>();
            Try(() => found = [.. AnimatorControllerProblems.Check(controller, _assets)]);
            _animatorProblems = (controller, found);
        }
        EditorWidgets.Section(EditorIcon.TriangleAlert, "Problems");
        if (_animatorProblems.Value.Problems.Length == 0) EditorWidgets.EmptyState("None found. Select a state or an arrow to edit it.");
        foreach (var problem in _animatorProblems.Value.Problems)
        {
            PlainText(Warning, problem.Place);
            PlainText(ImGui.GetStyle().Colors[(int)ImGuiCol.Text], problem.Message);
        }

        void ChangeLayer(AnimatorControllerLayer next)
        {
            var index = _animatorPlace.Layer - 1;
            ChangeAnimator(now => now with { Layers = [.. now.Layers[..index], next, .. now.Layers[(index + 1)..]] });
        }
    }

    private void DrawStateDetails(AnimatorController controller, AnimatorMachineSettings machine, AnimatorStateSettings state)
    {
        EditorWidgets.Section(EditorIcon.SquareDot, "State");
        var place = _animatorPlace;
        _textField.Field("Name", state.Name, typed => RenameAnimatorState(place, state.Name, typed.Trim()));
        var kind = state.Clip is not null ? 0 : state.Blend is not null ? 1 : state.Machine is not null ? 2 : 3;
        if (EditorWidgets.BeginCombo("Plays", Motions[kind]))
        {
            for (var index = 0; index < Motions.Length; index++)
                if (EditorWidgets.SelectionRow(Motions[index], index == kind) && index != kind) ChangeMotion(index);
            ImGui.EndCombo();
        }
        if (state.Clip is { } clip)
        {
            string? picked = clip;
            if (NameCombo("Clip", null, ref picked, AnimatorClips)) Change(now => now with { Clip = picked });
        }
        if (state.Machine is null)
        {
            var speed = state.Speed;
            if (EditorWidgets.DragFloat("Speed", ref speed, 0.01f, 0, 100)) Change(now => now with { Speed = MathF.Max(0, speed) });
            var loop = state.Loop;
            if (EditorWidgets.CheckProperty("Loop", ref loop)) Change(now => now with { Loop = loop });
        }
        else if (EditorWidgets.Action("Open machine"))
        {
            ShowMachine(_animatorPlace.Into(state.Name));
            return;
        }
        if (state != machine.Start)
        {
            if (EditorWidgets.Action("Start here")) ChangeMachine(now => now with { Entry = state.Name });
            ImGui.SetItemTooltip("Makes it the state the machine begins in.");
        }
        if (state.Clip is not null || state.Blend is not null) DrawPreviewButton(state);
        if (state.Blend is { } blend) DrawBlendDetails(controller, state.Name, blend);
        DrawLeaving(machine, state.Name);

        void Change(Func<AnimatorStateSettings, AnimatorStateSettings> change) => ChangeAnimator(now => AnimatorControllerEditing.ChangeState(now, _animatorPlace, state.Name, change));

        void ChangeMotion(int index)
        {
            EndAnimatorPreview();
            ChangeAnimator(now =>
            {
                if (index == 1 && !now.Parameters.Any(IsNumber)) now = AnimatorControllerEditing.AddParameter(now, AnimatorParameterKind.Float);
                // What names a state of the nested machine would be left without it.
                if (state.Machine is { } nested)
                    foreach (var inner in nested.States) now = AnimatorControllerEditing.RemoveState(now, _animatorPlace.Into(state.Name), inner.Name);
                return AnimatorControllerEditing.ChangeState(now, _animatorPlace, state.Name, item => item with
                {
                    Clip = index == 0 ? item.Blend?.Points[0].Clip ?? AnimatorClips.FirstOrDefault("") : null,
                    Blend = index == 1 ? NewBlend(now, item.Clip) : null,
                    Machine = index == 2 ? new() { States = [new() { Name = item.Clip?.Replace('/', ' ') is { Length: > 0 } own ? own : "State", Clip = item.Clip }] } : null,
                });
            });
        }
    }

    /// <summary>Renames a state, and what the canvas holds of it follows. A name that is refused leaves everything as it was.</summary>
    private void RenameAnimatorState(MachinePlace place, string name, string next)
    {
        ChangeAnimator(now => AnimatorControllerEditing.RenameState(now, place, name, next));
        // The window may have closed since the name was typed.
        if (_animatorController is null || place != _animatorPlace || AnimatorControllerEditing.Machine(_animatorController, place)?.Find(name) is not null) return;
        if (_animatorState == name) _animatorState = next;
        if (_animatorDrag is { } drag && drag.State == name) _animatorDrag = drag with { State = next };
        if (_animatorLink is { } link && link.From == name) _animatorLink = link with { From = next };
    }

    /// <summary>The transitions from a state in their order: the first whose conditions hold is taken.</summary>
    private void DrawLeaving(AnimatorMachineSettings machine, string state)
    {
        EditorWidgets.Section(EditorIcon.GitBranch, "Transitions");
        var any = false;
        for (var number = 0; number < machine.Transitions.Length; number++)
        {
            var transition = machine.Transitions[number];
            if (transition.From is not { } from || !AnimatorGraph.Inside(from, state)) continue;
            any = true;
            ImGui.PushID(number);
            if (EditorWidgets.IconButton(EditorIcon.ChevronUp, "Move up: try it earlier", AnimatorControllerEditing.CanMove(machine, number, earlier: true))) ChangeAnimator(now => AnimatorControllerEditing.MoveTransition(now, _animatorPlace, number, earlier: true, out _));
            ImGui.SameLine();
            if (EditorWidgets.SelectionRow($"To {transition.To}{(from == state ? "" : $" from {from}")}##go")) (_animatorState, _animatorArrow) = (null, number);
            if (ImGui.IsItemHovered()) EditorWidgets.SetTooltip(Describe(transition));
            ImGui.PopID();
        }
        if (!any) EditorWidgets.EmptyState("Drag from the dot at the right of its box to another state.");
    }

    private void DrawTransitionDetails(AnimatorController controller, AnimatorMachineSettings machine, int number)
    {
        var transition = machine.Transitions[number];
        EditorWidgets.Section(EditorIcon.GitBranch, "Transition");
        var paths = AnimatorControllerEditing.Paths(machine).ToArray();
        var from = transition.From;
        if (NameCombo("From", "Any state", ref from, paths)) Change(now => now with { From = from });
        string? to = transition.To;
        if (NameCombo("To", null, ref to, paths)) Change(now => now with { To = to! });
        var duration = transition.Duration;
        if (EditorWidgets.DragFloat("Blend (s)", ref duration, 0.005f, 0, 60)) Change(now => now with { Duration = MathF.Max(0, duration) });
        var waits = transition.ExitTime is not null;
        if (EditorWidgets.CheckProperty("Exit time", ref waits)) Change(now => now with { ExitTime = waits ? 1 : null });
        ImGui.SetItemTooltip("Waits until the state has played this much of its clip.");
        if (transition.ExitTime is { } exit && EditorWidgets.DragFloat("After (passes)", ref exit, 0.01f, 0, 1000)) Change(now => now with { ExitTime = MathF.Max(0, exit) });
        var rule = transition.Interruption;
        if (EnumCombo("Interrupted by", ref rule)) Change(now => now with { Interruption = rule });
        ImGui.SetItemTooltip("Whose transitions may cut in while this one blends: those of the state it leaves (Source), of the one it enters (Destination), or both.");
        var sync = transition.Sync;
        if (EditorWidgets.CheckProperty("Keep in step", ref sync)) Change(now => now with { Sync = sync });
        ImGui.SetItemTooltip("Starts at the same point of the pass, for a walk and a run.");
        if (transition.From is null || transition.From.Split('/')[0] is { } first && machine.Find(first)?.Machine is not null)
        {
            var again = transition.ToSelf;
            if (EditorWidgets.CheckProperty("Can repeat its state", ref again)) Change(now => now with { ToSelf = again });
        }

        EditorWidgets.Section(EditorIcon.Filter, "Conditions");
        for (var index = 0; index < transition.Conditions.Length; index++)
        {
            ImGui.PushID(index);
            var edited = DrawCondition(controller, transition.Conditions[index]);
            ImGui.SameLine();
            var at = index;
            if (EditorWidgets.IconButton(EditorIcon.Trash2, "Remove the condition")) Change(now => now with { Conditions = [.. now.Conditions[..at], .. now.Conditions[(at + 1)..]] });
            else if (edited != transition.Conditions[index]) Change(now => now with { Conditions = [.. now.Conditions[..at], edited, .. now.Conditions[(at + 1)..]] });
            ImGui.PopID();
        }
        if (controller.Parameters.Length == 0) EditorWidgets.EmptyState("Add a parameter on the left first.");
        else if (EditorWidgets.BeginCombo("##addCondition", "Add condition"))
        {
            foreach (var parameter in controller.Parameters)
                if (EditorWidgets.SelectionRow($"{parameter.Name}##{parameter.Name}"))
                    // A new condition is what the transition is for, so it need not wait for the clip as well.
                    Change(now => now with { ExitTime = now.Conditions.Length == 0 ? null : now.ExitTime, Conditions = [.. now.Conditions, new() { Parameter = parameter.Name, Is = AnimatorCondition.For(parameter.Kind)[0] }] });
            ImGui.EndCombo();
        }
        if (transition is { Conditions.Length: 0, ExitTime: null }) EditorWidgets.ErrorText("It never starts: add a condition or an exit time.");
        if (EditorWidgets.IconButton(EditorIcon.ChevronUp, "Move up: try it earlier", AnimatorControllerEditing.CanMove(machine, number, earlier: true))) ChangeAnimator(now => Moved(now, earlier: true));
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.ChevronDown, "Move down: try it later", AnimatorControllerEditing.CanMove(machine, number, earlier: false))) ChangeAnimator(now => Moved(now, earlier: false));
        ImGui.SameLine();
        if (EditorWidgets.Action("Remove transition", EditorTone.Danger)) DeleteSelected();

        AnimatorController Moved(AnimatorController now, bool earlier)
        {
            now = AnimatorControllerEditing.MoveTransition(now, _animatorPlace, number, earlier, out var moved);
            _animatorArrow = moved;
            return now;
        }

        void Change(Func<AnimatorTransitionSettings, AnimatorTransitionSettings> change) => ChangeAnimator(now => AnimatorControllerEditing.ChangeTransition(now, _animatorPlace, number, change));
    }

    private AnimatorCondition DrawCondition(AnimatorController controller, AnimatorCondition condition)
    {
        var parameter = Array.Find(controller.Parameters, item => item.Name == condition.Parameter)!;
        var known = AnimatorCondition.For(parameter.Kind);
        var space = ImGui.GetContentRegionAvail().X - 30 * Scale;
        var number = IsNumber(parameter);
        ImGui.SetNextItemWidth(space * (number ? .44f : .62f));
        if (EditorWidgets.BeginCombo("##parameter", condition.Parameter))
        {
            foreach (var other in controller.Parameters)
                if (EditorWidgets.SelectionRow($"{other.Name}##{other.Name}", other == parameter) && other != parameter)
                    condition = new() { Parameter = other.Name, Is = AnimatorCondition.For(other.Kind).Contains(condition.Is) ? condition.Is : AnimatorCondition.For(other.Kind)[0], Value = condition.Value };
            ImGui.EndCombo();
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(space * (number ? .26f : .34f));
        if (EditorWidgets.BeginCombo("##is", AnimatorCondition.Sign(condition.Is)))
        {
            foreach (var comparison in known)
                if (EditorWidgets.SelectionRow($"{AnimatorCondition.Sign(comparison)}##{comparison}", comparison == condition.Is)) condition = condition with { Is = comparison };
            ImGui.EndCombo();
        }
        if (!number) return condition;
        ImGui.SameLine();
        ImGui.SetNextItemWidth(space * .26f);
        var value = condition.Value;
        if (parameter.Kind == AnimatorParameterKind.Int)
        {
            var whole = (int)value;
            if (EditorWidgets.DragInt("##value", ref whole, 0.1f)) condition = condition with { Value = whole };
        }
        else if (EditorWidgets.DragFloat("##value", ref value, 0.01f)) condition = condition with { Value = value };
        return condition;
    }

    private void DrawBlendDetails(AnimatorController controller, string state, BlendSpaceSettings blend)
    {
        EditorWidgets.Section(EditorIcon.Move3d, "Blend space");
        var numbers = controller.Parameters.Where(IsNumber).Select(parameter => parameter.Name).ToArray();
        string? x = blend.ParameterX;
        if (NameCombo("Parameter", null, ref x, numbers)) Change(now => now with { ParameterX = x! });
        var y = string.IsNullOrEmpty(blend.ParameterY) ? null : blend.ParameterY;
        var plane = y is not null;
        if (NameCombo("Second parameter", "None", ref y, numbers.Where(name => name != blend.ParameterX))) Change(now => now with { ParameterY = y });
        var weights = DrawBlendPlot(state, blend, plane);
        var clips = AnimatorClips;
        for (var index = 0; index < blend.Points.Length; index++)
        {
            ImGui.PushID(index);
            var at = index;
            var point = blend.Points[index];
            string? clip = point.Clip;
            if (NameCombo(FormattableString.Invariant($"Clip ({weights[index]:0.00})###clip"), null, ref clip, clips)) Point(now => now with { Clip = clip! });
            var place = new Vector2(point.X, point.Y);
            if (plane ? EditorWidgets.DragFloat2("At", ref place, 0.02f) : EditorWidgets.DragFloat("At", ref place.X, 0.02f)) Point(now => now with { X = place.X, Y = place.Y });
            if (blend.Points.Length > 1 && EditorWidgets.Action("Remove clip", EditorTone.Danger)) Change(now => now with { Points = [.. now.Points[..at], .. now.Points[(at + 1)..]] });
            ImGui.PopID();

            void Point(Func<BlendPoint, BlendPoint> change) => Change(now => now with { Points = [.. now.Points[..at], change(now.Points[at]), .. now.Points[(at + 1)..]] });
        }
        if (EditorWidgets.Action("Add clip"))
            Change(now => now with { Points = [.. now.Points, new() { Clip = clips.Except(now.Points.Select(point => point.Clip)).FirstOrDefault(now.Points[0].Clip), X = now.Points.Max(point => point.X) + 1 }] });

        void Change(Func<BlendSpaceSettings, BlendSpaceSettings> change) => ChangeAnimator(now =>
            AnimatorControllerEditing.ChangeState(now, _animatorPlace, state, item => item with { Blend = change(item.Blend!) }));
    }

    private int _blendPoint = -1;
    private Vector4? _blendRange;

    /// <summary>
    /// The clips of a blend space at their places, to be dragged, and a cross that stands for the parameters. Returns how much
    /// of each clip shows there; the preview plays that mix.
    /// </summary>
    private float[] DrawBlendPlot(string state, BlendSpaceSettings blend, bool plane)
    {
        // Numbered, so that a clip in two places keeps two weights.
        var space = new BlendSpace(blend with { Points = [.. blend.Points.Select((point, index) => point with { Clip = $"{index}" })] }, [], int.Parse);
        space.Update(_animatorPreviewAt.X, _animatorPreviewAt.Y);
        var weights = new float[blend.Points.Length];
        for (var index = 0; index < space.Count; index++) weights[space.ClipAt(index)] = space.Weights[index];

        var origin = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, (plane ? 190 : 64) * Scale);
        ImGui.InvisibleButton("##plot", size);
        var (hovered, held) = (ImGui.IsItemHovered(), ImGui.IsItemActive());
        // The range stays while something is dragged, or it would run away from the pointer.
        if (!held || _blendRange is null)
        {
            var (low, high) = (new Vector2(blend.Points.Min(point => point.X), blend.Points.Min(point => point.Y)), new Vector2(blend.Points.Max(point => point.X), blend.Points.Max(point => point.Y)));
            var margin = Vector2.Max((high - low) * .2f, new(.5f));
            _blendRange = new(low - margin, high.X + margin.X, high.Y + margin.Y);
        }
        var range = _blendRange.Value;
        var (from, span) = (new Vector2(range.X, range.Y), new Vector2(range.Z - range.X, range.W - range.Y));
        var mouse = ImGui.GetIO().MousePos;
        var under = from + (mouse - origin) / size * span;
        if (plane) under.Y = from.Y + (origin.Y + size.Y - mouse.Y) / size.Y * span.Y;
        else under.Y = 0;
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            _blendPoint = Array.FindIndex(blend.Points, point => Vector2.Distance(Place(new(point.X, point.Y)), mouse) < 9 * Scale);
        if (held && _blendPoint >= 0 && _blendPoint < blend.Points.Length && ImGui.IsMouseDragging(ImGuiMouseButton.Left))
        {
            var moved = _blendPoint;
            var place = new Vector2(MathF.Round(under.X, 2), MathF.Round(under.Y, 2));
            ChangeAnimator(now => AnimatorControllerEditing.ChangeState(now, _animatorPlace, state, item => item with
            {
                Blend = item.Blend! with { Points = [.. item.Blend.Points.Select((point, index) => index == moved ? point with { X = place.X, Y = place.Y } : point)] },
            }));
        }
        else if (held && _blendPoint < 0) _animatorPreviewAt = under;

        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(origin, origin + size, Paint(Palette.Field), 5 * Scale);
        draw.AddRect(origin, origin + size, Paint(Palette.Border), 5 * Scale);
        draw.PushClipRect(origin, origin + size, true);
        var axis = Place(Vector2.Zero);
        draw.AddLine(new(axis.X, origin.Y), new(axis.X, origin.Y + size.Y), Paint(Palette.InputBorder));
        draw.AddLine(new(origin.X, axis.Y), new(origin.X + size.X, axis.Y), Paint(Palette.InputBorder));
        for (var index = 0; index < blend.Points.Length; index++)
        {
            var at = Place(new(blend.Points[index].X, blend.Points[index].Y));
            draw.AddCircleFilled(at, (4 + 7 * weights[index]) * Scale, ImGui.GetColorU32(Accent with { W = .35f + .65f * weights[index] }));
            draw.AddText(at + new Vector2(-ImGui.CalcTextSize(blend.Points[index].Clip).X / 2, (plane || index % 2 == 0 ? 10 : -26) * Scale), Paint(Palette.Text), blend.Points[index].Clip);
        }
        var cross = Place(_animatorPreviewAt);
        var reach = 8 * Scale;
        draw.AddLine(cross - new Vector2(reach, 0), cross + new Vector2(reach, 0), ImGui.GetColorU32(Warning), 2 * Scale);
        draw.AddLine(cross - new Vector2(0, reach), cross + new Vector2(0, reach), ImGui.GetColorU32(Warning), 2 * Scale);
        draw.PopClipRect();
        PlainText(Muted, plane ? FormattableString.Invariant($"{blend.ParameterX} {_animatorPreviewAt.X:0.00}, {blend.ParameterY} {_animatorPreviewAt.Y:0.00}")
            : FormattableString.Invariant($"{blend.ParameterX} {_animatorPreviewAt.X:0.00}"));
        ImGui.SetItemTooltip("Drag the cross to try other values, and a dot to move its clip.");
        return weights;

        Vector2 Place(Vector2 value)
        {
            var share = (value - from) / span;
            return origin + new Vector2(share.X * size.X, plane ? (1 - share.Y) * size.Y : size.Y / 2);
        }
    }

    private void DrawPreviewButton(AnimatorStateSettings state)
    {
        if (_animatorPreview is not null)
        {
            if (EditorWidgets.Action("Stop preview")) EndAnimatorPreview();
            return;
        }
        var character = AnimatorCharacter();
        ImGui.BeginDisabled(character is null);
        if (EditorWidgets.Action("Play preview")) BeginAnimatorPreview(character!, state);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            EditorWidgets.SetTooltip(character is null ? "Add an object with an Animator to the scene to see the state on it." : $"Plays this state on {character.Name} in the scene view.");
    }

    private void BeginAnimatorPreview(Node node, AnimatorStateSettings state)
    {
        if (_graphics.InstanceFor(node) is not { } model) return;
        StopAvatarPreview();
        var alone = new AnimatorController { Parameters = _animatorController!.Parameters, Base = new() { States = [state] } };
        // The scene view poses only skins, so that no pose ends up in the scene. A character of rigid parts needs its nodes moved.
        var animator = new Animator(model is { HasSkins: false, Data: { } data } ? ModelInstance.Bind(data, node) : model);
        animator.SetController(alone, _ => { });
        _animatorPreview = (node, model, animator, state);
    }

    /// <summary>Puts the nodes back where the scene has them. It runs before anything of the frame reads or edits the scene.</summary>
    private void HideAnimatorPreview()
    {
        foreach (var (node, position, rotation, scale) in _animatorPreviewRest)
            (node.Transform.Position, node.Transform.Rotation, node.Transform.Scale) = (position, rotation, scale);
        _animatorPreviewRest.Clear();
    }

    /// <summary>Moves the preview on and leaves its pose on the nodes for the draw. A state that was edited, or a character that was bound again, starts it over.</summary>
    private void ShowAnimatorPreview()
    {
        if (_animatorPreview is not { } preview) return;
        var state = _animatorController is null || _animatorState is null ? null : AnimatorControllerEditing.Machine(_animatorController, _animatorPlace)?.Find(_animatorState);
        if (!Editing || state is null || state.Machine is not null)
        {
            EndAnimatorPreview();
            return;
        }
        if (_graphics.InstanceFor(preview.Node) is not { } model)
        {
            _animatorPreview = null;
            return;
        }
        if (model != preview.Source || state != preview.State)
        {
            BeginAnimatorPreview(preview.Node, state);
            preview = _animatorPreview!.Value;
        }
        if (state.Blend is { } blend)
        {
            preview.Animator.SetFloat(blend.ParameterX, _animatorPreviewAt.X);
            if (!string.IsNullOrEmpty(blend.ParameterY)) preview.Animator.SetFloat(blend.ParameterY, _animatorPreviewAt.Y);
        }
        foreach (var node in SceneEditing.Traverse(preview.Node))
            _animatorPreviewRest.Add((node, node.Transform.Position, node.Transform.Rotation, node.Transform.Scale));
        preview.Animator.Advance(Time.Delta);
    }

    private void EndAnimatorPreview()
    {
        if (_animatorPreview is not { } preview) return;
        _animatorPreview = null;
        if (_graphics.InstanceFor(preview.Node) is { } model && preview.Node.Components?.Animator is { } settings) _editScene.CreateAnimator(settings, model, report: false);
    }
}
