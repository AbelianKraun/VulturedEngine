using System.Numerics;
using System.Text;
using Silk.NET.Input;
using Vultured.Ui;

namespace Vultured.Tests;

/// <summary>
/// Conversations, subtitles and cutscenes in a scene that runs as the player runs it, worked with the pointer, the
/// keyboard, a gamepad and from scripts.
/// </summary>
[Collection("Physics")]
public sealed class StoryTests
{
    private const string Talk = """
        speaker guard "Guard" #ffcc66
        var coins = 3
        :: start
        guard: Halt! {coins} coins. [shot: Close, voice: halt.wav]
        * Pay. -> pay [if: coins >= 3]
        * Beg. -> beg [if: coins < 3]
        * Leave. -> end
        :: pay
        set coins = coins - 3
        do open_gate fast
        guard: Pass.
        :: beg
        guard: No.
        """;

    /// <summary>A scene with the devices and the GUI of a player and files in memory.</summary>
    private sealed class Stage : IDisposable
    {
        private const float Frame = 1f / 60;
        private static readonly Vector2 Screen = new(1280, 720);
        private readonly ScriptAssembly _scripts = new(Type.EmptyTypes);
        private readonly string _saves = Directory.CreateTempSubdirectory("vultured-story-").FullName;
        private readonly ScriptedInput _devices = new("");
        private readonly GuiGamepads _pads = new();
        private readonly Time _time = new();
        private readonly InputActions _input;
        private SceneRuntime? _runtime;

        public readonly Gui Gui = new(new MonospaceMetrics());
        public readonly Scene Scene = new();
        public readonly PlayerOptions Options = new();
        public readonly SettingsMenu Menu;
        public readonly Dictionary<string, string> Files = new(StringComparer.Ordinal) { ["talk.dialogue"] = Talk };
        /// <summary>Seconds of the recordings that exist.</summary>
        public readonly Dictionary<string, float> Sounds = new(StringComparer.Ordinal) { ["halt.wav"] = 1 };

        public Stage()
        {
            Scene.Root.Add(new Node("Main camera") { Components = new() { Camera = new() { Main = true } } });
            _input = new(_devices, new([new("Game", true, [new("Jump", InputActionType.Button, [new("Key/Space"), new("Pad/A")])])]), null,
                new InputHost { Gui = Gui, KeyboardBlocked = () => Gui.WantsKeyboard, GamepadBlocked = () => Gui.WantsGamepad });
            Menu = new(Gui, Options, new(new DetachedWindow()), null, _input);
        }

        public AppServices App => Runtime.App;
        public InputAction Jump => _input.Action("Jump");
        private SceneRuntime Runtime => _runtime ??= new(null!, Scene, null, new()
        {
            Saves = new(new SaveGames(new FileSaveStorage(_saves))), Options = Options, SettingsMenu = Menu, Input = _input,
            InputBindings = new(key => _devices.Keyboards.Any(board => board.IsKeyPressed(key))),
            OpenAsset = key => Files.TryGetValue(key, out var text) ? new MemoryStream(Encoding.UTF8.GetBytes(text)) : throw new FileNotFoundException($"no {key}", key),
            OpenAudioStream = key => Sounds.TryGetValue(key, out var seconds)
                ? new(new PcmData(new short[(int)(seconds * 48000)], 1, 48000)) : throw new FileNotFoundException($"no {key}", key),
            ReadPcm = key => new PcmData(new short[(int)(Sounds[key] * 48000)], 1, 48000),
        }, isolatedWidgets: true, sharedScripts: _scripts);

        public Node Add(string name, NodeComponents? components = null, Vector3 position = default)
        {
            var node = new Node(name) { Components = components };
            node.Transform.Position = position;
            return _runtime is null ? Scene.Root.Add(node) : App.Spawn(node);
        }

        public Node Shot(string name, Vector3 position, int priority = -1) => Scene.CreateVirtualCamera(name, position, new() { Priority = priority });

        /// <summary>One frame, in the order of the player: devices, GUI, actions, scripts.</summary>
        public void Step(string devices = "", GuiInput? gui = null, float seconds = Frame)
        {
            _devices.Run(devices);
            gui ??= new();
            _pads.Poll(_devices, Gui.WantsGamepad ? gui : null, seconds);
            Gui.Update(gui, Screen, seconds);
            _input.Update(seconds);
            _time.Advance(seconds);
            Runtime.Update(_time);
        }

        public void Run(float seconds)
        {
            for (var frame = 0; frame < seconds / Frame; frame++) Step();
        }

        public void Press(GuiKey key) => Step(gui: new GuiInput().Key(key));

        public void Tap(string control)
        {
            Step($"{control} down");
            Step($"{control} up");
        }

        public void Click(Widget widget)
        {
            Step();
            Step(gui: new GuiInput().Click(widget.Bounds.Center));
        }

        public string Problems => string.Join('\n', App.Problems.All.Select(problem => problem.Message));

        public void Dispose()
        {
            _runtime?.Dispose();
            _input.Dispose();
            _scripts.Unload();
            try { Directory.Delete(_saves, true); }
            catch (IOException) { }
        }
    }

    /// <summary>The example script: a gate that opens when the dialogue says so.</summary>
    private sealed class Gate : Behaviour
    {
        public List<string> Heard { get; } = [];
        public bool Finished { get; private set; }

        public override async void Start()
        {
            await App.Dialogue.Start("talk.dialogue", owner: Node).Finished();
            Finished = true;
        }

