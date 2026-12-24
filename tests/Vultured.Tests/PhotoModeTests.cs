using System.Numerics;
using Silk.NET.Input;
using Vultured.Ui;
using Button = Vultured.Ui.Button;

namespace Vultured.Tests;

/// <summary>The photo mode, worked by scripts and by a player's keyboard, mouse and gamepad, on a scene that runs without a GPU.</summary>
[Collection("Physics")]
public sealed class PhotoModeTests
{
    private const float Frame = 1f / 60;
    private static readonly Vector2 Screen = new(1280, 720);

    /// <summary>Answers for the renderer, with the settings it was asked for.</summary>
    private sealed class Camera : ICaptureHost
    {
        public readonly List<(PictureSettings Settings, Texture? Logo)> Pictures = [];
        public Action<CaptureResult?, string?>? Pending;
        public ClipSettings? Clip;
        /// <summary>The seconds asked for with each recording, null for a clip, and what became of them.</summary>
        public readonly List<string> Takes = [];

        public (int Width, int Height) Screen => (1280, 720);
        public string Game => "Test";
        public void TakePicture(PictureSettings settings, Texture? logo, string? directory, Action<CaptureResult?, string?> done)
        {
            Pictures.Add((settings, logo));
            Pending = done;
        }

        public IClipTake Record(ClipSettings settings, string? directory, double? keep, Action<string> failed)
        {
            Clip = settings;
            Takes.Add($"start {keep}");
            return new Take(Takes);
        }

        private sealed class Take(List<string> log) : IClipTake
        {
            public double Seconds => 1;
            public ClipStats Stats => new("test", 30, 0, 0, 0);
            public void Save(Action<CaptureResult?, string?> done)
            {
                log.Add("save");
                done(new("clip.mp4", 1280, 720, 10), null);
            }
            public void Cancel() => log.Add("cancel");
        }
    }

    /// <summary>Textures that are on their way.</summary>
    private sealed class Loading : TextureStreaming.IBackend
    {
        public IReadOnlyList<TextureResidency> List() => [];
        public void Request(TextureRequest request) { }
        public void Release(TextureRequest request) { }
    }

    [Fact]
    public void A_picture_of_the_photo_mode_waits_until_the_textures_are_sharp()
    {
        using var game = new Game(new());
        var textures = game.App.Textures = new(new Loading()) { IsSharp = false };
        game.Step();
        game.App.PhotoMode.Open();
        game.App.PhotoMode.Picture = new() { Scale = 2 };
        _ = game.App.PhotoMode.TakePicture();
        for (var frame = 0; frame < 3; frame++)
        {
            textures.EndFrame();
            game.Step();
        }
        Assert.Empty(game.Host.Pictures);
        Assert.Equal((2, true), (textures.PictureScale, game.App.Captures.TakingPicture));
        textures.IsSharp = true;
        textures.EndFrame();
        game.Step();
        Assert.Single(game.Host.Pictures);

        // One that still waits is taken before the photo mode gives the camera back.
        textures.IsSharp = false;
        _ = game.App.PhotoMode.TakePicture();
        game.App.PhotoMode.Close();
        Assert.Equal(2, game.Host.Pictures.Count);
    }

    private sealed class Game : IDisposable
    {
        private readonly ScriptAssembly _scripts = new(Type.EmptyTypes);
        private readonly string _saves = Path.Combine(Path.GetTempPath(), $"vultured-photo-{Guid.NewGuid():N}");
        private readonly ScriptedInput _devices = new("");
        private readonly GuiGamepads _pads = new();
        private readonly GuiInput _guiInput = new();
        private readonly InputActions _input;
        private readonly SceneRuntime _runtime;
        private Time Time => App.Time;
        public readonly Gui Gui = new(new MonospaceMetrics());
        public readonly Camera Host = new();
        public readonly Scene Scene = new();
        public readonly Node Hero;

