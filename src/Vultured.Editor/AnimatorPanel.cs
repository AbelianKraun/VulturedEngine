using System.Numerics;
using ImGuiNET;
using Vultured.Player;

namespace Vultured.Editor;

/// <summary>
/// The Animator window: the controller of a character as boxes and arrows, its parameters and blend spaces and, while the game
/// plays, what the character does with them. An edit is written to the file when the pointer lets go.
/// </summary>
internal sealed partial class EditorApp
{
    private const string AnimatorWindow = "Animator";
    private const int AnimatorUndoSteps = 100;

    private bool _animatorOpen;
    private bool _animatorFocused;
    private string? _animatorKey;
    private AnimatorController? _animatorController;
    private OpenFile? _animatorFile;
    private double _nextAnimatorSync;
    private bool _animatorUnsaved;
    private double _nextAnimatorSave;
    private readonly List<AnimatorController> _animatorUndo = [], _animatorRedo = [];
    private MachinePlace _animatorPlace;
    // What is selected in the open machine: a state or an arrow.
    private string? _animatorState;
    private int? _animatorArrow;
    private (string Model, ImportedModel? Data, string[] Clips, string[] Bones)? _animatorModel;
    private (AnimatorController Controller, AnimatorControllerProblem[] Problems)? _animatorProblems;
    private Guid? _liveCharacter;
    /// <summary>The text field that is being typed in, in the Animator, Logic graph and Dialogue windows.</summary>
    private readonly TextDraft _textField = new();

    /// <summary>Opens a controller, or the window alone for null.</summary>
    private void OpenAnimator(string? key)
    {
        if (key is not null && key != _animatorKey)
        {
            _textField.Commit();
            SaveAnimator();
            var file = new OpenFile(_assets.TextureFile(key));
            // One that cannot be read throws, and the window does not come up over what explains it.
            var controller = _assets.ReadAnimatorController(key);
            CloseAnimatorAsset();
            (_animatorKey, _animatorController, _animatorFile) = (key, controller, file);
        }
        _animatorOpen = true;
        ImGui.SetWindowFocus(AnimatorWindow);
    }

    private bool AnimatorEditable => Editing && _animatorFile?.Error is null;

    private void CloseAnimatorAsset()
    {
        EndAnimatorPreview();
        (_animatorKey, _animatorController, _animatorFile, _animatorUnsaved) = (null, null, null, false);
        _animatorUndo.Clear();
        _animatorRedo.Clear();
        (_animatorModel, _animatorProblems) = (null, null);
        ShowMachine(default);
    }

    private void ShowMachine(MachinePlace place)
    {
        (_animatorPlace, _animatorState, _animatorArrow, _animatorLink, _animatorCanvas.FrameNext) = (place, null, null, null, true);
        EndAnimatorPreview();
    }

    /// <summary>Takes over a controller that something else wrote, and closes one that is gone.</summary>
    private void SyncAnimator()
    {
        if (_animatorKey is not { } key || _animatorUnsaved && !_animatorFile!.Changed || Time.UnscaledTotal < _nextAnimatorSync) return;
        _nextAnimatorSync = Time.UnscaledTotal + .25;
        if (!File.Exists(_assets.TextureFile(key)))
        {
            CloseAnimatorAsset();
            return;
        }
        var controller = _animatorFile!.Read(_animatorController, () => _assets.ReadAnimatorController(key));
        if (ReferenceEquals(controller, _animatorController)) return;
        KeepAnimatorUndo();
        KeepAnimatorArrow(_animatorController!, controller!);
        if (_animatorUnsaved) Report(OpenFile.Overtaken(key), error: true);
        (_animatorController, _animatorUnsaved) = (controller, false);
        RebindAnimators();
    }

    private void SaveAnimator()
    {
        if (!_animatorUnsaved || _animatorKey is not { } key || _animatorController is not { } controller) return;
        // A file that something else holds is tried again, but not at every frame.
        _nextAnimatorSave = Time.UnscaledTotal + 1;
        if (_animatorFile!.Changed) throw OpenFile.Conflict(key);
        using (_project.Lock()) _assets.WriteAnimatorController(key, controller, overwrite: true);
        (_animatorUnsaved, _nextAnimatorSave) = (false, 0);
        _animatorFile!.Written();
        RebindAnimators();
        _scanProject = true;
    }

