using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

// The second row of the toolbar during Play: the recording, to look back at while the game is paused and to save from.
internal sealed partial class EditorApp
{
    private const string RecordingDialog = "Save recording";
    private readonly PlayRecorder _playRecorder = new();
    private string _recordingName = "";
    /// <summary>The nodes to save; none is the whole scene.</summary>
    private Node[] _recordingNodes = [];
    private bool _recordingClip = true;

    private float TimelineHeight => _play is not null && (_playRecorder.Enabled || _playRecorder.HasFrames) ? 34 * Scale : 0;

    private void UpdatePlayRecorder()
    {
        Try(() => _playRecorder.Update(_play is { Started: true, Loading.Active: not null } play ? play.Services : null, _playClock, Time.UnscaledDelta));
        if (!_playRecorder.ShowsPast || Session.Tape is null) return;
        Session.Stop();
        Report("Looking back ended the session: no replay can follow a game that goes back.");
    }

    private void DrawRecordButton()
    {
        var on = _playRecorder.Enabled;
        if (on) ImGui.PushStyleColor(ImGuiCol.Text, Error);
        if (EditorWidgets.IconButton(on ? EditorIcon.CircleDot : EditorIcon.Circle, on ? "Stop recording" : "Record the game, to look back and to save clips", _play is not null)) _playRecorder.Toggle();
        if (on) ImGui.PopStyleColor();
    }