        public override void OnStoryEvent(StoryEvent raised) => Heard.Add($"{raised.Name}:{raised.Argument}");
    }

    [Fact]
    public void A_rewind_takes_the_conversation_its_line_and_the_variables_back()
    {
        using var stage = new Stage();
        var guard = stage.Add("Guard", new() { Dialogue = new() { Asset = "talk.dialogue", Trigger = DialogueTrigger.Appear, Once = true, CharactersPerSecond = 20 } });
        var (dialogue, recorder) = (stage.App.Dialogue, stage.App.Recorder);
        recorder.Start();
        stage.Run(0.3f);
        var talk = dialogue.Current!;
        var (read, early) = (talk.ShownCharacters, recorder.End);
        Assert.InRange(read, 3, 9);
        talk.Advance();
        stage.Step();
        var choosing = recorder.End;
        talk.Choose(0);
        stage.Run(0.1f);
        Assert.Equal((0, "Pass."), (dialogue.Variables["coins"].Number, talk.Line!.Text));
        talk.Advance();
        talk.Advance();
        stage.Run(0.1f);
        Assert.True(talk.IsOver);
        Assert.Null(dialogue.Box);

        var ended = 0;
        dialogue.Ended += _ => ended++;
        recorder.Seek(choosing);
        stage.Step();
        Assert.Equal((ConversationState.Choosing, "Halt! 3 coins.", 3), (dialogue.Current!.State, talk.Line!.Text, dialogue.Variables["coins"].Number));
        Assert.NotNull(dialogue.Box);
        // The player only looks.
        stage.Press(GuiKey.Accept);
        Assert.Equal(ConversationState.Choosing, talk.State);
        recorder.Cancel();
        Assert.True(talk.IsOver && dialogue.Current is null);
        Assert.Equal(0, dialogue.Variables["coins"].Number);

        stage.Step();
        recorder.Seek(early);
        recorder.Resume();
        Assert.InRange(talk.ShownCharacters, read - 1, read);
        stage.Run(1);
        Assert.True(talk.IsRevealed);
        talk.Choose(0);
        Assert.Equal((0, "Pass."), (dialogue.Variables["coins"].Number, talk.Line!.Text));
        stage.Run(0.1f);
        Assert.Equal(0, ended);

        // Before it began: the talk of now is gone, and begins again by itself though it is said only once.
        recorder.Seek(recorder.Begin);
        recorder.Resume();
        stage.Run(0.1f);
        var again = dialogue.Current!;
        Assert.Equal((guard, "Halt! 3 coins."), (again.Owner, again.Line!.Text));
        Assert.InRange(again.ShownCharacters, 1, 3);
    }

    [Fact]
    public void A_script_starts_a_talk_reads_and_sets_its_variables_and_hears_its_events()
    {
        using var stage = new Stage();
        var node = stage.Add("Guard");
        var gate = stage.App.AddBehaviour<Gate>(node);
        var talk = stage.App.Dialogue.Current!;
        Assert.Equal(("Guard", "Halt! 3 coins.", "talk.start.1"), (talk.Line!.Speaker, talk.Line.Text, talk.Line.Key));
        Assert.Equal(0, talk.ShownCharacters);
        stage.Run(0.2f);
        Assert.InRange(talk.ShownCharacters, 7, 10);

        talk.Advance();
        Assert.True(talk.IsRevealed);
        Assert.Equal(["Pay.", "Leave."], talk.Choices.Select(choice => choice.Text));
        talk.Advance();
        Assert.Equal(ConversationState.Choosing, talk.State);
        talk.Choose(0);
        Assert.Equal(0, stage.App.Dialogue.Variables["coins"].Number);
        Assert.Equal(["open_gate:fast"], gate.Heard);
        Assert.Equal("Pass.", talk.Line!.Text);
        talk.Advance();
        talk.Advance();
        stage.Run(0.05f);
        Assert.True(talk.IsOver && gate.Finished);
        Assert.Null(stage.App.Dialogue.Current);

        talk = stage.App.Dialogue.Start("talk.dialogue");
        talk.Advance();
        Assert.Equal(["Beg.", "Leave."], talk.Choices.Select(choice => choice.Text));
        talk.GoTo("pay");
        Assert.Equal(-3, stage.App.Dialogue.Variables["coins"].Number);
        stage.App.Dialogue.Variables["coins"] = 9;
        Assert.Throws<ArgumentException>(() => talk.GoTo("nowhere"));
        stage.App.Dialogue.Stop();
        Assert.True(talk.IsOver);
        Assert.Throws<ArgumentException>(() => stage.App.Dialogue.Start("talk.dialogue", "nowhere"));
    }

    [Fact]
    public void Variables_go_into_the_saves_and_come_back_with_them()
    {
        using var stage = new Stage();
        var variables = stage.App.Dialogue.Variables;
        var changed = new List<string>();
        variables.Changed += changed.Add;
        stage.App.Dialogue.Start("talk.dialogue").Stop();
        Assert.False(stage.App.Saves.Data.Has(DialogueVariables.SaveKey));
        variables["coins"] = 12.5;
        variables["name"] = "Ann";
        variables["met"] = true;
        variables["met"] = true;
        Assert.Equal(["coins", "name", "met"], changed);
        var kept = stage.App.Saves.Data.Json.ToJsonString();

        variables.Clear();
        Assert.Equal((3, "false"), (variables["coins"].Number, variables["met"].Text));
        // What a load does: the data is another object.
        stage.App.Saves.Data.Json[DialogueVariables.SaveKey] = System.Text.Json.Nodes.JsonNode.Parse(kept)![DialogueVariables.SaveKey]!.DeepClone();
        Assert.Equal((12.5, "Ann", true), (variables["coins"].Number, variables["name"].Text, variables["met"].Flag));
        Assert.Equal(DialogueValueKind.Flag, variables["met"].Kind);
        Assert.Throws<ArgumentException>(() => variables["two words"] = 1);
    }

