using System.Numerics;
using Vultured;
using Vultured.Ui;
using Key = Silk.NET.Input.Key;

internal sealed class VideoScene : DemoScene
{
    private SceneRuntime _runtime = null!;
    private VideoScreenBehaviour _controls = null!;

    public override string Name => "video";
    public override string Description => "Un televisore e un pannello GUI riproducono un filmato con audio.";
    public override bool FreeCamera => false;

    protected override void OnLoad()
    {
        PlaceCamera(new(0.95f, 2.35f, 5.65f), new(0.58f, 1.88f, -0.7f));
        var wall = Paint(new(0.13f, 0.22f, 0.25f, 1), roughness: 0.92f);
        var wood = Paint(new(0.38f, 0.17f, 0.072f, 1), roughness: 0.75f);
        var trim = Paint(new(0.027f, 0.033f, 0.041f, 1), metallic: 0.32f, roughness: 0.47f);
        var brass = Paint(new(0.38f, 0.24f, 0.12f, 1), metallic: 0.54f, roughness: 0.55f);
        AddGround(new(0.12f, 0.15f, 0.17f, 1), checkered: false);
        Add("Back wall", Shared.Cube, wall, new(0, 3.2f, -2.35f), new(18f, 6.4f, 0.2f));
        Add("Side wall", Shared.Cube, wall, new(-5.4f, 3.2f, 1.7f), new(0.2f, 6.4f, 8));
        Add("Baseboard", Shared.Cube, trim, new(0, 0.12f, -2.18f), new(13, 0.24f, 0.13f));
        for (int i = 0; i < 9; i++)
            Add("Wall slat", Shared.Cube, wood, new(-4.75f + i * 0.18f, 2.35f, -2.19f), new(0.12f, 4.6f, 0.15f));

        Add("Media cabinet", Shared.Cube, wood, new(-0.95f, 0.59f, -1.05f), new(4.3f, 0.76f, 1.12f));
        Add("Cabinet front", Shared.Cube, trim, new(-0.95f, 0.59f, -0.47f), new(4.08f, 0.59f, 0.05f));
        for (int i = 0; i < 3; i++)
            Add("Drawer pull", Shared.Cube, brass, new(-2.31f + 1.36f * i, 0.66f, -0.43f), new(0.32f, 0.035f, 0.04f));
        Add("TV pedestal", Shared.Cube, trim, new(-0.95f, 1.11f, -0.97f), new(1.34f, 0.29f, 0.45f));
        Add("TV bezel", Shared.Cube, trim, new(-0.95f, 2.21f, -1f), new(3.86f, 2.25f, 0.22f));
        var screen = Add("TV screen", Shared.Cube, trim, new(-0.95f, 2.25f, -0.883f), new(3.62f, 2.03625f, 0.01f));
        var status = Paint(new(0.012f, 0.22f, 0.13f, 1));
        status.EmissiveColor = new(0.08f, 1, 0.4f);
        Add("TV status LED", Shared.Cube, status, new(0.77f, 1.16f, -0.873f), new(0.07f, 0.025f, 0.012f));
        Scene.PointLights.Add(new PointLight(new(1.9f, 3.4f, 2.2f), new(10, 6.7f, 4), 9));
        Scene.PointLights.Add(new PointLight(new(-3.7f, 2.8f, -0.25f), new(1.8f, 4, 5.5f), 5));
        Scene.Lighting = Lighting.Default with { SunColor = new(0.19f, 0.22f, 0.26f) };

        _runtime = Own(new SceneRuntime(App, Scene, assets: new SceneRuntimeResources
        {
            AssetPath = name => Path.Combine(AppContext.BaseDirectory, "Assets", name)
        }));
        _controls = _runtime.App.AddBehaviour<VideoScreenBehaviour>(screen);
        if (Options.Deterministic)
        {
            // Fixed playback position for the image comparison. Decode still runs on the worker.
            _controls.Player.Pause();
            _controls.Player.Seek(1.25);
            using var timeout = new CancellationTokenSource(System.TimeSpan.FromSeconds(15));
            _controls.Player.PrepareAsync(timeout.Token).GetAwaiter().GetResult();
        }
    }

    public override void Update(float deltaSeconds)
    {
        _runtime.Update(Time);
        DrawHint("P  Play / Pause     J / K  Seek     L  Loop     R  Playback speed");
    }

    public override void KeyDown(Key key) => _controls.HandleKey(key);

    protected override void OnUnload()
    {
        var player = _controls.Player;
        Log.Info($"Video: {player.PresentedFrames} frames, {player.DroppedFrames} dropped, PTS {player.PresentedTimestamp:F3} s, OpenAL clock used: {_controls.UsedAudioClock}.");
    }
}

internal sealed class VideoScreenBehaviour : Behaviour
{
    private Panel _panel = null!;
    private ProgressBar _progress = null!;
    private Button _play = null!;
    private Label _status = null!;

    public VideoPlayer Player { get; private set; } = null!;
    public bool UsedAudioClock { get; private set; }

    public override void Start()
    {
        Player = App.Videos.Open(App.AssetPath("video-signal.avi"));
        Player.Loop = true;
        Player.Volume = 0.25f;
        Player.BindMaterial(Node);

        _panel = App.Gui.Root.Add(new Panel
        {
            HorizontalAlign = Align.End, VerticalAlign = Align.Center, Margin = new Thickness(22),
        });
        var content = _panel.Add(new Stack { Spacing = 10 });
        content.Add(new Label("Video player") { Style = LabelStyle.Title });
        var image = content.Add(new Vultured.Ui.Image { Width = 304, Height = 171 });
        Player.BindImage(image);
        _progress = content.Add(new ProgressBar { Width = 304 });
        var buttons = content.Add(new Stack(Orientation.Horizontal) { Spacing = 8 });
        _play = buttons.Add(new Button("Pause") { Width = 86 });
        _play.Clicked += Toggle;
        buttons.Add(new Button("-1 s") { Width = 64 }).Clicked += () => Player.Seek(Player.Position - 1);
        buttons.Add(new Button("+1 s") { Width = 64 }).Clicked += () => Player.Seek(Player.Position + 1);
        _status = content.Add(new Label(""));
        Player.Play();
    }

    public override void Update(Time time)
    {
        UsedAudioClock |= Player.UsesAudioClock;
        _play.Text = Player.IsPlaying ? "Pause" : "Play";
        _progress.Value = Player.Duration > 0 ? (float)(Player.Position / Player.Duration) : 0;
        _progress.Text = $"{Player.Position:0.00} / {Player.Duration:0.00} s";
        _status.Text = Player.Error ?? $"{Player.PlaybackRate:0.##}x     Loop {(Player.Loop ? "on" : "off")}";
    }

    private void Toggle()
    {
        if (Player.IsPlaying) Player.Pause();
        else Player.Play();
    }

    public void HandleKey(Key key)
    {
        switch (key)
        {
            case Key.P: Toggle(); break;
            case Key.J: Player.Seek(Player.Position - 1); break;
            case Key.K: Player.Seek(Player.Position + 1); break;
            case Key.L: Player.Loop = !Player.Loop; break;
            case Key.R: Player.PlaybackRate = Player.PlaybackRate switch { 1f => 1.5f, 1.5f => 0.5f, _ => 1f }; break;
        }
    }

    public override void Stop()
    {
        App.Videos.Remove(Player);
        App.Gui.Root.Remove(_panel);
    }
}
