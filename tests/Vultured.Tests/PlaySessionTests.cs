using System.Numerics;
using Silk.NET.Input;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Recording a play session and playing it again, through the desktop's scene runtime without a window.</summary>
[Collection("Physics")]
public sealed class PlaySessionTests : IDisposable
{
    /// <summary>Walks and kicks with the keyboard, and draws the strength of a kick by lot.</summary>
    private sealed class Kicker : Behaviour, IRecordable, ISaveable
    {
        public int Kicks;
        public static Func<float> Extra = () => 0;
        public static Action<Kicker>? EveryFrame;
        public static Action<Kicker>? Ending;

        public override void Stop() => Ending?.Invoke(this);

        public override void FixedUpdate(Time time)
        {
            App.GetBody(Node)!.ApplyImpulse(new(App.Input.Vector("Move").X * 0.5f, 0, 0));
        }

        public override void Update(Time time)
        {
            EveryFrame?.Invoke(this);
            if (!App.Input.Action("Kick").Pressed) return;
            Kicks++;
            App.GetBody(Node)!.ApplyImpulse(new(App.Random.NextSingle() * 4 - 2 + Extra(), 6, App.Random.NextSingle()));
            if (Kicks == 2) App.Settings.Set("kicks", Kicks + App.Settings.Get("kicks", 0));
        }

        public void Record(RecordWriter state) => state.Write(Kicks);
        public void Restore(RecordReader state) => Kicks = state.ReadInt();
        public void WriteState(SaveSection state) => state.Set("kicks", Kicks);
        public void ReadState(SaveSection state) => Kicks = state.Get("kicks", 0);
    }

    /// <summary>A host of one scene, as the player is one.</summary>
    private sealed class Game : ISessionStage, IDisposable
    {
        private readonly ScriptAssembly _scripts = new([typeof(Kicker)]);
        private readonly string _folder;
        private readonly Random _jitter = new(5);
        private InputActions _actions = null!;
        private SceneRuntime _runtime = null!;
        private SaveGames _games = null!;
        private Task? _restored;

        public Game(string folder)
        {
            _folder = folder;
            Files = new FileSaveStorage(Path.Combine(folder, "saves"));
            Session.Stage = this;
            Create();
        }

        public PlaySession Session { get; } = new();
        public ScriptedInput Live { get; } = new("");
        public FileSaveStorage Files { get; }
        public Time Clock { get; private set; } = new();
        public AppServices App => _runtime.App;
        public Node Ball => App.SceneRoot.Children.First(node => node.Name == "Ball");
        public Kicker Kicker => App.GetBehaviour<Kicker>(Ball)!;

        private void Create()
        {
            Clock = new();
            var scene = new Scene();
            scene.Root.Add(Body("Floor", new(0, -0.5f, 0), new() { BoxSize = new(60, 1, 60) }, 1));
            scene.Root.Add(Body("Ball", new(0, 0.5f, 0), new() { Motion = BodyMotion.Dynamic, BoxSize = Vector3.One, Mass = 1 }, 2, typeof(Kicker).FullName!));
            for (var index = 0; index < 5; index++)
                scene.Root.Add(Body($"Box {index}", new(2, 0.5f + index, 0), new() { Motion = BodyMotion.Dynamic, BoxSize = Vector3.One, Mass = 0.5f }, 3 + index));
            var map = new InputActionMap
            {
                Sets = [new("Game", Actions: [
                    new("Move") { Type = InputActionType.Vector, Bindings = [new() { Left = "Key/A", Right = "Key/D", Up = "Key/W", Down = "Key/S" }] },
                    new("Kick") { Bindings = [new("Key/Space")] }])],
            };
            _games = new SaveGames(Session.Tape?.Storage ?? (ISaveStorage)Files);
            _actions = new(Session.Input ?? Live, map);
            _runtime = new(null!, scene, null, new() { Saves = new(_games), Input = _actions, AssetPath = key => Path.Combine(_folder, key) }, isolatedWidgets: true, sharedScripts: _scripts);
            App.Session = Session;
            Arrange?.Invoke(App);
        }

        /// <summary>What every game of this session gets before its first frame.</summary>
        public Action<AppServices>? Arrange { get; set; }