    /// <summary>Shows the characters of the open scene as the saved controllers start them.</summary>
    private void RebindAnimators()
    {
        _graphics.ForgetAnimatorControllers();
        if (Editing) _graphics.Bind(_editScene);
        _animatorModel = null;
    }

    /// <summary>Puts a changed controller in the place of the open one. All changes of one drag undo together.</summary>
    private void ChangeAnimator(Func<AnimatorController, AnimatorController> change) => Try(() =>
    {
        if (_animatorController is not { } before) return;
        // A change would overwrite what is in the file.
        if (_animatorFile?.Error is { } error) throw new InvalidOperationException($"{_animatorKey} cannot be read. {error}");
        var next = change(before);
        if (ReferenceEquals(next, before)) return;
        next.Validate();
        if (!_animatorUnsaved) KeepAnimatorUndo();
        (_animatorController, _animatorUnsaved) = (next, true);
    });

    private void KeepAnimatorUndo()
    {
        _animatorUndo.Add(_animatorController!);
        if (_animatorUndo.Count > AnimatorUndoSteps) _animatorUndo.RemoveAt(0);
        _animatorRedo.Clear();
    }

    /// <summary>Keeps the chosen transition when it is still there. It is only a number, which would name another one.</summary>
    private void KeepAnimatorArrow(AnimatorController before, AnimatorController after) =>
        _animatorArrow = _animatorArrow is { } arrow ? AnimatorControllerEditing.SameTransition(before, after, _animatorPlace, arrow) : null;

    private void UndoAnimator(bool redo)
    {
        var (from, to) = redo ? (_animatorRedo, _animatorUndo) : (_animatorUndo, _animatorRedo);
        if (!AnimatorEditable || from.Count == 0 || _animatorController is not { } controller) return;
        to.Add(controller);
        KeepAnimatorArrow(controller, from[^1]);
        (_animatorController, _animatorUnsaved) = (from[^1], true);
        from.RemoveAt(from.Count - 1);
        EndAnimatorPreview();
    }

