namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private const string RecordingArgument = "Name from session_list, or the path of a .session file, absolute or relative to this project.";

    private Operation[] SessionOperations() =>
    [
        Sync("session_list", "List the recorded play sessions of the project, newest first. The editor's Record session button writes them, and so does edit or play with --record.", true, _ => new
        {
            folder = Path.Combine(project.PathOnDisk, SessionFiles.Folder),
            sessions = new SessionList().Read(project).Select(entry => entry.Recording is { } recording ? Describe(entry.Path, recording)
                : new { name = Path.GetFileNameWithoutExtension(entry.Path), error = entry.Error }).ToArray(),
        }),
        Sync("session_info", "Read a recorded play session: how it started, how long it is, the moments marked in it, and the error it ended with.", true, a =>
        {
            var path = SessionFiles.Find(project, a.Text("recording"));
            return Describe(path, SessionFiles.Read(path));
        }, [Value("recording", RecordingArgument)]),
        Async("session_replay", "Play a recorded session without a window, with the scenes and scripts as they are on the disk, and compare the game with the recording after every frame. "
            + "Returns the first frame that differs. The save files of the player stay as they are. Requires a Vulkan device.", false, async (a, token) =>
            await SessionRunner.Run(project, SessionFiles.Find(project, a.Text("recording")), token, validation: a.Flag("validation") ?? false),
            [Value("recording", RecordingArgument), Flag("validation", "Enable the Vulkan validation layers when available.", false)]),
        Async("session_trim", "Make a recording of the last seconds of another, starting with a save of that moment. The divergence it returns is where the new one is visibly elsewhere than the old one, "
            + "because a script keeps something to itself that no save has; the new recording repeats itself all the same.", false, async (a, token) =>
        {
            var from = SessionFiles.Find(project, a.Text("recording"));
            var last = a.Number("seconds") ?? throw new ArgumentException("Set seconds to how much of the end to keep.");
            var output = a.TextOrNull("output") is { } named ? OutputPath(named) : SessionFiles.Free(project, Path.GetFileNameWithoutExtension(from) + " end");
            if (Path.Exists(output)) throw new IOException($"Recording output already exists: {output}");
            var report = await SessionRunner.Run(project, from, token, last, output);
            if (report.Error is { } error && !File.Exists(output)) throw new InvalidOperationException(error);
            return new { recording = Describe(output, SessionFiles.Read(output)), report.Divergence, report.Error };
        }, [Value("recording", RecordingArgument), new("seconds", "number", "How much of the end to keep."),
            Value("output", "File for the new recording, absolute or relative to this project. Without it the recording goes to the list.", false)]),
        Async("session_test", $"Turn a recorded session into a test of the game: a class in {ScriptSources.TestRoot} that plays a copy of the recording in {ScriptSources.TestRoot}/{SessionFiles.TestFolder} and checks what you list. Run it with tests_run.", false, async (a, token) =>
        {
            var tolerance = a.Number("tolerance") ?? 0.1f;
            SessionCheck[] checks =
            [
                .. (a.Strings("ends") ?? []).Select(text => SessionTests.ParsePosition(text, SessionCheckKind.EndsAt, tolerance)),
                .. (a.Strings("reaches") ?? []).Select(text => SessionTests.ParsePosition(text, SessionCheckKind.Reaches, tolerance)),
                .. (a.Strings("values") ?? []).Select(SessionTests.ParseValue),
            ];
            var name = a.Text("name");
            var file = await SessionTests.Create(project, SessionFiles.Find(project, a.Text("recording")), name, checks, a.Flag("divergence") ?? true, a.Flag("noProblems") ?? true, token);
            return new { file, source = Workspace.Read(Path.Combine(project.PathOnDisk, file)) };
        }, [Value("recording", RecordingArgument), Value("name", "Name of the test class, such as StuckDoor."),
            new("ends", "array", "Where nodes have to be at the end, in world space, each as Node=x,y,z. A node is a name or a path such as Level/Door.", false, ElementType: "string"),
            new("reaches", "array", "Where nodes have to come at some moment, each as Node=x,y,z.", false, ElementType: "string"),
            new("values", "array", "Fields or properties of behaviours at the end, each as Node:Behaviour.Field=value.", false, ElementType: "string"),
            new("tolerance", "number", "How far from a position still counts. Defaults to 0.1.", false),
            Flag("noProblems", "Fail when a script reported a problem. Defaults to true.", false),
            Flag("divergence", "Fail when the game goes another way than the recording. Defaults to true; turn it off for a test that has to survive changes of the game.", false)]),
    ];

    private string OutputPath(string path)
    {
        if (!path.EndsWith(SessionRecording.Extension, StringComparison.OrdinalIgnoreCase)) path += SessionRecording.Extension;
        return Path.GetFullPath(path, project.PathOnDisk);
    }

    private static object Describe(string path, SessionRecording session) => new
    {
        name = Path.GetFileNameWithoutExtension(path), path, session.Scene, additive = session.Additive, seconds = session.Duration, session.Frames, session.Created,
        session.Width, session.Height, session.Platform, session.Bytes, fromStart = !session.HasState, session.IsComplete, session.Failure, session.Marks,
    };
}
