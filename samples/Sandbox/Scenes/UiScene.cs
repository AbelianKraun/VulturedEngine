using System.Numerics;
using Vultured;
using Vultured.Ui;
using Silk.NET.Vulkan;
using Key = Silk.NET.Input.Key;
using MouseButton = Silk.NET.Input.MouseButton;

/// <summary>
/// Screens, text, sound and 2D overlays in one hall. Along the back wall: a TV playing a video (with its GUI player
/// panel), three paintable surfaces under a 3D text sign, and a monitor fed by an inspection camera. In front: a spark
/// fountain with a positional hum, the 3D text exhibits and the inspected model. The canvas draws a HUD title, a
/// crosshair and the inspection feed. A cube in front moves with input actions, and a model of a monitor shows the window that scripts resize. Z tries out the screen of a phone. To the right of where the camera starts, GUIs on objects open a door; 5 steps up to them. Behind it, a ticket board speaks six languages; 6 looks at it. Far to the left a guard keeps a bridge; 0 goes there, E talks to him and 8 plays a cutscene. G opens the GUI widget gallery and V cycles split-screen layouts.
/// </summary>
internal sealed class UiScene : DemoScene
{
    private static readonly Lazy<WorldTextFont> Font = new(() => WorldTextFont.FromFile(SystemFonts.FindDefault()));
    private static readonly Vector3 Tv = new(-7.0f, 0, 0);
    private static readonly Vector3 Painting = new(0, 0, -1.2f);
    private static readonly Vector3 Cameras = new(5.6f, 0, 0);
    private static readonly Vector3 SparkFountain = new(-4.6f, 0.05f, 3.4f);
    private static readonly Vector3 Exhibits = new(0, 0, 3.4f);
    private static readonly Vector3 Actions = new(2.6f, 0, 6.8f);
    private static readonly Vector3 MonitorModel = new(0.2f, 0, 7.4f);
    private static readonly Vector3 SettingsConsole = new(-2.2f, 0, 7.6f);
    private static readonly Vector3 Terminal = new(13.5f, 0, 9);
    private static readonly Vector3 Languages = new(3, 0, 20);
    private static readonly Vector3 Bridge = new(-19, 0, 11);
    private const int PaintSize = 256;
    private static readonly PaintBrush[] Brushes =
        Enum.GetValues<PaintBlendMode>().Select(mode => new PaintBrush(13, 0.6f, 0.45f, new(0.13f, 0.75f, 1, 0.92f), mode)).ToArray();
    private static readonly int[] Layouts = [1, 2, 4];

    private SceneRuntime _runtime = null!;
    private VideoScreenBehaviour _video = null!;
    private InputStation _input = null!;
    private WindowStation _window = null!;
    private MenuStation _menu = null!;
    private AudioSource _beep = null!;
    private readonly List<WorldText> _styled = [];
    private bool _textEffects = true;
    private readonly Dictionary<Node, DynamicTexture> _surfaces = [];
    private RenderTexture _stampTarget = null!;
    private AdditiveBrushStamp _stamp = null!;
    private bool _stampPending = true;
    private PaintBlendMode _mode;
    private Node? _lastPainted;
    private Vector2 _lastUv;
    private ViewTexture _feed = null!;
    private View _offscreen = null!;
    private View[] _views = [];
    private int _layout;
    private Node _rotor = null!;
    private Panel _gallery = null!;
    private Theme _previousTheme = null!;

    public override string Name => "ui";
    public override string Description =>
        "Video on a TV and a GUI panel, the GUI widget gallery, UV painting and GPU stamps, 3D text, positional audio, a 2D HUD, a monitor camera, split-screen views, input actions, a phone's screen, a settings menu, GUIs on a keypad and a monitor, a ticket board in six languages, and a talk with choices, subtitles and a cutscene.";