    [Fact]
    public void The_box_is_worked_with_the_keyboard_and_holds_the_games_input()
    {
        using var stage = new Stage();
        stage.Step();
        stage.App.Dialogue.Start("talk.dialogue");
        var box = stage.App.Dialogue.Box!;
        stage.Step();
        Assert.Equal(("Guard", "Halt! 3 coins."), (box.Name.Text, box.Text.Text));
        Assert.True(box.Bounds.Bottom > 650 && box.Bounds.Width == 760);
        stage.Step("key Space down");
        Assert.False(stage.Jump.Held);
        stage.Step("key Space up");
        stage.Press(GuiKey.Accept);
        Assert.Equal(2, box.Choices.Children.Count);
        Assert.Same(box.Choices.Children[0], stage.Gui.Focused);
        stage.Press(GuiKey.Down);
        Assert.Same(box.Choices.Children[1], stage.Gui.Focused);
        stage.Press(GuiKey.Cancel);
        Assert.Same(box.Choices.Children[1], stage.Gui.Focused);
        stage.Press(GuiKey.Accept);
        Assert.Empty(stage.Gui.Modals);
        stage.Tap("key Space");
        Assert.False(stage.Gui.WantsKeyboard);

        stage.App.Dialogue.Start("talk.dialogue").Advance();
        stage.Step(gui: new GuiInput().Text("1"));
        Assert.Equal("Pass.", stage.App.Dialogue.Current!.Line!.Text);
    }

    [Fact]
    public void The_box_is_worked_with_the_pointer_and_with_a_gamepad()
    {
        using var stage = new Stage();
        stage.Step();
        var talk = stage.App.Dialogue.Start("talk.dialogue");
        var box = stage.App.Dialogue.Box!;
        stage.Click(box);
        Assert.Equal(ConversationState.Choosing, talk.State);
        // A click beside the box changes nothing.
        stage.Step(gui: new GuiInput().Click(new(5, 5)));
        Assert.Equal(ConversationState.Choosing, talk.State);
        stage.Click(box.Choices.Children[0]);
        Assert.Equal("Pass.", talk.Line!.Text);
        stage.Click(box);
        stage.Click(box);
        Assert.True(talk.IsOver);

        talk = stage.App.Dialogue.Start("talk.dialogue");
        stage.Step();
        stage.Tap("pad A");
        Assert.Equal(ConversationState.Choosing, talk.State);
        stage.Tap("pad DPadDown");
        stage.Tap("pad A");
        Assert.True(talk.IsOver);
        Assert.False(stage.Jump.Pressed);
    }

    [Fact]
    public void A_game_restyles_the_box_or_draws_its_own()
    {
        using var stage = new Stage();
        stage.App.Dialogue.BoxBuilt += box => (box.MaxWidth, box.ColorNames) = (400, false);
        stage.App.Dialogue.Start("talk.dialogue");
        stage.Step();
        Assert.Equal(400, stage.App.Dialogue.Box!.Bounds.Width);
        Assert.Null(stage.App.Dialogue.Box.Name.Color);

        stage.App.Dialogue.ShowBox = false;
        var lines = new List<string>();
        stage.App.Dialogue.LineStarted += talk => lines.Add(talk.Line!.Text);
        stage.App.Dialogue.Start("talk.dialogue", "beg");
        stage.Step();
        Assert.Empty(stage.Gui.Modals);
        Assert.Equal(["No."], lines);
    }

    [Fact]
    public void The_settings_menu_over_the_box_stops_the_text()
    {
        using var stage = new Stage();
        stage.Step();
        var talk = stage.App.Dialogue.Start("talk.dialogue");
        stage.Menu.Open();
        var shown = talk.ShownCharacters;
        stage.Run(0.5f);
        Assert.Equal(shown, talk.ShownCharacters);
        stage.Menu.Close();
        stage.Run(0.5f);
        Assert.True(talk.IsRevealed);
    }

    [Fact]
    public void Every_text_goes_through_one_lookup()
    {
        using var stage = new Stage();
        stage.App.Dialogue.Translate = (key, text) => key switch
        {
            "talk.start.1" => "Alt! {coins} monete.", "talk.speaker.guard" => "Guardia", "talk.start.2" => "Paga.",
            "song.1" => "La la", "cutscene.hello" => "Ciao", _ => text,
        };
        var talk = stage.App.Dialogue.Start("talk.dialogue");
        Assert.Equal(("Guardia", "Alt! 3 monete."), (talk.Line!.Speaker, talk.Line.Text));
        talk.Advance();
        Assert.Equal(["Paga.", "Leave."], talk.Choices.Select(choice => choice.Text));
        talk.Stop();

        stage.App.Subtitles.Play(new("song", [new(0, 1, "Do re")]));
        stage.App.Cutscenes.Play(new CutsceneSettings { Steps = [new() { Action = CutsceneAction.Line, Text = "Hello", Key = "cutscene.hello" }] });
        stage.Step();
        Assert.Equal(["Ciao", "La la"], stage.App.Subtitles.Shown.Select(subtitle => subtitle.Text).Order());
    }