        private static Node Body(string name, Vector3 position, BodySettings body, int id, params string[] scripts)
        {
            var node = new Node(name) { Id = new Guid(id, 0, 0, new byte[8]), Components = new() { Body = body } };
            foreach (var script in scripts) node.Behaviours.Add(script);
            node.Transform.Position = position;
            return node;
        }

        IInputContext ISessionStage.Devices => Live;
        ISaveStorage ISessionStage.Saves => Files;
        IReadOnlyList<AppServices> ISessionStage.Scenes => [App];
        SessionStart ISessionStage.Describe() => new() { Game = "Test", Created = DateTimeOffset.UnixEpoch, Platform = PlaySession.Platform, Scene = "Yard", Width = 640, Height = 360, Seed = 77, PlayerSettings = true };
        string ISessionStage.CaptureState() => _games.CaptureEverything();

        void ISessionStage.Restart(SessionStart start)
        {
            Session.EndGame(End);
            Create();
            if (start.State is not { } state) return;
            _actions.GoOn();
            _restored = _games.RestoreEverything(state);
        }

        /// <summary>Runs a frame of uneven length, as a real screen gives them.</summary>
        public void Frame(string input = "")
        {
            Live.Run(input);
            Session.Prepare();
            Clock.Advance(Session.BeginFrame(0.008 + _jitter.NextDouble() * 0.02, SessionBlocks.None, 640, 360) ?? 1 / 60.0);
            _actions.Update(Clock.UnscaledDelta);
            _runtime.Update(Clock);
            _restored?.GetAwaiter().GetResult();
            Clock.CountFrame();
        }

        public void Frames(int count)
        {
            for (var frame = 0; frame < count; frame++) Frame();
        }

        /// <summary>Lets a replay run to its end.</summary>
        public SessionResult Finish()
        {
            Frame();
            for (var frame = 0; Session.State != PlaySessionState.Idle; frame++)
            {
                Assert.True(frame < 10000);
                Frame();
            }
            return Session.Result!;
        }

        private void End()
        {
            _runtime.Dispose();
            _actions.Dispose();
            _games.Close();
        }

        public void Dispose()
        {
            Session.Leave();
            End();
            _scripts.Unload();
        }
    }

    private readonly string _folder = Directory.CreateTempSubdirectory("vultured-session-tests").FullName;
    private readonly Game _game;

    public PlaySessionTests()
    {
        (Kicker.Extra, Kicker.EveryFrame, Kicker.Ending) = (() => 0, null, null);
        _game = new(_folder);
    }