    private void DrawPlayTimeline()
    {
        if (TimelineHeight == 0) return;
        var recorder = _playRecorder;
        ImGui.SetCursorPos(new(10 * Scale, BarHeight - TimelineHeight));
        if (!recorder.HasFrames)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(EditorPalette.Muted, "Recording starts with the next step of the game.");
            return;
        }
        var (back, forward) = (recorder.Speed < 0, recorder.Speed > 0);
        if (EditorWidgets.IconButton(back ? EditorIcon.Pause : EditorIcon.Rewind, back ? "Stop here" : "Run back")) Run(back ? 0 : -1);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(forward ? EditorIcon.Pause : EditorIcon.Play, forward ? "Hold here" : "Run forward to where the game was paused", recorder.ShowsPast)) Run(forward ? 0 : 1);
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.Undo2, "Back to where the game was paused", recorder.ShowsPast)) recorder.Return();
        ImGui.SameLine();

        var save = EditorWidgets.ToolbarWidth(EditorIcon.Save, "Save…");
        var text = FormattableString.Invariant($"{recorder.Cursor - recorder.End:0.00} s   {recorder.End - recorder.Begin:0.0} s, {recorder.Bytes / 1048576f:0.0} MB");
        var button = EditorWidgets.RowHeight * Scale + ImGui.GetStyle().ItemSpacing.X;
        var strip = MathF.Max(60 * Scale, ImGui.GetContentRegionAvail().X - save - 3 * button - 210 * Scale);
        DrawRecordingStrip(new(strip, EditorWidgets.RowHeight * Scale));
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        var left = ImGui.GetCursorPosX();
        ImGui.TextUnformatted(text);
        ImGui.SameLine(left + 200 * Scale);
        if (EditorWidgets.IconButton(EditorIcon.ArrowRightFromLine, "Save from here on")) recorder.MarkFrom();
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.ArrowRightToLine, "Save up to here")) recorder.MarkTo();
        ImGui.SameLine();
        if (EditorWidgets.IconButton(EditorIcon.X, "Save all of it", recorder.From is not null || recorder.To is not null)) recorder.ClearMarks();
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Save, "Save…"))
        {
            Pause();
            ChooseRecording(SelectedInView());
            ImGui.OpenPopup(RecordingDialog);
        }
        DrawRecordingDialog();

        void Run(float speed)
        {
            Pause();
            recorder.Speed = speed;
        }
    }

    private void Pause()
    {
        if (_playClock is { Paused: false } clock) clock.TogglePause();
    }

    /// <summary>The recording from its oldest to its newest moment. A press or drag pauses the game and shows that moment.</summary>
    private void DrawRecordingStrip(Vector2 size)
    {
        var recorder = _playRecorder;
        var min = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##recording", size);
        var length = Math.Max(recorder.End - recorder.Begin, 1e-3);
        if (ImGui.IsItemActive())
        {
            Pause();
            recorder.Speed = 0;
            recorder.Seek(recorder.Begin + Math.Clamp((ImGui.GetMousePos().X - min.X) / size.X, 0, 1) * length);
        }
        else if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort))
            EditorWidgets.SetTooltip("Drag to look back. Resume goes on from the moment that is shown.\nParticles, sounds, painted textures and cloth do not go back.");
        var draw = ImGui.GetWindowDrawList();
        var (top, bottom) = (min.Y + size.Y * 0.3f, min.Y + size.Y * 0.7f);
        draw.AddRectFilled(new(min.X, top), new(min.X + size.X, bottom), ImGui.GetColorU32(ImGuiCol.Border), 3 * Scale);
        draw.AddRectFilled(new(At(recorder.From ?? recorder.Begin), top), new(At(recorder.To ?? recorder.End), bottom), ImGui.GetColorU32(ImGuiCol.SliderGrab), 3 * Scale);
        var cursor = At(recorder.Cursor);
        draw.AddRectFilled(new(cursor - 1.5f * Scale, min.Y + 2 * Scale), new(cursor + 1.5f * Scale, min.Y + size.Y - 2 * Scale), ImGui.GetColorU32(ImGuiCol.Text));

        float At(double seconds) => min.X + (float)Math.Clamp((seconds - recorder.Begin) / length, 0, 1) * size.X;
    }

    private void ChooseRecording(Node[] nodes)
    {
        _recordingNodes = nodes;
        _recordingName = $"Recordings/{string.Concat((nodes.FirstOrDefault()?.Name ?? Path.GetFileName(_sceneName)).Split(Path.GetInvalidFileNameChars())).Trim()}";
    }

    private static string RecordingLabel(Node[] nodes) => nodes.Length switch { 0 => "Whole scene", 1 => nodes[0].Name, _ => $"{nodes[0].Name} and {nodes.Length - 1} more" };

    private void DrawRecordingDialog()
    {
        if (!EditorWidgets.BeginDialog(RecordingDialog, 420)) return;
        ImGui.TextColored(EditorPalette.Muted, "Object");
        ImGui.SetNextItemWidth(-1);
        // The hierarchy shows the scene as it is saved. This list also has what scripts spawned.
        if (EditorWidgets.BeginCombo("##recordingObject", RecordingLabel(_recordingNodes)))
        {
            if (SelectedInView() is { Length: > 0 } selected && EditorWidgets.SelectionRow($"Selection: {RecordingLabel(selected)}")) ChooseRecording(selected);
            if (EditorWidgets.SelectionRow("Whole scene")) ChooseRecording([]);
            foreach (var node in Scene.Root.Children)
                if (EditorWidgets.SelectionRow($"{node.Name}##{node.Id}", _recordingNodes is [var only] && only == node)) ChooseRecording([node]);
            ImGui.EndCombo();
        }
        EditorWidgets.Toggle("As an animation clip", ref _recordingClip);
        EditorWidgets.EmptyState(_recordingClip ? "A model with one clip, for an Animator or a cutscene." : "A replay file, for App.LoadReplay and App.Replay.");
        ImGui.TextColored(EditorPalette.Muted, "Name under Assets/");
        ImGui.SetNextItemWidth(-1);
        EditorWidgets.InputText("##recordingName", ref _recordingName, 512);
        var key = _recordingName.Trim() + (_recordingClip ? ".glb" : Recording.Extension);
        if (File.Exists(Path.Combine(_project.Assets, key))) EditorWidgets.EmptyState("This replaces the file of that name.");
        if (EditorWidgets.Dialog("Save", EditorTone.Primary, _recordingName.Trim().Length > 0))
        {
            Try(() =>
            {
                Report($"Saved {_playRecorder.Save(key, [.. _recordingNodes.Select(static node => node.Id)])}");
                RefreshLists();
            });
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (EditorWidgets.CancelDialog()) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }
}