    [Fact]
    public void Lines_cut_to_their_shot_and_the_end_gives_the_games_camera_back()
    {
        using var stage = new Stage();
        stage.Shot("Close", new(0, 5, 0));
        stage.Scene.MainCamera.Position = new(1, 2, 3);
        stage.Step();
        // The shot has a priority of its own, so the game shows one by itself.
        var wide = stage.Shot("Wide", new(9, 9, 9), 50);
        stage.Run(1);
        Assert.Equal(new(9, 9, 9), stage.Scene.MainCamera.Position);
        var talk = stage.App.Dialogue.Start("talk.dialogue");
        stage.Step();
        Assert.Equal(new(0, 5, 0), stage.Scene.MainCamera.Position);
        talk.Stop();
        stage.Step();
        Assert.Equal(new(9, 9, 9), stage.Scene.MainCamera.Position);
        Assert.Same(wide, stage.App.Cameras.Live!.Node);
    }

    [Fact]
    public void A_camera_that_nothing_drives_returns_to_where_it_stood()
    {
        using var stage = new Stage();
        var shot = stage.Shot("Close", new(0, 5, 0));
        stage.App.GetVirtualCamera(shot)!.Enabled = false;
        stage.Scene.MainCamera.Position = new(1, 2, 3);
        stage.Step();
        var talk = stage.App.Dialogue.Start("talk.dialogue");
        stage.Step();
        Assert.Equal(new(0, 5, 0), stage.Scene.MainCamera.Position);
        talk.Stop();
        Assert.False(stage.App.GetVirtualCamera(shot)!.Enabled);
        stage.Step();
        Assert.Equal(new(1, 2, 3), stage.Scene.MainCamera.Position);
    }

    [Fact]
    public void A_talk_that_goes_on_by_itself_waits_for_the_voice_and_shows_subtitles()
    {
        using var stage = new Stage();
        stage.Files["bark.dialogue"] = ":: start\nann: One. [voice: halt.wav]\nann: Two. [time: 0.5]\nann: Three.\n* Yes. -> end";
        stage.Files["bark.dialogue"] = "speaker ann \"Ann\"\n" + stage.Files["bark.dialogue"];
        var talk = stage.App.Dialogue.Start("bark.dialogue", settings: new() { Presentation = DialoguePresentation.Subtitles });
        stage.Step();
        Assert.Empty(stage.Gui.Modals);
        Assert.Equal(("Ann", "One."), (stage.App.Subtitles.Shown[0].Speaker, stage.App.Subtitles.Shown[0].Text));
        Assert.False(stage.App.Subtitles.Shown[0].Always);
        stage.Run(1.2f);
        Assert.Equal("One.", talk.Line!.Text);
        stage.Run(0.4f);
        Assert.Equal("Two.", talk.Line.Text);
        Assert.True(Assert.Single(stage.App.Subtitles.Shown).Always);
        stage.Run(0.6f);
        Assert.Equal("Three.", talk.Line.Text);
        stage.Run(0.3f);
        Assert.Equal(ConversationState.Choosing, talk.State);
        Assert.Single(stage.Gui.Modals);
        Assert.Equal("", stage.Problems);
    }

    [Fact]
    public void Missing_voices_shots_and_loops_are_reported_and_the_talk_goes_on()
    {
        using var stage = new Stage();
        stage.Files["bad.dialogue"] = ":: start\n: Hello. [voice: gone.wav, shot: Nowhere]\n-> round\n:: round\nset x = 1\n-> round";
        var talk = stage.App.Dialogue.Start("bad.dialogue");
        Assert.Contains("'gone.wav' cannot be played", stage.Problems);
        Assert.Contains("no Virtual camera on a node called 'Nowhere'", stage.Problems);
        talk.Advance();
        talk.Advance();
        Assert.True(talk.IsOver);
        Assert.Contains("goes round in circles", stage.Problems);
    }

    [Fact]
    public void The_player_talks_to_the_nearest_node_and_the_key_that_ends_it_does_not_begin_again()
    {
        using var stage = new Stage();
        stage.Files["hi.dialogue"] = ":: start\n: Hi.";
        var settings = new DialogueSettings { Asset = "hi.dialogue", Trigger = DialogueTrigger.Interact, CharactersPerSecond = 0 };
        stage.Add("Far", new() { Dialogue = settings with { Distance = 20 } }, new(8, 0, 0));
        var near = stage.Add("Near", new() { Dialogue = settings }, new(2, 0, 0));
        stage.Step();
        stage.Step();
        var prompt = Prompt()!;
        Assert.Equal("[E]  Talk", prompt.Text);
        // The arrow keys of a game never land on it.
        stage.Press(GuiKey.Down);
        Assert.Null(stage.Gui.Focused);
        stage.Step("key E down");
        Assert.Same(near, stage.App.Dialogue.Current!.Owner);
        stage.Step();
        Assert.Null(Prompt());
        stage.App.Dialogue.Current.Advance();
        Assert.Null(stage.App.Dialogue.Current);
        stage.Run(0.1f);
        Assert.Null(stage.App.Dialogue.Current);
        stage.Step("key E up");
        stage.Step();
        stage.Step("key E down");
        Assert.NotNull(stage.App.Dialogue.Current);
        stage.Step("key E up");
        stage.App.Dialogue.Stop();

        near.Components = near.Components! with { Dialogue = settings with { Distance = 1 } };
        stage.Run(0.1f);
        stage.Click(Prompt()!);
        Assert.Equal("Far", stage.App.Dialogue.Current!.Owner!.Name);

        Ui.Button? Prompt() => stage.Gui.Root.Children.OfType<Panel>().SelectMany(panel => panel.Children).OfType<Ui.Button>().FirstOrDefault(button => button.Visible);
    }