    public void Dispose()
    {
        _game.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    /// <summary>Pushes the boxes over: walks, kicks three times and lets everything fall.</summary>
    private void Play()
    {
        _game.Frames(20);
        _game.Frame("key D down");
        _game.Frames(30);
        _game.Frame("key Space down");
        _game.Frame("key Space up");
        _game.Frames(40);
        _game.Frame("key Space down; key Space up");
        _game.Frames(10);
        _game.Frame("key D up; key A down");
        _game.Frames(45);
        _game.Frame("key Space down");
        _game.Frames(60);
        _game.Frame("key Space up; key A up");
        _game.Frames(30);
    }

    private SessionRecording Record(SessionSettings? settings = null)
    {
        _game.Session.Record(settings ?? new() { FromStart = true });
        Play();
        return _game.Session.Stop()!;
    }

    [PhysXFact]
    public void A_physics_session_replays_to_the_same_checksums_twice()
    {
        var recording = Record();
        Assert.Equal(3, _game.Kicker.Kicks);
        Assert.True(recording.IsComplete);
        Assert.True(recording.Bytes < 6000, $"{recording.Bytes} bytes for {recording.Frames} frames");

        for (var pass = 0; pass < 2; pass++)
        {
            _game.Session.Replay(recording);
            var result = _game.Finish();
            Assert.Null(result.Divergence);
            Assert.True(result.Matches);
            Assert.Equal(recording.Frames, result.Frames);
            Assert.Equal(recording.Duration, result.Seconds, 9);
            Assert.Equal(3, _game.Kicker.Kicks);
        }
    }

    [PhysXFact]
    public void A_game_that_changed_is_reported_with_the_frame_and_the_node()
    {
        var recording = Record();
        Kicker.Extra = () => 0.5f;
        SessionDivergence? told = null;
        _game.Session.Diverged += divergence => told = divergence;
        _game.Session.Replay(recording);
        var result = _game.Finish();
        Assert.False(result.Matches);
        Assert.True(result.Finished);
        // The first kick comes in the 52nd frame.
        Assert.InRange(result.Divergence!.Frame, 52, 53);
        Assert.Equal(told!.Frame, result.Divergence.Frame);
        Assert.Equal("Ball", result.Divergence.Node);
        Assert.NotEqual(result.Divergence.RecordedPosition, result.Divergence.Position);
    }

    [PhysXFact]
    public void Real_input_does_not_reach_a_replay_and_comes_back_after_it()
    {
        var recording = Record();
        _game.Session.Replay(recording);
        _game.Frame("key A down; key Space down");
        Assert.True(_game.Finish().Matches);
        _game.Frame();
        Assert.True(_game.App.Input.Vector("Move").X < 0);
    }

    [PhysXFact]
    public void A_recording_from_the_middle_starts_with_the_state_of_that_moment()
    {
        _game.Frame("key D down; key Space down");
        _game.Frames(40);
        var before = _game.Ball.Transform.Position;
        _game.Session.Record();
        _game.Frame();
        Assert.Equal(PlaySessionState.Recording, _game.Session.State);
        Assert.Equal(before, _game.Ball.Transform.Position, (a, b) => Vector3.Distance(a, b) < 0.3f);
        Assert.Equal(1, _game.Kicker.Kicks);
        // The player never let go of the keys.
        Assert.True(_game.App.Input.Vector("Move").X > 0);
        _game.Frame("key Space up");
        _game.Frames(60);
        var recording = _game.Session.Stop()!;
        Assert.True(recording.HasState);
        _game.Session.Replay(recording);
        Assert.True(_game.Finish().Matches);
    }

    [PhysXFact]
    public void A_file_that_breaks_off_in_a_crash_plays_up_to_there()
    {
        var file = Path.Combine(_folder, "crash.session");
        _game.Session.Record(new() { FromStart = true, File = file });
        Play();
        // What another process finds while the game still runs, cut in the middle of an entry.
        byte[] bytes;
        using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            bytes = new byte[stream.Length - 1];
            stream.ReadExactly(bytes);
        }
        var whole = _game.Session.Stop()!;
        var broken = SessionRecording.Load(new MemoryStream(bytes));
        Assert.False(broken.IsComplete);
        Assert.InRange(broken.Frames, whole.Frames - 1, whole.Frames);
        _game.Session.Replay(broken);
        Assert.True(_game.Finish().Matches);
    }

    [PhysXFact]
    public void A_trimmed_recording_has_the_end_and_replays_itself()
    {
        var recording = Record();
        var file = Path.Combine(_folder, "end.session");
        _game.Session.Trim(recording, recording.Duration - 1.5, file);
        _game.Finish();
        var trimmed = _game.Session.Last!;
        Assert.InRange(trimmed.Duration, 1.4, 1.5);
        Assert.True(trimmed.HasState);
        Assert.True(File.Exists(file));
        Assert.Equal(3, _game.Kicker.Kicks);
        _game.Session.Replay(trimmed);
        Assert.True(_game.Finish().Matches);
        Assert.Equal(3, _game.Kicker.Kicks);
    }

    [PhysXFact]
    public void A_replay_reads_the_recorded_saves_and_leaves_the_players_alone()
    {
        _game.App.Settings.Set("kicks", 40);
        _game.Frames(60);
        var recording = Record();
        _game.Frames(60);
        Assert.Equal(42, _game.App.Settings.Get("kicks", 0));
        _game.Session.Replay(recording);
        _game.Finish();
        // 40 as the recording began, and not the 42 on the disk.
        Assert.Equal(42, _game.App.Settings.Get("kicks", 0));
        _game.App.Settings.Set("kicks", 7);
        _game.Frames(90);
        SessionStorage.Flush();
        Assert.Contains("42", _game.Files.Read("settings"));
        // What the replayed game has is not the player's progress, and a save says so instead of being lost.
        Assert.ThrowsAny<IOException>(() => _game.App.Saves.Save("one").GetAwaiter().GetResult());
        Assert.Empty(_game.Files.List("saves/"));
        _game.Session.Record(new() { FromStart = true });
        _game.Frames(2);
        _game.App.Saves.Save("one").GetAwaiter().GetResult();
        _game.Session.Stop();
        SessionStorage.Flush();
        Assert.NotEmpty(_game.Files.List("saves/"));
    }