        public Game(PhotoModeSettings? component = null, bool cameraNode = true, Action<Scene>? build = null)
        {
            if (cameraNode) Scene.Root.Add(new Node("Main camera") { Components = new() { Camera = new() { Main = true } } });
            Hero = Scene.Root.Add(new Node("Hero"));
            Hero.Transform.Position = new(0, 0, -4);
            if (component is not null)
                Scene.Root.Add(new Node("Photo") { Components = new() { PhotoMode = component with { SubjectNode = Hero.Id.ToString() } } });
            build?.Invoke(Scene);
            _input = new(_devices, new InputActionMap([new("Game", true, [new("Jump", InputActionType.Button, [new("Key/Space"), new("Pad/A")]), new("Photo", InputActionType.Button, [new("Pad/Back")])])]),
                null, new InputHost { Gui = Gui, KeyboardBlocked = () => Gui.WantsKeyboard, PointerBlocked = () => Gui.WantsPointer, GamepadBlocked = () => Gui.WantsGamepad });
            var captures = new Captures(Host);
            _runtime = new(null!, Scene, null, new()
            {
                Saves = new(new SaveGames(new FileSaveStorage(_saves))), Input = _input, InputBindings = new(_devices.Keyboards[0].IsKeyPressed),
                Captures = captures, PhotoMode = new(Gui, captures, _input),
            }, isolatedWidgets: true, sharedScripts: _scripts);
            Step();
        }

        public AppServices App => _runtime.App;
        public PhotoMode Photo => App.PhotoMode;
        public Vultured.Camera Main => Scene.MainCamera;
        public InputActions Input => _input;

        public void Step(string devices = "", GuiInput? gui = null, int frames = 1)
        {
            _devices.Run(devices);
            for (var frame = 0; frame < frames; frame++)
            {
                Time.Advance(Frame);
                foreach (var e in gui?.Events ?? []) _guiInput.Add(e);
                _pads.Poll(_devices, Gui.WantsGamepad ? _guiInput : null, Frame);
                Gui.Update(_guiInput, Screen, Frame);
                _guiInput.Clear();
                gui = null;
                _input.Update(Frame);
                _runtime.Update(Time);
            }
        }

        /// <summary>What the renderer does after the frame.</summary>
        public void Drawn() => Scene.Cameras.Restore();

        public T Control<T>(string key) where T : Widget =>
            Widgets(Widgets(Gui.Modals[^1]).OfType<SettingsRowView>().Single(view => view.Row.Key == key)).OfType<T>().First();
        public Button Button(string text) => Widgets(Gui.Modals[^1]).OfType<Button>().First(button => button.Text == text);

        public void Click(Widget widget, float along = 0.5f)
        {
            Gui.SetFocus(widget);
            Step();
            Step(gui: new GuiInput().Click(widget.Bounds.Position + widget.Bounds.Size * new Vector2(along, 0.5f)));
        }

        private static IEnumerable<Widget> Widgets(Widget root) => root.Children.SelectMany(Widgets).Prepend(root);