    protected override void OnLoad()
    {
        // The camera looks right of centre so the video player panel on the right covers only wall.
        PlaceCamera(new(3, 4.3f, 13.6f), new(3, 1.7f, -0.6f));
        AddGround(new(0.30f, 0.34f, 0.40f, 1), checkered: false);
        var wall = Paint(new(0.13f, 0.22f, 0.25f, 1), roughness: 0.92f);
        var trim = Paint(new(0.027f, 0.033f, 0.041f, 1), metallic: 0.32f, roughness: 0.47f);
        Add("Back wall", Shared.Cube, wall, new(0, 3.2f, -2.35f), new(26f, 6.4f, 0.2f));
        Add("Baseboard", Shared.Cube, trim, new(0, 0.12f, -2.18f), new(26, 0.24f, 0.13f));
        AddTvStation(wall, trim);
        AddPaintingStation();
        AddTextStation();
        AddCamerasStation();
        AddAudioStation();
        AddInputStation();
        AddWindowStation();
        AddMenuStation();
        AddTerminalStation(trim);
        AddLanguageStation(trim);
        AddBridgeStation(trim);

        _previousTheme = App.Gui.Theme;
        _gallery = GuiGallery.Build(App.Gui);
        if (App.ShowStats && App.Window.Size.X >= 1200)
            _gallery.Margin = new Thickness(320, 16, 16, 16);

        _runtime = Own(new SceneRuntime(App, Scene, assets: new SceneRuntimeResources
        {
            AssetPath = name => Path.Combine(AppContext.BaseDirectory, "Assets", name)
        }));
        _video = _runtime.App.AddBehaviour<VideoScreenBehaviour>(Scene.Root.Find("TV screen")!);
        _input = _runtime.App.AddBehaviour<InputStation>(Scene.Root.Find("Input cube")!);
        _window = _runtime.App.AddBehaviour<WindowStation>(Scene.Root.Find("Window station")!, station => station.Picture = Scene.Root.Find("Window picture"));
        _menu = _runtime.App.AddBehaviour<MenuStation>(Scene.Root.Find("Menu station")!);
        _runtime.App.AddBehaviour<TerminalStation>(Scene.Root.Find("Terminal station")!);
        _runtime.App.AddBehaviour<LanguageStation>(Scene.Root.Find("Language station")!);
        _runtime.App.AddBehaviour<BridgeStation>(Scene.Root.Find("Bridge station")!);
        _runtime.App.AddBehaviour<PhoneStation>(Scene.Root.Add(new Node("Phone station")));
        if (Options.Deterministic)
        {
            // Fixed playback position for the image comparison. Decode still runs on the worker.
            _video.Player.Pause();
            _video.Player.Seek(1.25);
            using var timeout = new CancellationTokenSource(System.TimeSpan.FromSeconds(15));
            _video.Player.PrepareAsync(timeout.Token).GetAwaiter().GetResult();
        }
    }

    private void AddTvStation(Material wall, Material trim)
    {
        var wood = Paint(new(0.38f, 0.17f, 0.072f, 1), roughness: 0.75f);
        var brass = Paint(new(0.38f, 0.24f, 0.12f, 1), metallic: 0.54f, roughness: 0.55f);
        Add("Side wall", Shared.Cube, wall, Tv + new Vector3(-5.4f, 3.2f, 1.7f), new(0.2f, 6.4f, 8));
        for (int i = 0; i < 9; i++)
            Add("Wall slat", Shared.Cube, wood, Tv + new Vector3(-4.75f + i * 0.18f, 2.35f, -2.19f), new(0.12f, 4.6f, 0.15f));
        Add("Media cabinet", Shared.Cube, wood, Tv + new Vector3(0, 0.59f, -1.05f), new(4.3f, 0.76f, 1.12f));
        Add("Cabinet front", Shared.Cube, trim, Tv + new Vector3(0, 0.59f, -0.47f), new(4.08f, 0.59f, 0.05f));
        for (int i = 0; i < 3; i++)
            Add("Drawer pull", Shared.Cube, brass, Tv + new Vector3(-1.36f + 1.36f * i, 0.66f, -0.43f), new(0.32f, 0.035f, 0.04f));
        Add("TV pedestal", Shared.Cube, trim, Tv + new Vector3(0, 1.11f, -0.97f), new(1.34f, 0.29f, 0.45f));
        Add("TV bezel", Shared.Cube, trim, Tv + new Vector3(0, 2.21f, -1f), new(3.86f, 2.25f, 0.22f));
        Add("TV screen", Shared.Cube, trim, Tv + new Vector3(0, 2.25f, -0.883f), new(3.62f, 2.03625f, 0.01f));
        var status = Paint(new(0.012f, 0.22f, 0.13f, 1));
        status.EmissiveColor = new(0.08f, 1, 0.4f);
        Add("TV status LED", Shared.Cube, status, Tv + new Vector3(1.72f, 1.16f, -0.873f), new(0.07f, 0.025f, 0.012f));
        AddPointLight(Tv + new Vector3(2.85f, 3.4f, 2.2f), new(10, 6.7f, 4), 9);
        AddPointLight(Tv + new Vector3(-2.75f, 2.8f, -0.25f), new(1.8f, 4, 5.5f), 5);
    }

    private void AddPaintingStation()
    {
        var quad = Own(Mesh.Create(Device, MeshData.Plane()));
        var vertical = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        var left = Own(new DynamicTexture(Device, PaintSize, PaintSize, Grid(), name: "Paintable panel"));
        var globe = Own(new DynamicTexture(Device, PaintSize, PaintSize, Grid(), name: "Paintable sphere"));
        SeedPaint(left, globe);
        var panel = Add("UV panel", quad, PaintableMaterial(left), Painting + new Vector3(-2.6f, 1.32f, 0), new(2.1f));
        panel.Transform.Rotation = vertical;
        var sphere = Add("UV sphere", Shared.Sphere, PaintableMaterial(globe), Painting + new Vector3(0, 1.23f, 0), new(2.1f));
        _surfaces.Add(panel, left);
        _surfaces.Add(sphere, globe);

        _stampTarget = Own(new RenderTexture(Device, PaintSize, PaintSize, name: "GPU brush target"));
        _stamp = Own(new AdditiveBrushStamp(Device));
        var stamped = Add("GPU stamping", quad, Paint(Vector4.One, roughness: 0.62f, albedo: _stampTarget),
            Painting + new Vector3(2.6f, 1.32f, 0), new(2.1f));
        stamped.Transform.Rotation = vertical;
        Renderer.BeforeScene += RecordStamps;
    }