    [PhysXFact]
    public void What_the_scripts_do_when_their_game_ends_leaves_the_next_session_alone()
    {
        Kicker.Ending = kicker =>
        {
            kicker.App.Session.Mark("the end");
            kicker.App.Random.Next();
            kicker.App.Session.Stop();
            kicker.App.Session.Record();
        };
        var numbers = new List<int>();
        Kicker.EveryFrame = kicker => numbers.Add(kicker.App.Random.Next());
        var recording = Record();
        Assert.Empty(recording.Marks);
        Assert.True(recording.Frames > 200, $"{recording.Frames} frames");
        int[] drawn = [.. numbers.TakeLast((int)recording.Frames)];
        numbers.Clear();
        _game.Session.Replay(recording);
        Assert.True(_game.Finish().Matches);
        Assert.Equal(drawn, numbers.Take(drawn.Length));
        Kicker.Ending = null;
    }

    [PhysXFact]
    public void A_file_that_cannot_be_written_is_the_callers_problem_and_a_full_disk_ends_the_recording_and_not_the_game()
    {
        var taken = Directory.CreateDirectory(Path.Combine(_folder, "taken.session")).FullName;
        Assert.ThrowsAny<Exception>(() => _game.Session.Record(new() { File = taken }));
        _game.Frames(2);
        Assert.Equal(PlaySessionState.Idle, _game.Session.State);

        using var input = new ScriptedInput("", null, reportGamepad: false);
        using var disk = new FullDisk(600);
        using var writer = new SessionWriter(new() { Game = "Test", Scene = "Yard" }, input, disk, 0, add => new(_game.Files, add));
        for (var frame = 0; frame < 500; frame++) writer.BeginFrame(0.016, SessionBlocks.None, 640, 360, false);
        Assert.Contains("full", writer.Error);
        writer.Dispose();
    }