    private void DrawAnimator()
    {
        Try(_textField.Update);
        if (_animatorUnsaved && !_animatorFile!.Changed && !ImGui.IsAnyItemActive() && Time.UnscaledTotal >= _nextAnimatorSave) Try(SaveAnimator);
        Try(SyncAnimator);
        _animatorFocused = false;
        if (!_animatorOpen)
        {
            EndAnimatorPreview();
            return;
        }
        ImGui.SetNextWindowSize(new Vector2(1120, 620) * Scale, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowPos(ImGui.GetIO().DisplaySize * .5f, ImGuiCond.FirstUseEver, new(.5f));
        if (EditorWidgets.BeginPanel(AnimatorWindow, ref _animatorOpen, minimumWidth: 480))
        {
            _animatorFocused = ImGui.IsWindowFocused(ImGuiFocusedFlags.ChildWindows);
            var live = LiveAnimator();
            DrawAnimatorToolbar(live);
            // The toolbar may have opened another one.
            var controller = live?.Animator.Controller ?? _animatorController;
            if (live is null && _animatorFile?.Error is { } error) EditorWidgets.ErrorText($"{_animatorKey} cannot be read. {error}");
            ImGui.Separator();
            if (controller is null) EditorWidgets.EmptyState("Choose an animator controller above, or create one in Assets with New asset.");
            else
            {
                // A character in the game may run another controller than the one that was open.
                if (AnimatorControllerEditing.Machine(controller, _animatorPlace) is null) ShowMachine(default);
                DrawAnimatorBody(controller, live?.Animator);
            }
        }
        EditorWidgets.EndPanel();
    }

    /// <summary>Wrapped text as it is: ImGui would read a % in a name or a share as a format.</summary>
    private static void PlainText(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
    }

    private void DrawAnimatorBody(AnimatorController controller, Animator? live)
    {
        var space = ImGui.GetContentRegionAvail();
        var (left, right) = (MathF.Min(230 * Scale, space.X * .24f), MathF.Min(320 * Scale, space.X * .36f));
        var gap = ImGui.GetStyle().ItemSpacing.X;
        ImGui.BeginChild("##animatorData", new Vector2(left, 0));
        ImGui.BeginDisabled(live is null && !AnimatorEditable);
        DrawAnimatorLayerList(controller, live);
        DrawAnimatorParameterList(controller, live);
        ImGui.EndDisabled();
        ImGui.EndChild();
        // The lists may have changed it, and the open layer may be one that only the new controller has.
        controller = live?.Controller ?? _animatorController ?? controller;
        if (AnimatorControllerEditing.Machine(controller, _animatorPlace) is null) ShowMachine(default);
        ImGui.SameLine();
        ImGui.BeginChild("##animatorCanvas", new Vector2(MathF.Max(120 * Scale, space.X - left - right - gap * 2), 0), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        DrawMachinePath();
        DrawAnimatorCanvas(controller, MachineOf(controller, live), live is null && AnimatorEditable);
        ImGui.EndChild();
        controller = live?.Controller ?? _animatorController ?? controller;
        if (AnimatorControllerEditing.Machine(controller, _animatorPlace) is null) ShowMachine(default);
        ImGui.SameLine();
        ImGui.BeginChild("##animatorDetails");
        if (live is not null) DrawAnimatorLive(controller, live);
        ImGui.BeginDisabled(live is not null || !AnimatorEditable);
        DrawAnimatorDetails(controller);
        ImGui.EndDisabled();
        ImGui.EndChild();
    }

    /// <summary>The running machine of the open layer.</summary>
    private AnimatorStateMachine? MachineOf(AnimatorController controller, Animator? live) => live is null ? null
        : _animatorPlace.Layer == 0 ? live.StateMachine : live.FindLayer(controller.Layers[_animatorPlace.Layer - 1].Name)?.Machine;

    private void DrawAnimatorToolbar((Node Node, Animator Animator)? live)
    {
        if (live is { } running)
        {
            ImGui.SetNextItemWidth(240 * Scale);
            if (EditorWidgets.BeginCombo("##character", running.Node.Name))
            {
                foreach (var (node, _) in ControlledCharacters())
                    if (EditorWidgets.SelectionRow($"{node.Name}##{node.Id}", node == running.Node))
                    {
                        _liveCharacter = node.Id;
                        if (SceneEditing.Traverse(_editScene.Root).Any(item => item.Id == node.Id)) _selection.Replace(node.Id);
                        // A spawned character is not in the edited scene. The selection would hide it, so it goes.
                        else _selection.Replace();
                    }
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(EditorPalette.Green, "Live");
            ImGui.SameLine();
            ImGui.TextColored(Muted, "Parameters can be changed until Stop; states and transitions are edited when the game is stopped.");
            return;
        }
        var key = _animatorKey;
        ImGui.SetNextItemWidth(240 * Scale);
        if (EditorWidgets.BeginCombo("##controller", key ?? "Choose a controller"))
        {
            foreach (var asset in _assetFiles.Where(ProjectAssets.IsAnimatorController))
                if (EditorWidgets.SelectionRow(asset, asset == key)) key = asset;
            ImGui.EndCombo();
        }
        if (key != _animatorKey) Try(() => OpenAnimator(key));
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Undo2, $"Undo ({ShortcutLabel(EditorCommand.Undo)} in this window)", AnimatorEditable && _animatorUndo.Count > 0)) UndoAnimator(redo: false);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Redo2, $"Redo ({ShortcutLabel(EditorCommand.Redo)} in this window)", AnimatorEditable && _animatorRedo.Count > 0)) UndoAnimator(redo: true);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Maximize, "Show every state")) _animatorCanvas.FrameNext = true;
        if (_animatorController is null) return;
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        if (_play is not null) ImGui.TextColored(Muted, "No character in the game runs a controller.");
        else ImGui.TextColored(Muted, "Right-click to add. Drag from the dot of a state to another to connect them.");
    }

    /// <summary>The steps from the layer to the open machine, each of them a way back.</summary>
    private void DrawMachinePath()
    {
        var steps = _animatorPlace.Steps;
        var name = _animatorPlace.Layer == 0 ? AnimatorController.BaseName : "Layer";
        if (EditorWidgets.TextButton($"{name}##root", steps.Length == 0 ? EditorPalette.Color(Palette.Text) : Accent, "Show the machine of the layer") && steps.Length > 0) ShowMachine(_animatorPlace with { Path = "" });
        for (var index = 0; index < steps.Length; index++)
        {
            ImGui.SameLine();
            ImGui.TextColored(Muted, "/");
            ImGui.SameLine();
            var last = index == steps.Length - 1;
            if (EditorWidgets.TextButton($"{steps[index]}##{index}", last ? EditorPalette.Color(Palette.Text) : Accent, "Show this machine") && !last)
                ShowMachine(_animatorPlace with { Path = string.Join('/', steps[..(index + 1)]) });
        }
    }

    private void DrawAnimatorLayerList(AnimatorController controller, Animator? live)
    {
        EditorWidgets.Section(EditorIcon.Layers, "Layers");
        for (var index = 0; index <= controller.Layers.Length; index++)
        {
            var name = index == 0 ? AnimatorController.BaseName : controller.Layers[index - 1].Name;
            var weight = index == 0 ? 1 : live?.FindLayer(name)?.Weight ?? controller.Layers[index - 1].Weight;
            if (EditorWidgets.SelectionRow($"{name}{(index == 0 ? "" : $"  {weight:P0}")}###layer{index}", _animatorPlace.Layer == index)) ShowMachine(new(index));
        }
        if (live is not null) return;
        if (EditorWidgets.Action("Add layer"))
        {
            ChangeAnimator(now => now with
            {
                Layers = [.. now.Layers, new()
                {
                    Name = Unused("Upper body", now.Layers.Select(layer => layer.Name)),
                    Machine = new() { States = [new() { Name = "Empty" }] },
                }],
            });
            ShowMachine(new(_animatorController!.Layers.Length));
        }
        ImGui.SetItemTooltip("Plays over the layers above it in this list. A state with no motion lets them show.");
    }

    private void DrawAnimatorParameterList(AnimatorController controller, Animator? live)
    {
        EditorWidgets.Section(EditorIcon.SlidersVertical, "Parameters");
        foreach (var parameter in controller.Parameters)
        {
            ImGui.PushID(parameter.Name);
            if (live is not null) DrawLiveParameter(controller, parameter, live);
            else DrawParameter(parameter);
            ImGui.PopID();
        }
        if (live is not null) return;
        if (EditorWidgets.BeginCombo("##add", "Add parameter"))
        {
            foreach (var kind in Enum.GetValues<AnimatorParameterKind>())
                if (EditorWidgets.SelectionRow(kind.ToString())) ChangeAnimator(now => AnimatorControllerEditing.AddParameter(now, kind));
            ImGui.EndCombo();
        }
    }

    private void DrawParameter(AnimatorControllerParameter parameter)
    {
        var value = parameter.Value;
        if (DrawParameterValue(parameter.Name, parameter.Kind, ref value)) Store(value);
        EditorWidgets.SetItemTooltip($"{parameter.Kind}. The value it starts with. Right-click for more.");
        if (!EditorWidgets.BeginPopupContextItem("Parameter")) return;
        _textField.Field("Name", parameter.Name, typed => ChangeAnimator(now => AnimatorControllerEditing.RenameParameter(now, parameter.Name, typed.Trim())));
        foreach (var kind in Enum.GetValues<AnimatorParameterKind>())
            if (ImGui.MenuItem(kind.ToString(), "", kind == parameter.Kind)) ChangeAnimator(now => AnimatorControllerEditing.ChangeKind(now, parameter.Name, kind));
        ImGui.Separator();
        if (ImGui.MenuItem("Remove")) ChangeAnimator(now => AnimatorControllerEditing.RemoveParameter(now, parameter.Name));
        ImGui.EndPopup();

        void Store(float next) => ChangeAnimator(now => now with { Parameters = [.. now.Parameters.Select(item => item.Name == parameter.Name ? item with { Value = next } : item)] });
    }

    private void DrawLiveParameter(AnimatorController controller, AnimatorControllerParameter parameter, Animator live)
    {
        var name = parameter.Name;
        var changed = true;
        switch (parameter.Kind)
        {
            case AnimatorParameterKind.Float:
                var value = live.GetFloat(name);
                // As far as the conditions and the blend spaces look at it.
                var marks = controller.Machines.SelectMany(item => AnimatorGraph.Of(item.Machine).States).SelectMany(state =>
                    (state.Settings.Blend is { } blend ? blend.Points.Select(point => blend.ParameterX == name ? point.X : blend.ParameterY == name ? point.Y : 0) : [])
                    .Concat(state.Transitions.SelectMany(transition => transition.Settings.Conditions).Where(condition => condition.Parameter == name).Select(condition => condition.Value * 1.5f)))
                    .Append(value).Append(0).ToArray();
                if (EditorWidgets.SliderFloat($"{name}##live", ref value, marks.Min(), MathF.Max(marks.Max(), marks.Min() + 1))) live.SetFloat(name, value);
                else changed = false;
                break;
            case AnimatorParameterKind.Int:
                var whole = live.GetInt(name);
                if (EditorWidgets.DragInt($"{name}##live", ref whole, 0.1f)) live.SetInt(name, whole);
                else changed = false;
                break;
            case AnimatorParameterKind.Bool:
                var on = live.GetBool(name);
                if (EditorWidgets.CheckProperty($"{name}##live", ref on)) live.SetBool(name, on);
                else changed = false;
                break;
            default:
                EditorWidgets.PropertyValue(name);
                if (EditorWidgets.Action(live.GetBool(name) ? "Waiting…" : "Set")) live.SetTrigger(name);
                else changed = false;
                ImGui.SetItemTooltip("Sets the trigger. It waits until a transition uses it.");
                break;
        }
        if (changed) Session.Touch($"the parameter {name}");
    }

    private IEnumerable<(Node Node, Animator Animator)> ControlledCharacters() => _play is null ? []
        : _play.Animators.Where(entry => entry.Value.Controller is not null).Select(entry => (entry.Key, entry.Value));

    /// <summary>
    /// The character the window follows while the game plays: the selected object or one above it, else the one chosen here,
    /// else the first with the open controller.
    /// </summary>
    private (Node Node, Animator Animator)? LiveAnimator()
    {
        var characters = ControlledCharacters().ToArray();
        if (characters.Length == 0) return null;
        if (_selection.Active is { } active)
            for (var node = SceneEditing.Traverse(_editScene.Root).FirstOrDefault(node => node.Id == active); node is not null; node = node.Parent)
                if (Array.Find(characters, item => item.Node.Id == node.Id) is { Node: not null } selected) return selected;
        if (Array.Find(characters, item => item.Node.Id == _liveCharacter) is { Node: not null } chosen) return chosen;
        return Array.Find(characters, item => item.Node.Components?.Animator?.Controller == _animatorKey) is { Node: not null } same ? same : characters[0];
    }

    private void DrawAnimatorLive(AnimatorController controller, Animator live)
    {
        EditorWidgets.Section(EditorIcon.Play, "Now");
        foreach (var layer in live.Layers)
        {
            if (layer.Machine is not { } machine) continue;
            var transition = machine.Transition;
            PlainText(ImGui.GetStyle().Colors[(int)ImGuiCol.Text], transition is { } moving ? $"{layer.Name}: {moving.From} to {moving.To}" : $"{layer.Name}: {(machine.State.Length > 0 ? machine.State : "no state")}");
            ImGui.ProgressBar(transition?.Progress ?? Pass(machine), new Vector2(-1, 6 * Scale), "");
            PlainText(Muted, transition is { } blend ? FormattableString.Invariant($"{blend.Progress:P0} of {blend.Duration:0.##} s") : float.IsFinite(machine.Passes) ? FormattableString.Invariant($"Pass {machine.Passes:0.00}") : "Played");
        }
        if (MachineOf(controller, live) is not { } open) return;
        DrawChanges(open.History.Reverse().Select(change => ((double)(live.Time - change.Time), change.From.Length == 0 ? change.To : $"{change.From} to {change.To}", change.Reason)));
    }

    /// <summary>What a running graph did, the last first.</summary>
    private void DrawChanges(IEnumerable<(double Ago, string What, string Reason)> changes)
    {
        EditorWidgets.Section(EditorIcon.Clock, "Last changes");
        if (ImGui.BeginChild("##history", new Vector2(0, MathF.Min(220 * Scale, ImGui.GetContentRegionAvail().Y * .5f)), ImGuiChildFlags.Borders))
            foreach (var (ago, what, reason) in changes)
            {
                PlainText(Muted, FormattableString.Invariant($"{ago:0.0} s ago"));
                PlainText(ImGui.GetStyle().Colors[(int)ImGuiCol.Text], what);
                PlainText(Muted, reason);
            }
        ImGui.EndChild();
    }

    /// <summary>How far a state is in its present pass. One that has played stays full.</summary>
    private static float Pass(AnimatorStateMachine machine) => machine.Layer.Finished || !float.IsFinite(machine.Passes) ? 1 : machine.Passes - MathF.Floor(machine.Passes);
}