    [Fact]
    public void A_talk_can_begin_with_the_scene_and_only_once()
    {
        using var stage = new Stage();
        var node = stage.Add("Guard", new() { Dialogue = new() { Asset = "talk.dialogue", StartAt = "beg", Trigger = DialogueTrigger.Appear, Once = true } });
        stage.Run(0.05f);
        Assert.Equal("No.", stage.App.Dialogue.Current!.Line!.Text);
        stage.App.Dialogue.Stop();
        node.Visible = false;
        stage.Run(0.05f);
        node.Visible = true;
        stage.Run(0.05f);
        Assert.Null(stage.App.Dialogue.Current);
    }

    [Fact]
    public void Subtitle_files_are_read_with_their_speakers()
    {
        var srt = SubtitleTrack.Parse("1\r\n00:00:01,500 --> 00:00:03,000\r\n<i>Hello</i>\r\nthere\r\n\r\n2\r\n00:01:00,000 --> 00:01:02,000\r\nBye\r\n", "clip");
        Assert.Equal([new(1.5, 3, "Hello\nthere"), new(60, 62, "Bye")], srt.Cues);
        Assert.Equal((62, "clip.2"), (srt.Duration, srt.KeyOf(1)));
        var vtt = SubtitleTrack.Parse("WEBVTT\n\nintro\n00:01.000 --> 00:02.000 align:start\n<v Ann>Fish &amp; chips</v>");
        Assert.Equal(new(1, 2, "Fish & chips") { Speaker = "Ann" }, Assert.Single(vtt.Cues));
        Assert.Contains("line 1", Assert.Throws<InvalidDataException>(() => SubtitleTrack.Parse("00:00:03,000 --> 00:00:01,000\nx")).Message);
        Assert.Throws<InvalidDataException>(() => SubtitleTrack.Parse("nothing"));
    }

    [Fact]
    public void Subtitles_keep_with_a_sound_without_any_dialogue()
    {
        using var stage = new Stage();
        stage.Files["halt.srt"] = "1\n00:00:00,200 --> 00:00:00,500\nHalt\n\n2\n00:00:00,600 --> 00:00:00,900\nWho goes there?";
        var clip = stage.App.Subtitles.PlayClip("halt.wav", speaker: "Guard", color: new(1, 0, 0));
        stage.Step();
        Assert.Empty(stage.App.Subtitles.Shown);
        stage.Run(0.3f);
        Assert.Equal(("Guard", "Halt", new Vector3(1, 0, 0)), Seen());
        stage.Run(0.4f);
        Assert.Equal("Who goes there?", Seen().Text);
        stage.Run(0.5f);
        Assert.Empty(stage.App.Subtitles.Shown);
        Assert.True(clip.IsOver);
        Assert.Throws<FileNotFoundException>(() => stage.App.Subtitles.PlayClip("other.wav"));

        (string, string Text, Vector3) Seen() => Assert.Single(stage.App.Subtitles.Shown) is var seen ? (seen.Speaker, seen.Text, seen.Color) : default;
    }

    [Fact]
    public void The_component_shows_the_track_while_the_node_sounds_and_the_player_is_near()
    {
        using var stage = new Stage();
        stage.Files["halt.srt"] = "1\n00:00:00,000 --> 00:00:00,900\nHalt";
        var radio = stage.Add("Radio", new()
        {
            Audio = new() { Clip = "halt.wav", Loop = true }, Subtitles = new() { Track = "halt.srt", Speaker = "Radio", Distance = 5 },
        }, new(2, 0, 0));
        stage.Run(0.3f);
        Assert.Equal("Halt", Assert.Single(stage.App.Subtitles.Shown).Text);
        stage.Scene.MainCamera.Position = new(20, 0, 0);
        stage.Step();
        stage.Step();
        Assert.Empty(stage.App.Subtitles.Shown);
        stage.Scene.MainCamera.Position = default;
        // The sound goes round, and its text with it.
        stage.Run(2.05f);
        Assert.Single(stage.App.Subtitles.Shown);
        radio.Components = radio.Components! with { Audio = null };
        stage.Run(0.05f);
        Assert.Empty(stage.App.Subtitles.Shown);
    }

    [Fact]
    public void The_player_changes_the_subtitles_in_the_settings_menu_and_the_picture_follows()
    {
        using var stage = new Stage();
        stage.App.Subtitles.Show("Hello there", 60, "Ann", new(1, 0, 0));
        stage.Step();
        var canvas = new Recorder();
        stage.Gui.Draw(canvas);
        Assert.Contains(canvas.Texts, text => text is { Text: "Ann:", Color: var color } && color == new Vector4(1, 0, 0, 1));
        Assert.Contains(canvas.Texts, text => text is { Text: "Hello there", Size: 20 });

        stage.Options.SubtitleNames = false;
        stage.Options.SubtitleSize = 2;
        stage.Options.SubtitleBackground = 0;
        canvas = new();
        stage.Gui.Draw(canvas);
        Assert.DoesNotContain(canvas.Texts, text => text.Text.Contains("Ann"));
        Assert.Contains(canvas.Texts, text => text is { Text: "Hello there", Size: 40, Color: var color } && color == new Vector4(1, 0, 0, 1));

        stage.Menu.Open(SettingsMenu.Language);
        stage.Step();
        var row = Rows(stage.Gui.Modals[0]).Single(view => view.Row.Key == "language.subtitles");
        var toggle = Rows<Toggle>(row).First();
        stage.Gui.SetFocus(toggle);
        stage.Press(GuiKey.Accept);
        Assert.False(stage.Options.Subtitles);
        Assert.Equal("Turn subtitles on first", Rows(stage.Gui.Modals[0]).Single(view => view.Row.Key == "language.subtitleSize").Row.Unavailable!());
        stage.Menu.Close();
        canvas = new();
        stage.Gui.Draw(canvas);
        Assert.Empty(canvas.Texts);
        // A text that nobody speaks is all the player gets of it.
        stage.App.Subtitles.Shown[0].Always = true;
        stage.Gui.Draw(canvas);
        Assert.NotEmpty(canvas.Texts);

        static IEnumerable<SettingsRowView> Rows(Widget root) => Rows<SettingsRowView>(root);
    }