    private Material PaintableMaterial(DynamicTexture texture)
    {
        var material = Paint(Vector4.One, roughness: 0.54f, albedo: texture);
        material.AlphaMode = AlphaMode.Mask;
        material.AlphaCutoff = 0.45f;
        return material;
    }

    private static byte[] Grid()
    {
        var pixels = new byte[PaintSize * PaintSize * 4];
        for (var y = 0; y < PaintSize; y++)
        for (var x = 0; x < PaintSize; x++)
        {
            var index = (y * PaintSize + x) * 4;
            var grid = x % 32 < 2 || y % 32 < 2;
            pixels[index] = grid ? (byte)134 : (byte)215;
            pixels[index + 1] = grid ? (byte)165 : (byte)229;
            pixels[index + 2] = grid ? (byte)186 : (byte)238;
            pixels[index + 3] = 255;
        }
        return pixels;
    }

    private static void SeedPaint(DynamicTexture panel, DynamicTexture sphere)
    {
        var teal = new PaintBrush(14, 0.58f, 1, new(0.04f, 0.56f, 0.61f, 1));
        var coral = new PaintBrush(17, 0.64f, 1, new(0.96f, 0.29f, 0.12f, 1));
        var from = new Vector2(0.12f, 0.60f);
        panel.PaintAt(from, teal);
        for (var i = 1; i <= 36; i++)
        {
            var next = new Vector2(0.12f + i * 0.021f, 0.60f + 0.16f * MathF.Sin(i * 0.20f));
            panel.PaintStroke(from, next, teal);
            from = next;
        }
        panel.PaintAt(new(0.30f, 0.28f), coral);
        panel.PaintAt(new(0.66f, 0.29f), coral);
        sphere.PaintStroke(new(0, 0.64f), new(1, 0.64f), teal);
        sphere.PaintStroke(new(0, 0.36f), new(1, 0.36f), coral);
    }

    private void RecordStamps(CommandBuffer command)
    {
        if (!_stampPending) return;
        _stampPending = false;
        _stampTarget.BeginRendering(command, new(0.045f, 0.075f, 0.12f, 1));
        var colors = new Vector4[] { new(0.9f, 0.18f, 0.12f, 1), new(0.10f, 0.55f, 0.95f, 1), new(0.12f, 0.82f, 0.43f, 1) };
        for (var i = 0; i < colors.Length; i++)
        {
            var angle = -MathF.PI / 2 + i * MathF.Tau / 3;
            var center = new Vector2(0.5f) + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 0.16f;
            _stamp.Draw(command, _stampTarget, center, new PaintBrush(65, 0.23f, 0.92f, colors[i], PaintBlendMode.Additive));
        }
        _stampTarget.EndRendering(command);
    }

    private void AddTextStation()
    {
        var board = Paint(new(0.035f, 0.095f, 0.13f, 1), roughness: 0.85f);
        Add("Sign", Shared.Cube, board, Painting + new Vector3(0, 3.55f, -0.9f), new(4.7f, 1.05f, 0.2f));
        Scene.WorldTexts.Add(new WorldText(Anchor("Sign lettering", Painting + new Vector3(0, 3.79f, -0.79f)), Font.Value, "3D TEXT GALLERY")
        {
            Orientation = WorldTextOrientation.Plane,
            Alignment = TextAlign.Center,
            Size = 0.5f,
            Color = new(0.83f, 0.96f, 1, 1),
        });

        Exhibit("Billboard", Shared.Sphere, Exhibits + new Vector3(-1.8f, 0.52f, 0), new(0.15f, 0.64f, 0.74f, 1), 0);
        Exhibit("32 px", Shared.Cube, Exhibits + new Vector3(0, 0.55f, 0.6f), new(1, 0.32f, 0.08f, 1), 32);
        Exhibit("32 px", Shared.Sphere, Exhibits + new Vector3(1.8f, 0.52f, -0.2f), new(0.72f, 0.28f, 0.65f, 1), 32);
    }

    private Node Anchor(string name, Vector3 position)
    {
        var node = Scene.Root.Add(new Node(name));
        node.Transform.Position = position;
        return node;
    }

    private void Exhibit(string text, Mesh mesh, Vector3 position, Vector4 color, float pixels)
    {
        Add(text, mesh, Paint(color, 0.15f, 0.35f), position);
        var label = new WorldText(Anchor(text + " label", position + Vector3.UnitY * 0.88f), Font.Value, text)
        {
            Alignment = TextAlign.Center,
            Size = 0.44f,
            ScreenSize = pixels,
            Color = new(1, 0.95f, 0.78f, 1),
            OutlineWidth = 0.07f,
            ShadowColor = new(0.06f, 0.13f, 0.26f, 0.85f),
            ShadowOffset = new(0.06f, 0.08f),
        };
        _styled.Add(label);
        Scene.WorldTexts.Add(label);
    }

