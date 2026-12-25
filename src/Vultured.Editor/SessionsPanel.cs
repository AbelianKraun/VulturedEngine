using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

// The list of recorded sessions, with their replay, trimming and tests.
internal sealed partial class EditorApp
{
    private const string SessionsWindow = "Sessions";
    private const string SessionTestDialog = "Make a test";

    private bool _sessionsOpen;
    /// <summary>Null when the folder has to be read again. A file that does not read has an error instead of a recording.</summary>
    private (string Path, SessionRecording? Recording, string Error)[]? _sessionFiles;
    private string? _selectedSession;
    private float _sessionStart;
    private float _sessionKeep = 10;
    private Task<string>? _sessionJob;
    private string _sessionJobText = "";
    private string _sessionTestName = "";
    private bool _sessionTestSame = true;
    private bool _sessionTestProblems = true;
    private readonly List<SessionCheck> _sessionChecks = [];
    private string _sessionError = "";

    private void DrawSessions()
    {
        FinishSessionJob();
        if (!_sessionsOpen) return;
        if (_assetsDockId != 0) ImGui.SetNextWindowDockID(_assetsDockId, ImGuiCond.FirstUseEver);
        else ImGui.SetNextWindowSize(new Vector2(820, 320) * Scale, ImGuiCond.FirstUseEver);
        if (EditorWidgets.BeginPanel(SessionsWindow, ref _sessionsOpen))
        {
            var files = _sessionFiles ??= ReadSessions();
            if (EditorWidgets.Toolbar(EditorIcon.RotateCw, "Look again")) _sessionFiles = null;
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            EditorWidgets.ColoredText(Muted, _sessionJob is not null ? _sessionJobText : Session.State switch
            {
                PlaySessionState.Recording => FormattableString.Invariant($"Recording, {Session.Seconds:0.0} s"),
                PlaySessionState.Replaying => FormattableString.Invariant($"Replaying, {Session.Seconds:0.0} of {Session.Last!.Duration:0.0} s")
                    + (Session.Divergence is null ? "" : ", not the same any more"),
                _ => "Every recording replays the input in a game that starts over.",
            });
            ImGui.Separator();
            if (files.Length == 0) EditorWidgets.EmptyState("No recordings yet. The film button beside Play records a session.");
            else
            {
                ImGui.BeginChild("##sessionRows", new(ImGui.GetContentRegionAvail().X * .42f, 0));
                foreach (var file in files)
                {
                    var color = file.Recording is { IsComplete: true, Failure: null } ? EditorPalette.Color(Palette.Text) : Warning;
                    ImGui.PushStyleColor(ImGuiCol.Text, color);
                    if (EditorWidgets.SelectionRow(EditorWidgets.Label(EditorIcon.Film, Path.GetFileNameWithoutExtension(file.Path)) + "###" + file.Path, _selectedSession == file.Path))
                        (_selectedSession, _sessionStart) = (file.Path, 0);
                    ImGui.PopStyleColor();
                }
                ImGui.EndChild();
                ImGui.SameLine();
                ImGui.BeginChild("##sessionDetails");
                var selected = Array.Find(files, file => file.Path == _selectedSession);
                if (selected.Path is null) EditorWidgets.EmptyState("Select a recording to replay it.");
                else if (selected.Recording is { } recording) DrawSessionDetails(selected.Path, recording);
                else EditorWidgets.WrappedText(selected.Error);
                ImGui.EndChild();
            }
        }
        EditorWidgets.EndPanel();
    }