    private static IEnumerable<T> Rows<T>(Widget root) where T : Widget => root.Children.SelectMany(Rows<T>).Concat(root is T found ? [found] : []);

    private sealed class Recorder : IGuiCanvas
    {
        public readonly List<(string Text, float Size, float X)> Places = [];
        public List<(string Text, float Size, Vector4 Color)> Texts { get; } = [];
        public List<(Vector2 Position, Vector2 Size, Vector4 Color)> Boxes { get; } = [];
        public IFontMetrics Font { get; } = new MonospaceMetrics();
        public void DrawRect(Vector2 position, Vector2 size, Vector4 color) => Boxes.Add((position, size, color));
        public void DrawText(string text, Vector2 position, float size, Vector4 color, TextAlign align = TextAlign.Left, float maxWidth = float.PositiveInfinity)
        {
            Texts.Add((text, size, color));
            Places.Add((text, size, position.X));
        }
        public void DrawImage(Texture texture, Vector2 position, Vector2 size, Vector4? tint = null, Vector4? uv = null) { }
        public void PushClip(Vector2 position, Vector2 size) { }
        public void PopClip() { }
    }

    private sealed class Ear : Behaviour
    {
        public List<string> Heard { get; } = [];
        public override void OnStoryEvent(StoryEvent raised) => Heard.Add(raised.Name);
    }