    private void AddCamerasStation()
    {
        var teal = Paint(new(0.07f, 0.58f, 0.66f, 1), 0.45f, 0.28f);
        var orange = Paint(new(0.96f, 0.36f, 0.09f, 1), 0.2f, 0.33f);
        var dark = Paint(new(0.033f, 0.049f, 0.069f, 1), 0.5f, 0.55f);
        var model = Cameras + new Vector3(0.6f, 0, 3.6f);
        Add("Pedestal", Shared.Cube, dark, model + new Vector3(0, 0.23f, 0), new(1.7f, 0.46f, 1.7f));
        _rotor = Add("Inspection model", Shared.Cube, teal, model + new Vector3(0, 1.12f, 0), new(0.91f));
        Add("Reference", Shared.Sphere, orange, model + new Vector3(-1.65f, 0.51f, -0.15f));

        _feed = Own(Renderer.CreateViewTexture(384, 240, "Inspection camera"));
        _offscreen = new View(Aim(model + new Vector3(2.2f, 2.25f, 2.6f), model + new Vector3(-0.35f, 0.95f, 0)))
        {
            Target = _feed,
            LayerMask = 1,
            Order = -1,
        };
        var monitor = Add("Monitor panel", Shared.Cube, Own(Renderer.CreateViewMaterial(_feed)),
            Cameras + new Vector3(0, 1.52f, -1.0f), new(2.4f, 1.5f, 0.06f));
        monitor.LayerMask = 2;
        Add("Monitor bezel", Shared.Cube, dark, Cameras + new Vector3(0, 1.52f, -1.1f), new(2.57f, 1.67f, 0.12f)).LayerMask = 2;
        Add("Monitor stand", Shared.Cube, dark, Cameras + new Vector3(0, 0.39f, -1.08f), new(0.32f, 0.78f, 0.44f)).LayerMask = 2;

        _views = [new View(Scene.MainCamera),
            new View(Aim(Cameras + new Vector3(-5, 3.2f, 5), Cameras + new Vector3(0, 0.9f, 1))),
            new View(Aim(new(-12, 4.5f, 6), new(-5, 1, 0))),
            new View(Aim(new(0, 14, 4), new(0, 0, 0.6f)))];
        SetLayout(0);
    }

    private static Camera Aim(Vector3 position, Vector3 target)
    {
        var camera = new Camera { Position = position };
        camera.LookAt(target);
        return camera;
    }

    /// <summary>Shows <c>Layouts[index]</c> views side by side or in a grid, after the inspection camera's offscreen view.</summary>
    private void SetLayout(int index)
    {
        _layout = index;
        var count = Layouts[index];
        Scene.Views.Clear();
        Scene.Views.Add(_offscreen);
        for (var i = 0; i < count; i++)
        {
            var viewport = count switch
            {
                2 => new ViewportRect(i * 0.5f, 0, 0.5f, 1),
                4 => new ViewportRect((i % 2) * 0.5f, (i / 2) * 0.5f, 0.5f, 0.5f),
                _ => ViewportRect.Full,
            };
            _views[i].Viewport = viewport;
            _views[i].Camera.Viewport = viewport;
            Scene.Views.Add(_views[i]);
        }
    }

    private void AddAudioStation()
    {
        Scene.Emitters.Add(new ParticleEmitter(maxParticles: 2000, seed: 1)
        {
            Position = SparkFountain,
            Rate = 220,
            LifetimeMin = 0.8f,
            LifetimeMax = 1.5f,
            Direction = Vector3.UnitY,
            ConeAngle = 0.4f,
            SpeedMin = 3f,
            SpeedMax = 5.5f,
            Gravity = new Vector3(0, -9.8f, 0),
            StartSize = 0.14f,
            EndSize = 0.03f,
            StartColor = new Vector4(14f, 5f, 1f, 1f),
            EndColor = new Vector4(2f, 0.2f, 0f, 0f),
            Blend = ParticleBlend.Additive,
        });

        var audio = App.Audio;
        var beepSound = Own(new SoundBuffer(audio, ToneSynth.Beep(880f, 0.25f)));
        _beep = Own(new AudioSource(audio, beepSound) { Gain = 0.4f });

        // Positional sounds need mono buffers. Quiet, and it fades out within a few metres of the sparks.
        var emberSound = Own(new SoundBuffer(audio, ToneSynth.EmberLoop()));
        var ember = Own(new AudioSource(audio, emberSound)
        {
            Loop = true,
            Gain = 0.25f,
            Position = SparkFountain,
            ReferenceDistance = 1.5f,
            MaxDistance = 25f,
        });
        ember.Play();
        Log.Info($"Audio: ember loop playing={ember.IsPlaying}");
    }

    private void AddInputStation()
    {
        var floor = Add("Input station", Shared.Cube, Paint(new(0.05f, 0.09f, 0.13f, 1), roughness: 0.7f), Actions + new Vector3(0, 0.03f, 0), new(2.8f, 0.06f, 2.8f));
        var cube = Scene.Root.Add(new Node("Input cube place")).Add(new Node("Input cube", Shared.Cube, Paint(new(0.98f, 0.72f, 0.12f, 1), 0.1f, 0.4f)));
        cube.Parent!.Transform.Position = floor.Transform.Position with { Y = 0 };
        cube.Transform.Position = new(0, 0.36f, 0);
        cube.Transform.Scale = new(0.6f);
    }