    private sealed class FullDisk(int size) : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> bytes)
        {
            if (Position + bytes.Length > size) throw new IOException("The disk is full.");
            base.Write(bytes);
        }
    }

    [PhysXFact]
    public void A_checked_node_that_the_replay_lacks_is_a_divergence()
    {
        Node? made = null;
        var id = Guid.NewGuid();
        _game.Arrange = app => app.Spawn(made = new Node("Made") { Id = id });
        _game.Frames(1);
        _game.Session.Record(new() { FromStart = true });
        _game.Frame();
        _game.Session.Record(new() { FromStart = true, Check = [made!] });
        _game.Frames(20);
        var recording = _game.Session.Stop()!;
        _game.Session.Replay(recording);
        Assert.True(_game.Finish().Matches);
        id = Guid.NewGuid();
        _game.Session.Replay(recording);
        Assert.Equal(1, _game.Finish().Divergence!.Frame);
    }

    [PhysXFact]
    public void A_replay_compares_the_blackboards_and_states_of_graphs()
    {
        var luck = 0;
        _game.Arrange = app =>
        {
            app.RegisterGraph("mood", new Vultured.Logic.StateMachineGraph
            {
                Blackboard = [new("luck", Vultured.Logic.BlackboardType.Float), new("word", Vultured.Logic.BlackboardType.Text)],
                Machine = new() { States = [new("Calm"), new("Angry")], Transitions = [new("Calm", "Angry") { Event = "kick" }] },
            });
            var ball = app.SceneRoot.Children.First(node => node.Name == "Ball");
            ball.Components = ball.Components! with { StateMachine = new() { Graph = "mood" } };
        };
        Kicker.EveryFrame = kicker =>
        {
            var graph = kicker.App.GetStateMachine(kicker.Node)!;
            graph.Blackboard.Set("luck", kicker.App.Random.NextSingle());
            graph.Blackboard.Set("word", $"kick {kicker.Kicks}");
            if (kicker.Kicks > luck) graph.Send("kick");
        };
        var recording = Record();
        Assert.Equal("Angry", _game.App.GetStateMachine(_game.Ball)!.ActiveState);
        _game.Session.Replay(recording);
        Assert.True(_game.Finish().Matches);

        // No node moves otherwise, only the state changes a kick later.
        luck = 1;
        _game.Session.Replay(recording);
        Assert.False(_game.Finish().Matches);
        luck = 0;
        var update = Kicker.EveryFrame;
        Kicker.EveryFrame = kicker =>
        {
            update(kicker);
            kicker.App.GetStateMachine(kicker.Node)!.Blackboard.Set("word", "other");
        };
        _game.Session.Replay(recording);
        Assert.False(_game.Finish().Matches);
    }

    [PhysXFact]
    public void An_edit_during_a_replay_ends_the_match_and_names_what_was_changed()
    {
        var recording = Record();
        var heard = new List<SessionDivergence>();
        _game.Session.Diverged += heard.Add;
        _game.Session.Replay(recording);
        _game.Frames(20);
        _game.Session.Touch("Light intensity");
        _game.Session.Touch("Mass");
        var result = _game.Finish();
        Assert.True(result.Finished);
        Assert.False(result.Matches);
        Assert.Equal("Light intensity", Assert.Single(heard).Change);
        Assert.Contains("the editor changed the game: Light intensity", result.Divergence!.ToString());
        // The next replay is left alone.
        _game.Session.Replay(recording);
        Assert.True(_game.Finish().Matches);
        _game.Session.Touch("nothing runs");
    }

    [Fact]
    public void The_window_is_the_players_again_after_a_replay()
    {
        var session = _game.Session;
        var window = new DetachedWindow { Request = new() { Mode = WindowMode.Borderless, Resolution = new(1920, 1080) } };
        using var input = new ScriptedInput("", null, reportGamepad: false);
        using var file = new MemoryStream();
        var start = new SessionStart { Game = "Test", Scene = "Yard", Width = 640, Height = 360, Platform = PlaySession.Platform };
        using (var writer = new SessionWriter(start, input, file, 0, add => new(_game.Files, add))) writer.BeginFrame(0.016, SessionBlocks.None, 640, 360, false);
        file.Position = 0;
        session.BeginReplay(SessionRecording.Load(file));
        var seen = new SessionWindow(session, window);
        Assert.Equal(new Vector2(640, 360), seen.Size);
        seen.Request = seen.Request with { Mode = WindowMode.Windowed, Resolution = new(320, 180) };
        Assert.Equal(WindowMode.Borderless, window.Request.Mode);
        session.Stop();
        Assert.Equal((new Vector2(1920, 1080), WindowMode.Borderless), (seen.Size, seen.Mode));
        seen.Request = seen.Request with { Mode = WindowMode.Windowed };
        Assert.Equal(WindowMode.Windowed, window.Request.Mode);
    }

    [PhysXFact]
    public void Marks_and_the_size_limit()
    {
        _game.Session.Record(new() { FromStart = true, MaxBytes = 1024, Check = [_game.Ball], CheckInterval = 5 });
        _game.Frames(30);
        _game.Session.Mark("the door is stuck");
        for (var frame = 0; frame < 2000 && _game.Session.State == PlaySessionState.Recording; frame++) _game.Frame();
        var recording = _game.Session.Last!;
        Assert.InRange(recording.Bytes, 900, 1100);
        Assert.Equal("the door is stuck", Assert.Single(recording.Marks).Text);
        Assert.InRange(recording.Marks[0].Seconds, 0.2, 0.9);
        _game.Session.Replay(recording);
        Assert.True(_game.Finish().Matches);
    }

    [Fact]
    public void Devices_reach_the_game_through_the_recording_as_they_are()
    {
        var live = new ScriptedInput("");
        var game = new ScriptedInput("", null, reportGamepad: false);
        using var mirror = new InputMirror(live, game);
        var typed = "";
        game.Keyboards[0].KeyChar += (_, character) => typed += character;
        var pressed = new List<Key>();
        game.Keyboards[0].KeyDown += (_, key, _) => pressed.Add(key);
        live.Run("key W down; key E down; key E up; type hi; mouse 20 30; button Left down; pad A down; stick left 0.5 -1; trigger right 1");
        Assert.Empty(pressed);
        mirror.Flush();
        Assert.Equal([Key.W, Key.E], pressed);
        Assert.Equal("hi", typed);
        Assert.True(game.Mice[0].IsButtonPressed(MouseButton.Left));
        Assert.Equal(new(20, 30), game.Mice[0].Position);
        var pad = Assert.Single(game.Gamepads);
        Assert.True(GamepadActions.Pressed(pad, ButtonName.A));
        Assert.Equal(new(0.5f, -1), GamepadActions.Stick(pad, 0));
        Assert.Equal(1, GamepadActions.Trigger(pad, 1));

        game.Mice[0].Cursor.CursorMode = CursorMode.Raw;
        Assert.Equal(CursorMode.Raw, live.Mice[0].Cursor.CursorMode);
        live.Keyboards[0].ClipboardText = "a word";
        live.Run("key ControlLeft down; key V down; disconnect 0");
        mirror.Flush();
        Assert.Equal("a word", game.Keyboards[0].ClipboardText);
        Assert.Empty(game.Gamepads);

        live.Run("key W up; key Q down");
        mirror.Discard();
        mirror.Flush();
        Assert.False(game.Keyboards[0].IsKeyPressed(Key.W));
        Assert.True(game.Keyboards[0].IsKeyPressed(Key.Q));
    }

    [Fact]
    public void A_file_of_something_else_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => SessionRecording.Load(new MemoryStream([1, 2, 3])));
        Assert.Throws<InvalidDataException>(() => SessionRecording.Load(new MemoryStream([.. "VSES"u8, 1, 200, 1, 4, 5])));
    }

    [Fact]
    public void Every_entry_comes_back_from_the_file()
    {
        SessionRecord[] entries =
        [
            new SessionRecord.Input(new InputStep.KeyChange(Key.Space, true)), new SessionRecord.Input(new InputStep.KeyChange(Key.F12, false)),
            new SessionRecord.Input(new InputStep.KeyRepeat(Key.A)), new SessionRecord.Input(new InputStep.MouseMove(new(-3.5f, 900), false)),
            new SessionRecord.Input(new InputStep.ButtonChange(MouseButton.Middle, true)), new SessionRecord.Input(new InputStep.Scroll(-2)),
            new SessionRecord.Input(new InputStep.Text("è")), new SessionRecord.Input(new InputStep.StickMove(1, new(1, -1), 2)),
            new SessionRecord.Input(new InputStep.TriggerMove(1, 0.25f, 3)), new SessionRecord.Input(new InputStep.PadButtonChange(ButtonName.Start, true, 1)),
            new SessionRecord.Input(new InputStep.PadConnection(1, "Pad", false)), new SessionRecord.Input(new InputStep.PadConnection(1, null)),
            new SessionRecord.Input(new InputStep.Finger(7, TouchPhase.Moved, new(1, 2))), new SessionRecord.Input(new InputStep.CursorChange(CursorMode.Raw)),
            new SessionRecord.Input(new InputStep.Clipboard("paste")), new SessionRecord.Input(new InputStep.TouchScreen(true)),
            new SessionRecord.Blocked(SessionBlocks.GuiPointer | SessionBlocks.DebugKeyboard), new SessionRecord.Size(1920, 1080), new SessionRecord.Resumed(),
            new SessionRecord.Frame(16667), new SessionRecord.Decided(SessionDecision.SceneRead), new SessionRecord.Check(65535),
            new SessionRecord.Mark("here"), new SessionRecord.Saved("saves/one", null), new SessionRecord.Saved("settings", "{}"),
            new SessionRecord.Failure("broken"), new SessionRecord.End(),
        ];
        var buffer = new SessionBuffer();
        foreach (var entry in entries) buffer.Add(entry);
        var cursor = new SessionCursor(buffer.Bytes.ToArray(), 0);
        foreach (var entry in entries) Assert.Equal(entry, cursor.Next());
        Assert.Null(cursor.Next());
    }

    [Fact]
    public void The_editors_clock_takes_the_frames_of_a_session_and_pauses_at_its_end()
    {
        var clock = new Vultured.Editor.PlayClock(null);
        Assert.True(clock.Advance(0.5f, _ => 0.02));
        Assert.Equal(0.02f, clock.Time.Delta);

        // A fixed step at half speed lasts twice as long, and the rounding of the recording must not swallow it.
        clock.Time.Scale = 0.5f;
        clock.TogglePause();
        clock.Step(1 / 60f);
        Assert.True(clock.Advance(0.5f, seconds => Math.Round(seconds * 1e6) / 1e6));
        Assert.InRange(clock.Time.Delta, 1 / 60f, 1 / 60f + 1e-5f);

        clock.TogglePause();
        Assert.False(clock.Advance(0.5f, _ => null));
        Assert.True(clock.Paused);
    }
}