    [Fact]
    public void A_cutscene_runs_its_steps_in_order_and_together()
    {
        using var stage = new Stage();
        var shot = stage.Shot("Close", new(0, 5, 0));
        var goal = stage.Add("Goal", position: new(4, 5, 0));
        goal.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1);
        var cart = stage.Add("Cart", position: new(10, 0, 0));
        shot.Parent!.Remove(shot);
        cart.Add(shot);
        shot.Transform.Position = new(-10, 5, 0);
        var stageNode = stage.Add("Cutscene", new()
        {
            Cutscene = new()
            {
                PlayOnStart = true,
                Steps =
                [
                    new() { Action = CutsceneAction.Shot, TargetNode = shot.Id.ToString(), Seconds = 0 },
                    new() { Action = CutsceneAction.Fade, Cover = 1, Seconds = 0.5f, WaitForEnd = false },
                    new() { Action = CutsceneAction.Move, TargetNode = shot.Id.ToString(), ToNode = goal.Id.ToString(), Seconds = 1, Ease = Vultured.Animation.EaseType.Linear },
                    new() { Action = CutsceneAction.Call, Event = "done" },
                    new() { Action = CutsceneAction.Line, Text = "Look!", Speaker = "Ann", Seconds = 0.5f },
                ],
            },
        });
        var ear = stage.App.AddBehaviour<Ear>(stageNode);
        stage.Step();
        stage.Step();
        Assert.InRange(stage.Scene.MainCamera.Position.X, 0, 0.1f);
        stage.Run(0.5f);
        Assert.InRange(stage.Scene.MainCamera.Position.X, 1.8f, 2.2f);
        Assert.InRange(stage.App.Cutscenes.Cover, 0.95f, 1);
        Assert.Empty(ear.Heard);
        stage.Run(0.6f);
        Assert.Equal(["done"], ear.Heard);
        Assert.True(Vector3.Distance(goal.WorldMatrix.Translation, shot.WorldMatrix.Translation) < 1e-4f);
        Assert.True(Vector3.Distance(Vector3.Transform(-Vector3.UnitZ, goal.Transform.Rotation), Vector3.TransformNormal(-Vector3.UnitZ, shot.WorldMatrix)) < 1e-4f);
        Assert.Equal("Look!", Assert.Single(stage.App.Subtitles.Shown).Text);
        stage.Run(0.6f);
        Assert.Null(stage.App.Cutscenes.Current);
        Assert.Equal(1, stage.App.Cutscenes.Cover);
        stage.App.Cutscenes.Fade(0, 0);
        Assert.Equal(0, stage.App.Cutscenes.Cover);
        Assert.Equal("", stage.Problems);
    }

    [Fact]
    public void Skipping_ends_where_playing_ends_and_asks_the_player_for_the_choices()
    {
        using var stage = new Stage();
        var actor = stage.Add("Actor");
        stage.Shot("Close", new(0, 5, 0));
        var goal = stage.Add("Goal", position: new(4, 0, 0));
        var ear = stage.App.AddBehaviour<Ear>(actor);
        var cutscene = stage.App.Cutscenes.Play(new CutsceneSettings
        {
            Steps =
            [
                new() { Action = CutsceneAction.Wait, Seconds = 100 },
                new() { Action = CutsceneAction.Move, ToNode = goal.Id.ToString(), Seconds = 100 },
                new() { Action = CutsceneAction.Dialogue, Dialogue = "talk.dialogue" },
                new() { Action = CutsceneAction.Fade, Cover = 0.5f, Seconds = 100 },
                new() { Action = CutsceneAction.Call, Event = "end" },
            ],
        }, actor);
        var ended = 0;
        stage.App.Cutscenes.Ended += _ => ended++;
        stage.Step();
        stage.Tap("key Space");
        Assert.False(stage.Jump.Held);
        // The first press only shows the button.
        stage.Press(GuiKey.Cancel);
        Assert.Equal(0, cutscene.Index);
        stage.Press(GuiKey.Cancel);
        Assert.Equal(new(4, 0, 0), actor.Transform.Position);
        Assert.Equal(2, cutscene.Index);
        var talk = stage.App.Dialogue.Current!;
        Assert.Equal((ConversationState.Choosing, "Halt! 3 coins."), (talk.State, talk.Line!.Text));
        Assert.Equal(0, ended);
        talk.Choose(0);
        stage.Step();
        Assert.True(cutscene.IsOver);
        Assert.Equal(["open_gate", "end"], ear.Heard);
        Assert.Equal((0.5f, 1), (stage.App.Cutscenes.Cover, ended));
        Assert.Empty(stage.Gui.Modals);
        Assert.Equal("", stage.Problems);
    }

    [Fact]
    public void A_cutscene_that_cannot_be_skipped_offers_no_button_and_a_wrong_step_is_reported()
    {
        using var stage = new Stage();
        var actor = stage.Add("Actor");
        var cutscene = stage.App.Cutscenes.Play(new CutsceneSettings
        {
            Skippable = false,
            Steps = [new() { Action = CutsceneAction.Animate, Clip = "Wave" }, new() { Action = CutsceneAction.Dialogue, Dialogue = "gone.dialogue" }, new() { Seconds = 5 }],
        }, actor);
        Assert.Contains("step 1 (Animate): the node has no running Animator", stage.Problems);
        Assert.Contains("step 2 (Dialogue)", stage.Problems);
        stage.Step();
        stage.Press(GuiKey.Cancel);
        stage.Press(GuiKey.Cancel);
        Assert.False(cutscene.IsOver);
        stage.App.Cutscenes.Skip();
        Assert.True(cutscene.IsOver);
        Assert.Contains("Step 1", Assert.Throws<ArgumentException>(() => stage.App.Cutscenes.Play(new CutsceneSettings { Steps = [new() { Seconds = -1 }] })).Message);
    }

    [Fact]
    public void Copies_of_a_cutscene_and_a_speaker_name_their_own_nodes_and_the_scene_file_keeps_them()
    {
        var root = new Node("Prefab");
        var actor = root.Add(new Node("Actor"));
        root.Components = new()
        {
            Cutscene = new() { Steps = [new() { Action = CutsceneAction.Move, TargetNode = actor.Id.ToString(), ToNode = root.Id.ToString() }] },
            Dialogue = new() { ActorNode = actor.Id.ToString(), Key = Key.F }, Subtitles = new() { Track = "a.srt" },
        };
        var scene = new Scene();
        scene.Root.Add(root);
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null).Root.Children[0].Components!;
        Assert.Equal(root.Components.Cutscene!.Steps, loaded.Cutscene!.Steps);
        Assert.Equal((root.Components.Dialogue, root.Components.Subtitles), (loaded.Dialogue, loaded.Subtitles));

        var copy = new NodeCopy(root).Root;
        var step = copy.Components!.Cutscene!.Steps[0];
        Assert.Equal((copy.Children[0].Id.ToString(), copy.Id.ToString()), (step.TargetNode, step.ToNode));
        Assert.Equal(copy.Children[0].Id.ToString(), copy.Components.Dialogue!.ActorNode);
    }

    private const string Lines = """
        key,en,de,ar
        talk.speaker.guard,,Wache,الحارس
        talk.start.1,,Halt! Her mit {coins} Münzen.,
        talk.start.2,,Zahlen.,
        talk.start.4,,Gehen.,
        song.1,,La la,
        song.speaker.Ann,,Anna,
        cutscene.hello,,Hallo,
        cutscene.hello.speaker,,Berta,
        dialogue.prompt,,Reden,
        """;

    [Fact]
    public void Texts_come_from_the_string_tables_and_change_with_the_language()
    {
        using var stage = new Stage();
        stage.App.Localization.Add("lines", StringTable.ParseCsv(Lines));
        var talk = stage.App.Dialogue.Start("talk.dialogue");
        stage.App.Subtitles.Play(new("song", [new(0, 60, "Do re") { Speaker = "Ann" }]));
        stage.App.Cutscenes.Play(new CutsceneSettings { BlockInput = false, Steps = [new() { Action = CutsceneAction.Line, Text = "Hello", Speaker = "Bertha", Key = "cutscene.hello", Seconds = 60 }] });
        stage.Step();
        // What no table has shows as written.
        Assert.Equal(("Guard", "Halt! 3 coins."), (talk.Line!.Speaker, talk.Line.Text));
        Assert.Equal(["Ann: Do re", "Bertha: Hello"], Shown());

        stage.App.Localization.Language = "de";
        stage.Step();
        Assert.Equal(("Wache", "Halt! Her mit 3 Münzen."), (talk.Line.Speaker, talk.Line.Text));
        Assert.Equal((talk.Line.Text, "Wache"), (stage.App.Dialogue.Box!.Text.Text, stage.App.Dialogue.Box.Name.Text));
        Assert.False(talk.IsRevealed);
        Assert.Equal(["Anna: La la", "Berta: Hallo"], Shown());
        talk.Advance();
        stage.Step();
        stage.Press(GuiKey.Down);
        stage.App.Localization.Language = "en";
        stage.Step();
        Assert.True(talk.IsRevealed);
        Assert.Equal(["Pay.", "Leave."], talk.Choices.Select(choice => choice.Text));
        // The player stays at the second one.
        Assert.Same(stage.App.Dialogue.Box.Choices.Children[1], stage.Gui.Focused);

        IEnumerable<string> Shown() => stage.App.Subtitles.Shown.Select(subtitle => $"{subtitle.Speaker}: {subtitle.Text}").Order();
    }

    [Fact]
    public void A_text_from_right_to_left_begins_at_the_right_of_the_box()
    {
        using var stage = new Stage();
        stage.Files["ar.dialogue"] = "speaker guard \"الحارس\"\n:: start\nguard: من هناك؟\n* أنا -> end";
        var talk = stage.App.Dialogue.Start("ar.dialogue", settings: new() { CharactersPerSecond = 0 });
        stage.Step();
        var canvas = new Recorder();
        stage.Gui.Draw(canvas);
        var text = canvas.Places.Single(entry => entry.Text == talk.Line!.Text);
        Assert.Equal(stage.App.Dialogue.Box!.Text.Bounds.Right, text.X + stage.Gui.MeasureText(text.Text, text.Size).X, 0.01f);
    }

    [Fact]
    public void A_voice_that_is_over_does_not_begin_again()
    {
        using var stage = new Stage();
        stage.Sounds["halt.wav"] = 0.05f;
        var talk = stage.App.Dialogue.Start("talk.dialogue");
        stage.Step();
        var voice = talk.Voice!;
        Assert.True(voice.IsPlaying);
        talk.Paused = true;
        stage.Step();
        Assert.False(voice.IsPlaying);
        talk.Paused = false;
        stage.Step();
        Assert.True(voice.IsPlaying);
        stage.App.Audio.Render(0.2);
        Assert.False(voice.IsPlaying);
        stage.Step();
        Assert.False(voice.IsPlaying);
        talk.Paused = true;
        stage.Step();
        talk.Paused = false;
        stage.Step();
        Assert.False(voice.IsPlaying);
    }

    [Fact]
    public void What_an_ended_handler_starts_gives_way_to_what_ended_it()
    {
        using var stage = new Stage();
        var idle = new CutsceneSettings { Steps = [new() { Seconds = 60 }] };
        stage.App.Cutscenes.Ended += _ => stage.App.Cutscenes.Play(idle);
        stage.App.Dialogue.Ended += _ => stage.App.Dialogue.Start("talk.dialogue");
        var first = stage.App.Cutscenes.Play(idle);
        stage.App.Cutscenes.Play(idle);
        Assert.True(first.IsOver);
        Assert.Single(stage.Gui.Modals);
        stage.App.Dialogue.Start("talk.dialogue");
        var talk = stage.App.Dialogue.Start("talk.dialogue");
        Assert.Same(talk, stage.App.Dialogue.Current);
        Assert.Equal(2, stage.Gui.Modals.Count);
        // By itself, the end of one can lead to the next.
        talk.Stop();
        Assert.NotNull(stage.App.Dialogue.Current);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_player_skips_a_cutscene_from_the_box_of_its_conversation(bool pointer)
    {
        using var stage = new Stage();
        stage.Files["hi.dialogue"] = ":: start\n: One.\n: Two.";
        var cutscene = stage.App.Cutscenes.Play(new CutsceneSettings { Steps = [new() { Action = CutsceneAction.Dialogue, Dialogue = "hi.dialogue" }, new() { Seconds = 60 }] });
        stage.Step();
        stage.Step();
        var skip = Rows<Vultured.Ui.Button>(stage.App.Dialogue.Box!).Single(button => button.Text == "Skip");
        Assert.True(skip.Visible);
        if (pointer) stage.Click(skip);
        else
        {
            stage.Press(GuiKey.Cancel);
            Assert.False(cutscene.IsOver);
            stage.Press(GuiKey.Cancel);
        }
        Assert.True(cutscene.IsOver);
        Assert.Empty(stage.Gui.Modals);
        // A talk of its own cannot be skipped.
        stage.App.Dialogue.Start("hi.dialogue");
        stage.Step();
        Assert.DoesNotContain(Rows<Vultured.Ui.Button>(stage.App.Dialogue.Box!), button => button.Visible);
    }

    [Fact]
    public void A_node_begins_its_cutscene_and_its_talk_and_a_shot_can_be_an_id()
    {
        using var stage = new Stage();
        var shot = stage.Shot("Close", new(0, 5, 0));
        stage.Files["id.dialogue"] = $":: start\n: Look. [shot: {shot.Id}]";
        stage.Add("Both", new()
        {
            Cutscene = new() { PlayOnStart = true, BlockInput = false, Steps = [new() { Seconds = 60 }] },
            Dialogue = new() { Asset = "id.dialogue", Trigger = DialogueTrigger.Appear },
        });
        stage.Step();
        stage.Step();
        Assert.NotNull(stage.App.Cutscenes.Current);
        Assert.NotNull(stage.App.Dialogue.Current);
        Assert.Equal(new(0, 5, 0), stage.Scene.MainCamera.Position);
        Assert.Equal("", stage.Problems);
    }
}