    private void AddWindowStation()
    {
        var station = Scene.Root.Add(new Node("Window station"));
        station.Transform.Position = MonitorModel;
        var dark = Paint(new(0.05f, 0.09f, 0.13f, 1), roughness: 0.5f);
        var picture = Paint(new(0.1f, 0.55f, 0.95f, 1), roughness: 0.4f);
        picture.EmissiveColor = new(0.05f, 0.3f, 0.6f);
        Part("Window stand", new(0, 0.03f, 0), new(0.8f, 0.06f, 0.5f), dark);
        Part("Window neck", new(0, 0.2f, 0), new(0.12f, 0.34f, 0.1f), dark);
        Part("Window bezel", new(0, 0.82f, 0), new(1.7f, 1, 0.08f), dark);
        Part("Window picture", new(0, 0.82f, 0.05f), new(1, 0.6f, 0.02f), picture);

        void Part(string name, Vector3 position, Vector3 scale, Material material)
        {
            var node = station.Add(new Node(name, Shared.Cube, material));
            node.Transform.Position = position;
            node.Transform.Scale = scale;
        }
    }

    private void AddMenuStation()
    {
        var station = Scene.Root.Add(new Node("Menu station"));
        station.Transform.Position = SettingsConsole;
        var dark = Paint(new(0.05f, 0.09f, 0.13f, 1), roughness: 0.5f);
        Part("Menu console", new(0, 0.25f, 0), new(1.5f, 0.5f, 0.7f), dark);
        Part("Menu lamp", new(0.55f, 0.56f, 0.1f), new(0.2f, 0.12f, 0.2f), Paint(new(0.02f, 0.02f, 0.02f, 1)));
        Column(AudioMixer.MusicBus, -0.55f, new(0.95f, 0.3f, 0.35f, 1));
        Column(AudioMixer.SfxBus, -0.25f, new(0.98f, 0.72f, 0.12f, 1));
        Column(AudioMixer.VoiceBus, 0.05f, new(0.2f, 0.75f, 0.45f, 1));

        void Column(string bus, float x, Vector4 color) => Part($"Menu {bus}", new(x, 0.5f, 0.1f), new(0.2f, 0.1f, 0.2f), Paint(color, roughness: 0.4f));

        void Part(string name, Vector3 position, Vector3 scale, Material material)
        {
            var node = station.Add(new Node(name, Shared.Cube, material));
            node.Transform.Position = position;
            node.Transform.Scale = scale;
        }
    }