    private (string, SessionRecording?, string)[] ReadSessions() => [.. SessionFiles.List(_project).Select(file =>
    {
        try { return (file.FullName, (SessionRecording?)SessionFiles.Read(file.FullName), ""); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { return (file.FullName, null, error.Message); }
    })];

    private void DrawSessionDetails(string path, SessionRecording recording)
    {
        ImGui.TextUnformatted(FormattableString.Invariant($"{recording.Duration:0.0} s, {recording.Frames} frames, {recording.Bytes / 1024.0:0.0} KB"));
        EditorWidgets.ColoredText(Muted, $"{string.Join(", ", recording.Additive.Prepend(recording.Scene))}, {recording.Width} x {recording.Height}, "
            + (recording.HasState ? "from the middle of a game" : "from the start"));
        if (recording.Failure is { } failure) EditorWidgets.ErrorText(failure.Split('\n')[0].Trim());
        else if (!recording.IsComplete) ImGui.TextColored(Warning, "It breaks off: the game crashed, was ended, or still runs.");

        var blocked = CommandUnavailable(EditorCommand.PlayStop) ?? (_job is null ? null : "Wait for the current task to finish.");
        void TellBlocked()
        {
            if (blocked is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled | ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(blocked);
        }
        if (EditorWidgets.Toolbar(EditorIcon.Play, "Replay", EditorTone.Primary, blocked is null)) Try(() => ReplaySession(recording));
        TellBlocked();
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.SkipForward, "Replay to", enabled: blocked is null && _sessionStart > 0)) Try(() => ReplaySession(recording, _sessionStart));
        TellBlocked();
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        EditorWidgets.SliderFloat("##sessionStart", ref _sessionStart, 0, (float)recording.Duration);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort))
            EditorWidgets.SetTooltip("Seconds from the start. The game starts over, runs there as fast as it can and pauses.");
        foreach (var (mark, index) in recording.Marks.Select((mark, index) => (mark, index)))
            if (EditorWidgets.TextButton(FormattableString.Invariant($"{mark.Seconds:0.0} s  {mark.Text}##{index}"), Accent, blocked ?? "Replay to this mark") && blocked is null)
                Try(() => ReplaySession(recording, Math.Max(mark.Seconds, 1e-3)));

        ImGui.Separator();
        var free = _sessionJob is null;
        if (EditorWidgets.Toolbar(EditorIcon.FileCode, "Make a test…", enabled: free && recording.Frames > 0))
        {
            var stem = string.Concat(Path.GetFileNameWithoutExtension(path).Split(' ')[0].Where(char.IsAsciiLetterOrDigit).SkipWhile(char.IsAsciiDigit));
            _sessionTestName = (stem.Length > 0 ? char.ToUpperInvariant(stem[0]) + stem[1..] : "Recorded") + "Session";
            _sessionError = "";
            _sessionChecks.Clear();
            _sessionTestMade = false;
            ImGui.OpenPopup(SessionTestDialog);
        }
        DrawSessionTestDialog(path);
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Trash2, "Delete", enabled: free && Session.State != PlaySessionState.Recording))
        {
            Try(() => File.Delete(path));
            _sessionFiles = null;
        }
        if (EditorWidgets.Toolbar(EditorIcon.ArrowRightToLine, "Keep the last", enabled: free && _sessionKeep > 0 && _sessionKeep < recording.Duration))
            StartSessionJob("Trimming…", async () =>
            {
                var output = SessionFiles.Free(_project, Path.GetFileNameWithoutExtension(path) + " end");
                var report = await SessionRunner.Run(_project, path, _shutdown.Token, _sessionKeep, output);
                if (report.Error is { } error) throw new InvalidOperationException(error);
                return $"Kept the end as {Path.GetFileNameWithoutExtension(output)}." + (report.Divergence is null ? "" : $" It is elsewhere than the long recording from {report.Divergence}.");
            });
        ImGui.SameLine();
        ImGui.SetNextItemWidth(90 * Scale);
        EditorWidgets.DragFloat("##sessionKeep", ref _sessionKeep, 0.1f, 0.1f, 3600, "%.1f s");
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort))
            EditorWidgets.SetTooltip("Plays the saved project up to there without a window, and records the rest from a save of that moment.");
    }

    private void DrawSessionTestDialog(string path)
    {
        if (!EditorWidgets.BeginDialog(SessionTestDialog, 520)) return;
        EditorWidgets.ColoredText(Muted, $"Name of the class in {ScriptSources.TestRoot}/");
        ImGui.SetNextItemWidth(-1);
        EditorWidgets.InputText("##sessionTestName", ref _sessionTestName, 128);
        EditorWidgets.Toggle("The game does exactly the same", ref _sessionTestSame);
        EditorWidgets.Toggle("No script reports a problem", ref _sessionTestProblems);
        ImGui.Separator();
        var selected = SelectedInView();
        for (var index = 0; index < _sessionChecks.Count; index++) DrawSessionCheck(index);
        if (EditorWidgets.Toolbar(EditorIcon.Plus, "Position")) _sessionChecks.Add(new(SessionCheckKind.EndsAt, PathOf(selected), selected is [var node, ..] ? node.WorldMatrix.Translation : default));
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip("Starts with the selected object and where it is now, such as at the end of a replay.");
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Plus, "Value of a behaviour")) _sessionChecks.Add(new(SessionCheckKind.Value, PathOf(selected), Member: selected is [{ Behaviours: [var type, ..] }, ..] ? type[(type.LastIndexOf('.') + 1)..] + "." : ""));
        if (_sessionError.Length > 0) EditorWidgets.ErrorText(_sessionError);
        if (EditorWidgets.Dialog("Create", EditorTone.Primary, _sessionJob is null && _sessionTestName.Length > 0))
        {
            var (name, checks, same, problems) = (_sessionTestName.Trim(), _sessionChecks.ToArray(), _sessionTestSame, _sessionTestProblems);
            _sessionError = "";
            StartSessionJob("Making the test…", async () => $"Wrote {await SessionTests.Create(_project, path, name, checks, same, problems, _shutdown.Token)}. Run it in View, Tests.");
        }
        ImGui.SameLine();
        if (EditorWidgets.CancelDialog() || _sessionTestMade) ImGui.CloseCurrentPopup();
        _sessionTestMade = false;
        ImGui.EndPopup();
    }

    private bool _sessionTestMade;

    private void DrawSessionCheck(int index)
    {
        var check = _sessionChecks[index];
        ImGui.PushID(index);
        var node = check.Node;
        ImGui.SetNextItemWidth(130 * Scale);
        if (EditorWidgets.InputTextWithHint("##node", "Node or path", ref node, 256)) check = check with { Node = node };
        ImGui.SameLine();
        if (check.Kind == SessionCheckKind.Value)
        {
            var (member, value) = (check.Member, check.Value);
            ImGui.SetNextItemWidth(170 * Scale);
            if (EditorWidgets.InputTextWithHint("##member", "Door.Open", ref member, 256)) check = check with { Member = member.Trim() };
            ImGui.SameLine();
            ImGui.SetNextItemWidth(100 * Scale);
            if (EditorWidgets.InputTextWithHint("##value", "true", ref value, 256)) check = check with { Value = value };
        }
        else
        {
            ImGui.SetNextItemWidth(90 * Scale);
            if (EditorWidgets.BeginCombo("##kind", check.Kind == SessionCheckKind.EndsAt ? "ends at" : "comes to"))
            {
                if (EditorWidgets.SelectionRow("ends at", check.Kind == SessionCheckKind.EndsAt)) check = check with { Kind = SessionCheckKind.EndsAt };
                if (EditorWidgets.SelectionRow("comes to", check.Kind == SessionCheckKind.Reaches)) check = check with { Kind = SessionCheckKind.Reaches };
                ImGui.EndCombo();
            }
            ImGui.SameLine();
            var position = check.Position;
            ImGui.SetNextItemWidth(200 * Scale);
            if (EditorWidgets.DragFloat3("##position", ref position, 0.05f)) check = check with { Position = position };
        }
        ImGui.SameLine();
        var remove = EditorWidgets.IconButton(EditorIcon.X, "Remove this check");
        ImGui.PopID();
        if (remove) _sessionChecks.RemoveAt(index);
        else _sessionChecks[index] = check;
    }

    /// <summary>The name of the first node with those above it, as a test finds it.</summary>
    private static string PathOf(Node[] nodes)
    {
        if (nodes is not [var node, ..]) return "";
        var path = node.Name;
        for (var parent = node.Parent; parent?.Parent is not null; parent = parent.Parent) path = $"{parent.Name}/{path}";
        return path;
    }

    private void StartSessionJob(string text, Func<Task<string>> work)
    {
        if (_sessionJob is not null) return;
        _sessionJobText = text;
        _sessionJob = Task.Run(work, _shutdown.Token);
    }

    private void FinishSessionJob()
    {
        if (_sessionJob is not { IsCompleted: true } done) return;
        _sessionJob = null;
        _sessionFiles = null;
        try
        {
            Report(done.GetAwaiter().GetResult());
            _sessionTestMade = true;
            _tests = null;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _sessionError = error.Message;
            Report(error.Message.Split('\n')[0], error: true);
        }
    }

    private void CloseSessions()
    {
        // The process it started ends with the token.
        try { _sessionJob?.Wait(); }
        catch (AggregateException) { }
    }
}