        public void Dispose()
        {
            _runtime.Dispose();
            _input.Dispose();
            _scripts.Unload();
            try { Directory.Delete(_saves, recursive: true); }
            catch (IOException) { }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_script_opens_it_moves_the_camera_and_the_game_gets_its_picture_and_time_back(bool cameraNode)
    {
        using var game = new Game(cameraNode: cameraNode);
        game.Main.Position = new(0, 1, 0);
        game.Main.FieldOfView = 1;
        game.App.Time.Scale = 0.5f;
        var changes = new List<bool>();
        game.Photo.OpenChanged += changes.Add;
        game.Photo.Open();
        Assert.Equal(0, game.App.Time.Scale);
        Assert.Equal(new Vector3(0, 1, 0), game.Photo.Camera.Position);
        Assert.Equal(1, game.Photo.Camera.FieldOfView, 4);

        game.Photo.Camera.Position = new(2, 1, 0);
        game.Photo.Camera.Yaw = 0.5f;
        game.Photo.Camera.Roll = 0.4f;
        game.Photo.Camera.FieldOfView = 0.5f;
        game.Step();
        Near(new(2, 1, 0), game.Main.Position);
        Near(new(MathF.Sin(0.5f), 0, -MathF.Cos(0.5f)), game.Main.Forward);
        // Leaning clockwise takes the top of the picture to the right.
        Assert.Equal(MathF.Sin(0.4f), Vector3.Dot(game.Main.Up, new(MathF.Cos(0.5f), 0, MathF.Sin(0.5f))), 3);
        Assert.Equal(0.5f, game.Main.FieldOfView, 4);

        // Between the frames the scripts see the game's own camera.
        game.Drawn();
        Near(new(0, 1, 0), game.Main.Position);
        Near(-Vector3.UnitZ, game.Main.Forward);
        Near(Vector3.UnitY, game.Main.Up);
        Assert.Equal(1, game.Main.FieldOfView, 4);

        game.Step();
        game.Photo.Close();
        game.Step();
        Near(new(0, 1, 0), game.Main.Position);
        Assert.Equal(0.5f, game.App.Time.Scale);
        Assert.Equal([true, false], changes);
    }

    [Fact]
    public void The_component_gives_the_player_a_key_and_an_action_and_taking_it_away_closes_it()
    {
        using var game = new Game(new() { OpenKey = Key.F9, OpenAction = "Photo", MaxDistance = 6 });
        Assert.True(game.Photo.IsEnabled);
        game.Step("key F9 down");
        Assert.True(game.Photo.IsOpen);
        game.Step(frames: 5);
        Assert.True(game.Photo.IsOpen);
        // The game's own actions rest meanwhile.
        game.Step("key F9 up; key Space down");
        Assert.False(game.Input.Action("Jump").Held);
        game.Step("key Space up; key F9 down");
        Assert.False(game.Photo.IsOpen);

        game.Step("key F9 up");
        game.Step("pad Back down");
        Assert.True(game.Photo.IsOpen);
        game.Step("pad Back up");
        // B closes the panel as it does any dialog.
        game.Step("pad B down");
        Assert.False(game.Photo.IsOpen);

        var node = game.Scene.Root.Find("Photo")!;
        node.Components = node.Components! with { PhotoMode = node.Components.PhotoMode! with { MaxDistance = 3 } };
        game.Step("pad B up");
        Assert.Equal(3, game.Photo.Settings.MaxDistance);
        game.Photo.Open();
        node.Components = node.Components with { PhotoMode = null };
        game.Step();
        Assert.False(game.Photo.IsOpen);
        Assert.False(game.Photo.IsEnabled);
    }

    [Fact]
    public void The_camera_stops_at_the_distance_of_the_game_and_at_walls()
    {
        using var game = new Game(new() { MaxDistance = 6, MoveSpeed = 4 }, build: scene =>
        {
            var wall = scene.Root.Add(new Node("Wall") { Components = new() { Body = new() { BoxSize = new(1, 20, 20) } } });
            wall.Transform.Position = new(3, 0, 0);
        });
        game.Photo.Open();
        // To the right is the wall, whose face is at 2.5.
        game.Step("key D down", frames: 120);
        Assert.InRange(game.Main.Position.X, 2.2f, 2.35f);
        // Along it the camera slides.
        game.Step("key W down", frames: 30);
        Assert.InRange(game.Main.Position.X, 2.2f, 2.35f);
        Assert.InRange(game.Main.Position.Z, -2.1f, -1.5f);
        // To the left there is only the limit around the subject.
        game.Step("key D up; key W up; key A down", frames: 300);
        Assert.Equal(6, Vector3.Distance(game.Main.Position, game.Photo.Camera.Anchor), 2);
    }

    [Fact]
    public void An_orbit_keeps_the_subject_in_the_middle()
    {
        using var game = new Game(new() { SubjectHeight = 1 });
        game.Photo.Open();
        game.Photo.Camera.Mode = PhotoCameraMode.Orbit;
        game.Photo.Camera.Distance = 3;
        // Drags across the picture turn it.
        game.Step(gui: new GuiInput().PointerMove(new(200, 300)).PointerDown(new(200, 300)));
        for (var x = 220; x <= 500; x += 40)
        {
            game.Step(gui: new GuiInput().PointerMove(new(x, 300)));
            var middle = game.Main.WorldToViewportPoint(new(0, 1, -4), Screen);
            Near(new(0.5f, 0.5f, 3), new(middle.Position, middle.ViewDistance));
        }
        Assert.True(Vector3.Distance(game.Main.Position, new(0, 1, -1)) > 1);
        game.Step(gui: new GuiInput().PointerUp(new(500, 300)));
        game.Step(gui: new GuiInput().Wheel(5));
        Assert.True(game.Photo.Camera.Distance < 2);
    }

    [Fact]
    public void The_look_reaches_the_picture_of_the_photo_and_no_other()
    {
        using var game = new Game();
        var before = game.App.GetBlendedPost();
        game.Photo.Open();
        game.Photo.Look = game.Photo.Look with { Exposure = 1, Filter = "Noir", FilterStrength = 0.5f, Vignette = 0.6f, DepthOfField = true, FocusDistance = 3, Aperture = 1.4f };
        game.Step();
        var photo = game.App.GetBlendedPost();
        Assert.Equal(before.Exposure * 2, photo.Exposure, 4);
        Assert.Equal(0.5f, photo.PostProcessing.Saturation, 4);
        Assert.Equal(0.6f, photo.PostProcessing.Vignette, 4);
        Assert.Equal((true, 3f, 1.4f), (photo.PostProcessing.DepthOfField, photo.PostProcessing.FocusDistance, photo.PostProcessing.Aperture));
        Assert.Equal(before.PostProcessing, game.App.GetBlendedPost(new(50, 0, 0)).PostProcessing);

        Assert.Throws<ArgumentException>(() => game.Photo.Look = game.Photo.Look with { Filter = "Missing" });
        game.Photo.Filters.Add(new("Mine", new() { Saturation = 2 }));
        game.Photo.Look = game.Photo.Look with { Filter = "Mine", FilterStrength = 1 };
        game.Step();
        Assert.Equal(2, game.App.GetBlendedPost().PostProcessing.Saturation);

        game.Photo.Close();
        Assert.Equal(before.PostProcessing, game.App.GetBlendedPost().PostProcessing);
    }

    [Fact]
    public void Clicking_the_picture_focuses_on_what_is_there()
    {
        using var game = new Game(build: scene =>
        {
            var crate = scene.Root.Add(new Node("Crate") { Components = new() { Body = new() { BoxSize = new(2, 2, 2) } } });
            crate.Transform.Position = new(0, 0, -8);
        });
        game.Photo.Open();
        game.Step();
        game.Step(gui: new GuiInput().Click(Screen / 2));
        Assert.True(game.Photo.Look.DepthOfField);
        Assert.InRange(game.Photo.Look.FocusDistance, 6.9f, 7.05f);
        // Off its middle the lens still focuses on the plane of the face.
        Assert.InRange(game.Photo.FocusAt(new(0.53f, 0.55f)), 6.9f, 7.05f);
        Assert.True(game.Photo.FocusAt(new(0.05f, 0.05f)) > 500);
    }

    [Fact]
    public void A_gamepad_alone_changes_the_filter_and_takes_the_picture()
    {
        using var game = new Game(new());
        game.Photo.Open();
        game.Step();
        void Tap(string button)
        {
            game.Step($"pad {button} down");
            game.Step($"pad {button} up");
        }
        // The left stick moves the camera, not the focus.
        game.Gui.SetFocus(game.Button(PhotoMode.CameraPage));
        game.Step("stick left 0 -1", frames: 20);
        Assert.Same(game.Button(PhotoMode.CameraPage), game.Gui.Focused);
        Assert.True(game.Photo.Camera.Position.Z < -0.5f);
        game.Step("stick left 0 0; stick right 1 0", frames: 10);
        Assert.True(game.Photo.Camera.Yaw > 0.1f);
        game.Step("stick right 0 0");

        Tap("DPadRight");
        Tap("A");
        for (var presses = 0; game.Gui.Focused is not Select && presses < 10; presses++) Tap("DPadDown");
        Tap("A");
        Tap("DPadDown");
        Tap("A");
        Assert.Equal(game.Photo.Filters[0].Name, game.Photo.Look.Filter);

        Tap("Y");
        Assert.False(game.Photo.PanelVisible);
        Tap("Y");
        Assert.True(game.Photo.PanelVisible);
        Tap("X");
        Assert.Single(game.Host.Pictures);
    }

    [Fact]
    public async Task Taking_a_picture_uses_the_size_and_frame_and_holds_the_camera_still()
    {
        using var game = new Game(new() { Logo = "Textures/logo.png", Folder = CaptureFolder.Saves });
        CaptureResult? told = null;
        game.App.Captures.PictureSaved += result => told = result;
        game.Photo.Open();
        game.Step();
        game.Click(game.Button(PhotoMode.PicturePage));
        game.Photo.Picture = new() { Scale = 2, Supersampled = true };
        game.Photo.Look = game.Photo.Look with { Frame = new() { Style = PhotoFrameStyle.Border, Logo = "Textures/logo.png" } };
        game.Step();
        Assert.Equal(1, game.Control<Select>("picture.size").SelectedIndex);

        game.Click(game.Button("Take picture"));
        var (settings, _) = Assert.Single(game.Host.Pictures);
        Assert.Equal((2f, true, false, CaptureFolder.Saves, PhotoFrameStyle.Border), (settings.Scale, settings.Supersampled, settings.IncludeHud, settings.Folder, settings.Frame.Style));
        game.Step("key W down", frames: 5);
        Assert.Equal(0, game.Photo.Camera.Position.Z, 4);
        Assert.False(game.Button("Take picture").Enabled);

        var again = game.Photo.TakePicture();
        game.Host.Pending!(new("C:/Pictures/shot.png", 2560, 1440, 5), null);
        Assert.Equal("C:/Pictures/shot.png", (await again).Path);
        Assert.Equal(2560, told!.Width);
    }

    [Fact]
    public void The_player_disappears_from_the_photo_only()
    {
        using var game = new Game(new());
        game.Photo.Open();
        game.Photo.HideSubject = true;
        game.Step();
        Assert.False(game.Hero.Visible);
        game.Drawn();
        Assert.True(game.Hero.Visible);
        game.Step();
        game.Photo.Close();
        game.Step();
        Assert.True(game.Hero.Visible);
    }

    [Fact]
    public void A_game_adds_and_removes_rows_and_restyles_the_panel()
    {
        using var game = new Game(new());
        var stickers = 0;
        game.Photo.Section(PhotoMode.FramePage).AddSlider("mine.stickers", "Stickers", 0, 5, 0, 1).Changed += value => stickers = (int)value;
        Assert.True(game.Photo.Section(PhotoMode.CameraPage).Remove("camera.roll"));
        Assert.True(game.Photo.RemoveSection(PhotoMode.PicturePage));
        game.Photo.Find("subject.hide")!.Visible = false;
        game.Photo.Built += screen => (screen.Side.HorizontalAlign, screen.Title.Text) = (Align.Start, "Say cheese");
        game.Photo.Open();
        game.Step();

        Assert.True(game.Button("Close").Bounds.X < 640);
        Assert.Null(game.Photo.Find("camera.roll"));
        Assert.False(game.Photo.Find("subject.hide")!.Visible);
        Assert.DoesNotContain(game.Photo.Sections, section => section.Name == PhotoMode.PicturePage);
        game.Click(game.Button(PhotoMode.FramePage));
        game.Click(game.Control<Slider>("mine.stickers"), 0.98f);
        Assert.Equal(5, stickers);
    }

    [Fact]
    public void The_player_records_a_video_without_the_panel()
    {
        using var game = new Game(new());
        CaptureResult? clip = null;
        game.App.Captures.ClipSaved += result => clip = result;
        game.Photo.Open();
        game.Step();
        game.Click(game.Button(PhotoMode.PicturePage));
        game.Click(game.Control<Button>("clip.record"));
        Assert.True(game.App.Captures.IsRecording);
        Assert.False(game.Host.Clip!.IncludeHud);
        game.Step(frames: 2);
        game.Click(game.Button("Stop and save"));
        Assert.Equal("clip.mp4", clip!.Path);
        Assert.False(game.App.Captures.IsRecording);
    }

    [Fact]
    public void A_script_that_sets_the_time_while_it_is_open_keeps_its_choice()
    {
        using var game = new Game(new() { TimeScale = 0.1f });
        game.Photo.Open();
        Assert.Equal(0.1f, game.App.Time.Scale);
        game.App.Time.Scale = 0.3f;
        game.Photo.Close();
        Assert.Equal(0.3f, game.App.Time.Scale);
    }

    [Fact]
    public void The_player_changes_the_pose_while_the_game_stands_still()
    {
        using var game = new Game(new());
        var model = SkinnedGltfFixture.Import();
        AnimatorSettings settings = new() { ClipIndex = 0 };
        var (group, other) = (game.Hero.Add(ModelHierarchy.CreateHierarchy(model, "hero.glb")), game.Scene.Root.Add(ModelHierarchy.CreateHierarchy(model, "other.glb")));
        foreach (var node in new[] { group, other }) game.App.SetAnimator(node, settings.Create(ModelInstance.Bind(model, node)));
        float Position(Node node) => game.App.GetAnimator(node)!.Layers[0].Position;
        game.Photo.Open();
        game.Step();
        var (still, others) = (Position(group), Position(other));
        game.Step(frames: 5);
        Assert.Equal(still, Position(group));
        game.Click(game.Control<Button>("subject.pose"));
        Assert.True(Position(group) > still);
        Assert.Equal(others, Position(other));
    }

    [Fact]
    public void The_browser_says_that_it_draws_no_depth_of_field()
    {
        using var input = new InputActions(new ScriptedInput(""));
        var photo = new PhotoMode(new Gui(new MonospaceMetrics()), new Captures(null), input, browser: true);
        foreach (var key in new[] { "focus.on", "focus.distance", "focus.aperture" })
            Assert.Contains("browser", photo.Find(key)!.Unavailable!());
        Assert.Null(photo.Find("look.exposure")!.Unavailable?.Invoke());
    }

    [Fact]
    public void Copies_of_the_player_and_the_component_stay_together()
    {
        var rig = new Node("Rig");
        var hero = rig.Add(new Node("Hero"));
        rig.Add(new Node("Photo") { Components = new() { PhotoMode = new() { SubjectNode = hero.Id.ToString() } } });
        var copy = new NodeCopy(rig).Root;
        Assert.Equal(copy.Find("Hero")!.Id.ToString(), copy.Find("Photo")!.Components!.PhotoMode!.SubjectNode);
    }

    private static void Near(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 1e-3f, $"Expected {expected}, got {actual}.");

    [Fact]
    public void The_distance_slider_ends_where_the_camera_does()
    {
        using var game = new Game(new() { MaxDistance = 25 });
        game.Photo.Open();
        game.Photo.Camera.Mode = PhotoCameraMode.Orbit;
        game.Photo.Camera.Distance = 20;
        game.Step(frames: 2);
        var slider = game.Control<Slider>("camera.distance");
        Assert.Equal((25f, 20f, 20f), (slider.Max, slider.Value, game.Photo.Camera.Distance));
    }

    [Fact]
    public void The_sample_script_holds_the_last_seconds_and_saves_them_again_and_again()
    {
        using var game = new Game();
        var saved = 0;
        game.App.Captures.ClipSaved += _ => saved++;
        var script = game.App.AddBehaviour<LastSecondsScript>(game.Hero);
        script.Seconds = 5;
        game.Step();
        Assert.Equal(0, game.App.Captures.KeptSeconds);

        for (var press = 0; press < 3; press++)
        {
            script.KeepOrSave();
            game.Step();
            Assert.Equal((5, press), (game.App.Captures.KeptSeconds, saved));
        }
        game.App.RemoveBehaviour(script);
        game.Step();
        Assert.Equal(0, game.App.Captures.KeptSeconds);
        Assert.Equal(["start 5", "save", "save", "cancel"], game.Host.Takes);
    }

    private sealed class Painter : IWorldCanvasPainter
    {
        public int Painted;
        public void Paint(WorldCanvas canvas) => Painted++;
    }

    /// <summary>A character and a screen behind the camera of the game, which only the photo looks at while the game stands still.</summary>
    [Fact]
    public void What_only_the_photo_camera_sees_is_posed_and_painted()
    {
        var painter = new Painter();
        using var game = new Game(new());
        var model = Physics.RagdollHumanoid.Create(Vector4.One);
        Animator Walk(float x, AnimatorCulling culling)
        {
            var node = game.Scene.Root.Add(ModelHierarchy.CreateHierarchy(model, "walker.glb"));
            node.Transform.Position = new(x, 0, 6);
            var animator = new AnimatorSettings { ClipIndex = 1, Culling = culling }.Create(ModelInstance.Bind(model, node));
            game.App.SetAnimator(node, animator);
            return animator;
        }
        var (walker, twin) = (Walk(0, AnimatorCulling.Pose), Walk(1, AnimatorCulling.Always));
        game.App.WorldUi.Painter = painter;
        var screen = game.Scene.CreateWorldCanvas("Screen", new(0, 1, 4), new() { Width = 1, Height = 1 });
        var text = new Label("HI");
        game.App.GetWorldCanvas(screen)!.Show(text);
        game.Main.Position = new(0, 1, 0);
        for (var frame = 0; frame < 40; frame++)
        {
            // Every screen gets a first picture, seen or not.
            if (frame == 20) (text.Text, painter.Painted) = ("HO", 0);
            game.Step();
            game.Drawn();
        }
        Assert.False(walker.Visible);
        Assert.Equal(0, painter.Painted);

        game.Photo.Open();
        game.Step();
        game.Photo.Camera.Position = new(0, 1, 1);
        game.Photo.Camera.LookAt(new(0, 1, 6));
        for (var frame = 0; frame < 3; frame++) { game.Drawn(); game.Step(); }

        Assert.Equal(0, game.App.Time.Delta);
        Assert.True(walker.Visible);
        Assert.Equal(1, painter.Painted);
        Near(Hand(twin) - Vector3.UnitX, Hand(walker));

        static Vector3 Hand(Animator animator) => Vector3.Transform(new(0, -0.3f, 0), animator.Model.Root.Find("LowerArm.L")!.WorldMatrix);
    }

    [Fact]
    public void Weather_that_changes_waits_while_the_photo_mode_is_open()
    {
        using var game = new Game(new());
        var weather = game.Scene.Weather = new(WeatherPreset.Clear);
        void Run(int frames) { for (var frame = 0; frame < frames; frame++) { game.Step(); weather.Update(game.App.Time.Delta, default); } }
        Run(1);
        weather.SetProfile("Rain", 4);
        Run(60);
        var (rain, wind) = (weather.Current.Rain, weather.WindOffset);
        Assert.True(rain > 0 && weather.Transitioning);

        game.Photo.Open();
        Run(120);
        Assert.Equal((rain, wind), (weather.Current.Rain, weather.WindOffset));

        game.Photo.Close();
        Run(300);
        Assert.False(weather.Transitioning);
        Assert.True(weather.Current.Rain > rain);
    }
}