    private void AddBridgeStation(Material trim)
    {
        var station = Scene.Root.Add(new Node("Bridge station"));
        station.Transform.Position = Bridge;
        var wood = Paint(new(0.34f, 0.2f, 0.1f, 1), roughness: 0.85f);
        var coat = Paint(new(0.16f, 0.24f, 0.42f, 1), roughness: 0.8f);
        var skin = Paint(new(0.78f, 0.55f, 0.42f, 1), roughness: 0.7f);
        var water = Paint(new(0.03f, 0.12f, 0.2f, 1), roughness: 0.12f);
        var stripes = Paint(new(0.85f, 0.2f, 0.12f, 1), roughness: 0.5f);
        var capsule = Own(Mesh.Create(Device, MeshData.Capsule(radius: 0.28f, height: 1.3f)));
        Part(station, "River", Shared.Cube, water, new(0, 0.02f, -4.4f), new(12, 0.04f, 3));
        for (var plank = 0; plank < 9; plank++) Part(station, "Plank", Shared.Cube, wood, new(1.3f, 0.14f, -2.3f - plank * 0.5f), new(2, 0.1f, 0.44f));
        Part(station, "Rail left", Shared.Cube, wood, new(0.35f, 0.9f, -4.3f), new(0.08f, 0.08f, 4.4f));
        Part(station, "Rail right", Shared.Cube, wood, new(2.25f, 0.9f, -4.3f), new(0.08f, 0.08f, 4.4f));
        for (var post = 0; post < 6; post++) Part(station, "Rail post", Shared.Cube, wood, new(post % 2 == 0 ? 0.35f : 2.25f, 0.5f, -2.2f - post / 2 * 2.1f), new(0.1f, 0.85f, 0.1f));

        var guard = Part(station, "Night guard", capsule, coat, new(-0.6f, 0.65f, -0.8f), Vector3.One);
        Part(guard, "Guard head", Shared.Sphere, skin, new(0, 0.86f, 0), new(0.4f));
        Part(guard, "Guard hat", Shared.Cube, trim, new(0, 1.07f, 0), new(0.36f, 0.16f, 0.36f));
        Part(guard, "Guard brim", Shared.Cube, trim, new(0, 0.99f, 0.08f), new(0.44f, 0.03f, 0.5f));
        Part(guard, "Guard nose", Shared.Sphere, skin, new(0, 0.84f, 0.21f), new(0.09f));
        guard.Components = guard.Components! with { Dialogue = new()
        {
            Asset = "Story/guard.dialogue", Trigger = DialogueTrigger.Interact, Distance = 6, Prompt = "Talk to the guard", CharactersPerSecond = 60,
        } };

        Part(station, "Gate post", Shared.Cube, trim, new(0.1f, 0.6f, -1.7f), new(0.16f, 1.2f, 0.16f));
        var bar = station.Add(new Node("Gate bar"));
        bar.Transform.Position = new(0.1f, 1.05f, -1.58f);
        Part(bar, "Gate beam", Shared.Cube, stripes, new(1.25f, 0, 0), new(2.5f, 0.1f, 0.08f));

        // The game never shows these by itself: only the lines and the steps that name them do.
        Shot("Talk wide", new(-2.6f, 1.7f, 2.6f), new(0.2f, 1, -1.2f), 0.8f);
        Shot("Guard close-up", new(-0.1f, 1.62f, 0.75f), new(-0.55f, 1.42f, -0.8f), 0.7f);
        Shot("Gate view", new(2.6f, 1.6f, 1.5f), new(0.7f, 0.95f, -1.9f), 0.9f);
        var film = Shot("Film camera", new(-3.4f, 0.7f, -1.4f), new(1.3f, 0.7f, -3), 0.8f);
        var end = station.Add(new Node("Film end"));
        (end.Transform.Position, end.Transform.Rotation) = Look(new(3.6f, 2.4f, 1.2f), new(0.9f, 0.6f, -2.4f));
        var play = station.Add(new Node("Bridge film"));
        play.Components = new() { Cutscene = new() { Steps =
        [
            new() { Action = CutsceneAction.Fade, Cover = 1, Seconds = 0 },
            new() { Action = CutsceneAction.Shot, TargetNode = film.Id.ToString(), Seconds = 0 },
            new() { Action = CutsceneAction.Call, TargetNode = station.Id.ToString(), Event = "close_gate" },
            new() { Action = CutsceneAction.Fade, Cover = 0, Seconds = 0.6f, WaitForEnd = false },
            new() { Action = CutsceneAction.Move, TargetNode = film.Id.ToString(), ToNode = end.Id.ToString(), Seconds = 3, WaitForEnd = false },
            new() { Action = CutsceneAction.Line, Speaker = "Night guard", Color = new(1, 0.78f, 0.34f), Text = "Every night the same bridge.", Key = "bridge.film.1", Seconds = 1.6f },
            new() { Action = CutsceneAction.Call, TargetNode = station.Id.ToString(), Event = "open_gate" },
            new() { Action = CutsceneAction.Line, Speaker = "Night guard", Color = new(1, 0.78f, 0.34f), Text = "Go on, then. It is open.", Key = "bridge.film.2", Seconds = 1.6f },
            new() { Action = CutsceneAction.Fade, Cover = 1, Seconds = 0.5f },
            new() { Action = CutsceneAction.Shot, Seconds = 0 },
            new() { Action = CutsceneAction.Fade, Cover = 0, Seconds = 0.5f },
        ] } };
        var lamp = station.Add(AddPointLight(default, new(9, 6.5f, 3.6f), 9, "Bridge lamp"));
        lamp.Transform.Position = new(-1.4f, 3, 1.2f);

        Node Shot(string name, Vector3 position, Vector3 target, float fieldOfView)
        {
            var (at, rotation) = Look(position, target);
            var camera = station.Add(new Node(name) { Components = new() { VirtualCamera = new() { Enabled = false, FieldOfView = fieldOfView } } });
            (camera.Transform.Position, camera.Transform.Rotation) = (at, rotation);
            return camera;
        }

        static (Vector3, Quaternion) Look(Vector3 position, Vector3 target)
        {
            var to = Vector3.Normalize(target - position);
            return (position, Quaternion.CreateFromYawPitchRoll(MathF.Atan2(-to.X, -to.Z), MathF.Asin(to.Y), 0));
        }

        Node Part(Node parent, string name, Mesh mesh, Material material, Vector3 position, Vector3 scale)
        {
            var node = parent.Add(new Node(name, mesh, material));
            (node.Transform.Position, node.Transform.Scale) = (position, scale);
            return node;
        }
    }

    private void AddTerminalStation(Material trim)
    {
        var station = Scene.Root.Add(new Node("Terminal station"));
        station.Transform.Position = Terminal;
        station.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2);
        var plaster = Paint(new(0.32f, 0.36f, 0.4f, 1), roughness: 0.9f);
        var glow = Paint(new(0.02f, 0.02f, 0.02f, 1));
        glow.EmissiveColor = new(0.25f, 0.7f, 0.9f);
        Part("Terminal wall", new(0, 1.4f, -0.1f), new(4.6f, 2.8f, 0.16f), plaster);
        Part("Terminal doorway", new(-0.95f, 1.05f, -0.01f), new(1, 2.1f, 0.04f), glow);
        Part("Terminal door", new(-0.95f, 1.05f, 0.05f), new(1.04f, 2.1f, 0.06f), trim);
        Part("Keypad housing", new(0, 1.35f, 0.02f), new(0.4f, 0.52f, 0.08f), trim);
        Part("Terminal desk", new(1.4f, 0.45f, 0.35f), new(1.5f, 0.9f, 0.7f), plaster);
        Part("Monitor stand", new(1.4f, 1, 0.16f), new(0.3f, 0.24f, 0.16f), trim);
        var cube = Part("Label cube", new(1.4f, 2.15f, 0.3f), new(0.36f), plaster);
        cube.Components = cube.Components! with { WorldCanvas = new()
        {
            Surface = WorldCanvasSurface.Mesh, PixelWidth = 256, PixelHeight = 256, Scale = 4, Shading = WorldCanvasShading.Lit,
            Background = new(0.12f, 0.3f, 0.55f, 1), Interactive = false,
        } };
        Canvas("Keypad", new(0, 1.35f, 0.063f), new() { Width = 0.36f, Height = 0.48f, PixelWidth = 480, PixelHeight = 640, Scale = 2 });
        Canvas("Terminal monitor", new(1.4f, 1.42f, 0.3f), new() { Width = 1.2f, Height = 0.675f, Curvature = 40, PixelWidth = 1280, PixelHeight = 720, Scale = 2, ShowPointer = true });
        Canvas("Door sign", new(-0.95f, 2.4f, 0.2f), new() { Height = 0.3f, Width = 1, PixelWidth = 400, PixelHeight = 120, Scale = 2,
            Background = new(0.1f, 0.5f, 0.9f, 0.3f), Brightness = 1.5f, Interactive = false });
        var lamp = station.Add(AddPointLight(default, Vector3.One, 6, "Terminal lamp"));
        lamp.Transform.Position = new(0.4f, 2.6f, 1.4f);

        void Canvas(string name, Vector3 position, WorldCanvasSettings settings) => station.Add(Scene.CreateWorldCanvas(name, position, settings));

        Node Part(string name, Vector3 position, Vector3 scale, Material material)
        {
            var node = station.Add(new Node(name, Shared.Cube, material));
            node.Transform.Position = position;
            node.Transform.Scale = scale;
            return node;
        }
    }

    private void AddLanguageStation(Material trim)
    {
        var station = Scene.Root.Add(new Node("Language station"));
        station.Transform.Position = Languages;
        station.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        Board(new(0, 1.55f, -0.06f), new(2.5f, 1.6f, 0.1f));
        Board(new(0, 0.38f, -0.06f), new(0.16f, 0.76f, 0.1f));
        Part(station, "Language sign", new(0, 2.72f, 0), new() { WorldText = new()
        {
            TextKey = "station.sign", Alignment = TextAlign.Center, Orientation = WorldTextOrientation.Plane, Size = 0.26f, Color = new(1, 0.95f, 0.78f, 1),
        } });
        var canvas = station.Add(Scene.CreateWorldCanvas("Language board", new(0, 1.55f, 0),
            new() { Width = 2.4f, Height = 1.5f, PixelWidth = 1152, PixelHeight = 720, Scale = 2, Background = new(0.06f, 0.1f, 0.16f, 1) }));
        Ui(canvas, "Language picture", new() { Kind = WidgetKind.Image, ImageKey = "station.picture", Width = 96, Height = 96, Horizontal = Align.Center, Vertical = Align.End, Margin = new(0, 0, 0, 16) });
        var column = Ui(canvas, "Language column", new() { Kind = WidgetKind.Stack, Spacing = 14, Horizontal = Align.Stretch, Vertical = Align.Stretch, Margin = new(24, 20, 24, 20), Background = false });
        Ui(column, "Language title", new() { TextKey = "station.title", LabelStyle = LabelStyle.Title, Margin = default, Horizontal = Align.Stretch });
        Ui(column, "Language intro", new() { Wrap = true, Margin = default, Horizontal = Align.Stretch });
        Ui(column, "Language tickets", new() { Margin = default, Horizontal = Align.Stretch });
        Ui(column, "Language price", new() { Margin = default, Horizontal = Align.Stretch });
        Ui(column, "Language more", new() { Kind = WidgetKind.Button, TextKey = "station.more", Primary = true, Margin = default, Horizontal = Align.Stretch });
        Ui(column, "Language next", new() { Kind = WidgetKind.Button, TextKey = "station.language", Margin = default, Horizontal = Align.Stretch });

        void Board(Vector3 position, Vector3 scale)
        {
            var node = station.Add(new Node("Language stand", Shared.Cube, trim));
            node.Transform.Position = position;
            node.Transform.Scale = scale;
        }

        static Node Ui(Node parent, string name, UiWidgetSettings widget) => Part(parent, name, default, new() { Widget = widget });

        static Node Part(Node parent, string name, Vector3 position, NodeComponents components)
        {
            var node = parent.Add(new Node(name) { Components = components });
            node.Transform.Position = position;
            return node;
        }
    }

    private void ToggleGallery()
    {
        if (_gallery.Parent is null)
        {
            App.Gui.Root.Add(_gallery);
            return;
        }
        App.Gui.ClosePopup();
        while (App.Gui.Modals.Count > 0) App.Gui.CloseModal(App.Gui.Modals[^1]);
        App.Gui.Root.Remove(_gallery);
    }

    public override void KeyDown(Key key)
    {
        switch (key)
        {
            case Key.G: ToggleGallery(); break;
            case Key.B: _beep.Play(); break;
            case Key.V: SetLayout((_layout + 1) % Layouts.Length); break;
            case Key.T:
                _textEffects = !_textEffects;
                foreach (var label in _styled)
                {
                    label.OutlineWidth = _textEffects ? 0.07f : 0;
                    label.ShadowColor = _textEffects ? new(0.06f, 0.13f, 0.26f, 0.85f) : Vector4.Zero;
                }
                break;
            case Key.Number1 or Key.Number2 or Key.Number3 or Key.Number4:
                _mode = (PaintBlendMode)(key - Key.Number1);
                _lastPainted = null;
                break;
            default: _video.HandleKey(key); break;
        }
    }

    public override void Update(float deltaSeconds)
    {
        _runtime.Update(Time);
        _rotor.Transform.Rotation = Quaternion.CreateFromYawPitchRoll((float)Time.Total * 0.7f, 0.22f, 0.13f);
        PaintUnderPointer();
        DrawWorldLabel("Paintable quad", Painting + new Vector3(-2.6f, 2.56f, 0.2f));
        DrawWorldLabel("Paintable sphere", Painting + new Vector3(0, 2.56f, 0.2f));
        DrawWorldLabel("GPU additive stamps", Painting + new Vector3(2.6f, 2.56f, 0.2f));
        DrawWorldLabel("Inspection camera monitor", Cameras + new Vector3(0, 2.6f, -1));
        DrawWorldLabel("3D hum", SparkFountain + new Vector3(0, 0.25f, 0.6f));
        DrawWorldLabel(_input.Status, Actions + new Vector3(0, 1.5f, 0));
        DrawWorldLabel(_window.Status, MonitorModel + new Vector3(0, 1.55f, 0));
        DrawWorldLabel(_menu.Status, SettingsConsole + new Vector3(0, 1.45f, 0));
        DrawHud();
        DrawHint("F  Borderless   X  Exclusive   Y  Window size   U  Next display   C  VSync   O  30 fps cap   I  Settings menu", 1);
        DrawHint($"G  Gallery   P  Play/Pause   J/K  Seek   L  Loop   R  Speed   Left mouse  Paint   1-4  {_mode}   " +
            $"T  Text FX {(_textEffects ? "ON" : "OFF")}   B  Beep   V  Views {Layouts[_layout]}   Arrows  Move   N  Rebind   M  Touch controls   Z  Phone   5  Terminal");
    }

    private void PaintUnderPointer()
    {
        if (!Options.Deterministic && App.Input.Mice.FirstOrDefault()?.IsButtonPressed(MouseButton.Left) == true
            && TryPointerRay(out var ray) && Scene.Raycast(ray, out var hit, precision: RaycastPrecision.Triangles)
            && _surfaces.TryGetValue(hit.Node, out var texture))
        {
            var brush = Brushes[(int)_mode];
            if (_lastPainted == hit.Node && Vector2.DistanceSquared(_lastUv, hit.TexCoord) < 0.09f)
                texture.PaintStroke(_lastUv, hit.TexCoord, brush);
            else
                texture.PaintAt(hit.TexCoord, brush, hit.Triangle);

            _lastPainted = hit.Node;
            _lastUv = hit.TexCoord;
        }
        else
        {
            _lastPainted = null;
        }
    }

    /// <summary>The 2D canvas: a title, a crosshair with a dark outline and the inspection camera's live feed.</summary>
    private void DrawHud()
    {
        var canvas = App.Canvas;
        var size = canvas.Size;
        if (size.X <= 0 || size.Y <= 0) return;

        const string title = "Vultured Sandbox";
        var titleSize = canvas.MeasureText(title, 32);
        var titlePosition = new Vector2(size.X / 2, 16);
        canvas.DrawRect(titlePosition - new Vector2(titleSize.X / 2 + 14, 8), titleSize + new Vector2(28, 16), new Vector4(0f, 0f, 0f, 0.7f));
        canvas.DrawText(title, titlePosition + new Vector2(2, 2), 32, new Vector4(0f, 0f, 0f, 0.65f), TextAlign.Center);
        canvas.DrawText(title, titlePosition, 32, Vector4.One, TextAlign.Center);

        // A crosshair with a dark outline, so it shows against both sky and ground.
        var centre = new Vector2(MathF.Round(size.X / 2), MathF.Round(size.Y / 2));
        foreach (var (extent, colour) in (ReadOnlySpan<(float, Vector4)>)[(2f, new Vector4(0, 0, 0, 0.8f)), (0f, Vector4.One)])
        {
            canvas.DrawRect(centre + new Vector2(-9 - extent, -1 - extent), new Vector2(18 + extent * 2, 2 + extent * 2), colour);
            canvas.DrawRect(centre + new Vector2(-1 - extent, -9 - extent), new Vector2(2 + extent * 2, 18 + extent * 2), colour);
        }

        var feed = new Vector2(size.X - 242, 18);
        canvas.DrawRect(feed - new Vector2(8), new(232, 173), new(0.035f, 0.051f, 0.072f, 0.96f));
        canvas.DrawText("Inspection camera", feed, 16, Vector4.One);
        canvas.DrawImage(_feed, feed + new Vector2(0, 26), new(216, 135));
    }

    protected override void OnUnload()
    {
        Renderer.BeforeScene -= RecordStamps;
        if (_gallery.Parent is not null) ToggleGallery();
        App.Gui.Theme = _previousTheme;
        var player = _video.Player;
        Log.Info($"Video: {player.PresentedFrames} frames, {player.DroppedFrames} dropped, PTS {player.PresentedTimestamp:F3} s, OpenAL clock used: {_video.UsedAudioClock}.");
    }
}

/// <summary>Plays a looping video on its node's material and in a GUI panel with play, seek and progress.</summary>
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
