using System.Numerics;
using Vultured;
using Key = Silk.NET.Input.Key;

internal sealed class ProjectorsScene : DemoScene
{
    private const uint ScreenLayer = 1u << 1;
    private const uint StageLayer = 1u << 2;
    private SceneRuntime _runtime = null!;
    private ProjectorDemoBehaviour _controls = null!;

    public override string Name => "projectors";
    public override string Description => "Cinema con video e ombre nella nebbia, accanto a un gobo rotante.";

    protected override void OnLoad()
    {
        PlaceCamera(new(5.85f, 3.55f, 7.3f), new(-.75f, 2, -2.5f));
        Scene.MainCamera.Far = 35;
        SetSun(-Vector3.UnitY, Vector3.Zero);
        Scene.Lighting = new Lighting(new(.045f, .048f, .074f),
            new(.067f, .073f, .105f), new(.035f, .027f, .035f)) { CloudCoverage = 0 };
        Scene.Rendering.Fog.Enabled = true;
        Scene.Rendering.Fog.Density = .052f;
        Scene.Rendering.Fog.NoiseStrength = .15f;
        Scene.Rendering.Fog.Anisotropy = .1f;
        Scene.Rendering.BloomStrength = .08f;

        var charcoal = Paint(new(.052f, .047f, .062f, 1), roughness: .83f);
        var velvet = Paint(new(.15f, .024f, .037f, 1), roughness: .92f);
        var bronze = Paint(new(.41f, .22f, .1f, 1), metallic: .6f, roughness: .46f);
        var screen = Paint(new(.65f, .66f, .71f, 1), roughness: .96f);
        var wood = Paint(new(.31f, .18f, .11f, 1), roughness: .51f);
        var capsule = Own(Mesh.Create(Device, MeshData.Capsule(radius: .5f, height: 1)));
        AddGround(new(.08f, .066f, .08f, 1), checkered: false).LayerMask |= ScreenLayer | StageLayer;
        Add("Rear wall", Shared.Cube, charcoal, new(0, 3, -5.8f), new(15, 6, .3f));
        Add("Side wall", Shared.Cube, charcoal, new(-7.3f, 3, 0), new(.2f, 6, 12));
        Add("Black ceiling", Shared.Cube, charcoal, new(0, 5.85f, 0), new(15, .16f, 12));
        Add("Screen surround", Shared.Cube, charcoal, new(-3, 2.52f, -5.53f), new(7.7f, 4.5f, .16f));
        Add("Projection screen", Shared.Cube, screen, new(-3, 2.52f, -5.41f), new(7.35f, 4.1f, .05f)).LayerMask |= ScreenLayer;
        Add("Valance", Shared.Cube, velvet, new(-3, 4.94f, -5.3f), new(8.15f, .39f, .4f));
        Add("Stage step", Shared.Cube, bronze, new(3.55f, .1f, -.7f), new(5.2f, .2f, 5.25f)).LayerMask |= StageLayer;
        Add("Stage floor", Shared.Cube, wood, new(3.55f, .24f, -.8f), new(5f, .19f, 5f)).LayerMask |= StageLayer;
        Add("Backdrop", Shared.Cube, velvet, new(3.7f, 2.6f, -5.15f), new(5.3f, 5.2f, .22f));
        for (var i = 0; i < 10; i++)
            Add("Curtain fold", capsule, velvet, new(1.45f + i * .48f, 2.6f, -5.03f), new(.44f, 4.9f, .26f));

        var suit = Paint(new(.13f, .16f, .24f, 1), roughness: .84f);
        var coat = Paint(new(.31f, .105f, .09f, 1), roughness: .79f);
        var mannequin = Paint(new(.33f, .24f, .18f, 1), roughness: .88f);
        Visitor(-3.7f, -.9f, 1, suit);
        Visitor(-2.05f, -2.35f, .92f, coat);
        Add("Stage prop", Shared.Cube, charcoal, new(4.1f, .68f, -.83f), new(.58f, .68f, .67f)).LayerMask |= StageLayer;

        var lamp = Paint(new(.22f, .07f, .018f, 1));
        lamp.EmissiveColor = new(1.9f, .65f, .13f);
        for (var i = 0; i < 5; i++)
            Add("Step marker", Shared.Cube, lamp, new(1.4f + i, .12f, 1.94f), new(.18f, .035f, .032f));
        AddPointLight(new(0, 3.3f, 3.8f), new Vector3(.42f, .55f, 1) * 9, 10);
        AddPointLight(new(4.25f, 2, 1.55f), new Vector3(1, .52f, .28f) * 4, 7);
        AddPointLight(new(-5.4f, 2.5f, -.3f), new Vector3(.41f, .32f, 1) * 2.5f, 5);

        var console = Add("Cinema projector housing", Shared.Cube, charcoal, new(-3.03f, 2.62f, 2.63f), new(.77f, .36f, .72f));
        Add("Mount", Shared.Cube, bronze, new(-3.03f, 4.08f, 2.63f), new(.07f, 2.6f, .07f));
        Add("Lens", Shared.Sphere, lamp, new(-3.03f, 2.62f, 2.26f), new(.23f, .23f, .08f));
        var still = Own(CreateSlide());
        var gobo = Own(CreateGobo());
        _runtime = Own(new SceneRuntime(App, Scene, assets: new SceneRuntimeResources
        {
            AssetPath = name => Path.Combine(AppContext.BaseDirectory, "Assets", name)
        }));
        _controls = _runtime.App.AddBehaviour<ProjectorDemoBehaviour>(console);
        _controls.Configure(still, gobo, Options.Deterministic, Options.NoProjectors);

        void Visitor(float x, float z, float size, Material clothes)
        {
            Add("Visitor head", Shared.Sphere, mannequin, new(x, 1.72f * size, z), new Vector3(.29f, .31f, .29f) * size).LayerMask |= ScreenLayer;
            Add("Visitor torso", capsule, clothes, new(x, 1.14f * size, z), new Vector3(.51f, .8f, .35f) * size).LayerMask |= ScreenLayer;
            foreach (var side in new[] { -1, 1 })
            {
                Add("Visitor arm", capsule, clothes, new(x + side * .24f * size, 1.12f * size, z), new Vector3(.17f, .64f, .2f) * size)
                    .Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, side * .19f);
                Add("Visitor leg", capsule, clothes, new(x + side * .13f * size, .4f * size, z), new Vector3(.21f, .86f, .25f) * size);
            }
        }
    }

    public override void Update(float deltaSeconds)
    {
        _runtime.Update(Time);
        DrawHint("I  Image / Video     P  Play / Pause     J / K  Seek     S  Shadows     B  Beam     F  Optics");
    }

    public override void KeyDown(Key key) => _controls.HandleKey(key);

    protected override void OnUnload()
    {
        if (_controls.Video is { } video)
            Log.Info($"Projector video: {video.PresentedFrames} frames, PTS {video.PresentedTimestamp:F3} s.");
    }

    private Texture CreateSlide() => CreateImage(512, 288, "Cinema still", (x, y) =>
    {
        var p = new Vector2(x, y);
        var horizon = .6f + .024f * MathF.Sin(x * 13);
        var sky = Vector3.Lerp(new(.035f, .095f, .28f), new(.87f, .24f, .16f), Math.Clamp(y / .72f, 0, 1));
        var disc = new Vector2((p.X - .7f) * 16 / 9, p.Y - .47f).Length();
        if (disc < .159f) sky = new Vector3(1, .74f, .35f) * (y > .47f && MathF.Sin(y * 245) < -.45f ? .5f : 1);
        var ridge = .71f - .12f * MathF.Abs(MathF.Sin(14 * x)) - .05f * MathF.Sin(29 * x);
        if (y > ridge) sky = new Vector3(.13f, .11f, .27f) * (1.2f - .4f * y);
        if (y > horizon + .13f) sky = Vector3.Lerp(new(.39f, .16f, .26f), new(.023f, .06f, .19f), (y - .72f) * 3);
        return sky + new Vector3(.2f, .09f, .07f) * MathF.Exp(-60 * MathF.Abs(y - horizon - .13f));
    });

    private Texture CreateGobo() => CreateImage(256, 256, "Stage gobo", (x, y) =>
    {
        var p = 2 * new Vector2(x - .5f, y - .5f);
        var radius = p.Length();
        var angle = MathF.Atan2(p.Y, p.X);
        var flower = .42f + .21f * MathF.Cos(7 * angle);
        var ring = MathF.Abs(radius - .8f) < .022f || MathF.Abs(radius - flower) < .045f;
        return ring || radius < .095f ? new(1, .58f, .14f) : new(.015f, .02f, .047f);
    });

    private Texture CreateImage(int width, int height, string name, Func<float, float, Vector3> color)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var rgb = Vector3.Clamp(color((x + .5f) / width, (y + .5f) / height), Vector3.Zero, Vector3.One);
            var offset = (y * width + x) * 4;
            pixels[offset] = (byte)(255 * rgb.X);
            pixels[offset + 1] = (byte)(255 * rgb.Y);
            pixels[offset + 2] = (byte)(255 * rgb.Z);
            pixels[offset + 3] = 255;
        }
        return new Texture(Device, width, height, pixels, srgb: true, name);
    }

    internal sealed class ProjectorDemoBehaviour : Behaviour
    {
        private Node _cinema = null!;
        private Node _stage = null!;
        private bool _wide;
        public VideoPlayer? Video { get; private set; }

        public void Configure(Texture still, Texture gobo, bool deterministic, bool disabled)
        {
            _cinema = Scene.CreateProjector("Cinema projector", new ProjectorSettings
            {
                Enabled = !disabled, FieldOfView = 28, Intensity = 630, Far = 15, ReceiveMask = ScreenLayer, VolumetricBeam = true,
            });
            _cinema.Transform.Position = new(-3, 2.62f, 2.18f);
            App.GetProjector(_cinema)!.Image = still;
            _stage = Scene.CreateProjector("Stage gobo", new ProjectorSettings
            {
                Enabled = !disabled, Projection = ProjectionMode.Orthographic, OrthographicSize = 1.95f,
                Far = 9, Intensity = 6, Color = new(1, .76f, .57f), ReceiveMask = StageLayer,
            });
            _stage.Transform.Position = new(3.55f, 4.99f, -.8f);
            App.GetProjector(_stage)!.Image = gobo;
            if (!deterministic && !disabled) ToggleVideo();
        }

        public override void Update(Time time) =>
            _stage.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(.28f * (float)time.Total, -MathF.PI / 2, 0);

        public void HandleKey(Key key)
        {
            var cinema = _cinema.Projector!;
            var stage = _stage.Projector!;
            switch (key)
            {
                case Key.I: ToggleVideo(); break;
                case Key.P when Video is { } video:
                    if (video.IsPlaying) video.Pause(); else video.Play();
                    break;
                case Key.J when Video is { } video: video.Seek(video.Position - 1); break;
                case Key.K when Video is { } video: video.Seek(video.Position + 1); break;
                case Key.S:
                    _cinema.Projector = cinema with { CastShadows = !cinema.CastShadows };
                    _stage.Projector = stage with { CastShadows = !stage.CastShadows };
                    break;
                case Key.B:
                    _cinema.Projector = cinema with { VolumetricBeam = !cinema.VolumetricBeam };
                    Scene.Rendering.Fog.ResetHistory();
                    break;
                case Key.F:
                    _wide = !_wide;
                    _cinema.Projector = cinema with { FieldOfView = _wide ? 30 : 28, Intensity = _wide ? 520 : 630 };
                    Log.Info($"Projector demo: Behaviour set FoV {_cinema.Projector.FieldOfView} and intensity {_cinema.Projector.Intensity}.");
                    break;
            }
        }

        private void ToggleVideo()
        {
            var projector = App.GetProjector(_cinema)!;
            if (projector.Video is not null)
            {
                projector.Video = null;
                Video!.Pause();
            }
            else
            {
                Video ??= App.Videos.Open(App.AssetPath("video-signal.avi"));
                Video.Loop = true;
                Video.Volume = 0;
                projector.Video = Video;
                Video.Play();
            }
            Scene.Rendering.Fog.ResetHistory();
        }

        public override void Stop()
        {
            _cinema.Projector = null;
            _stage.Projector = null;
            if (Video is { } video) App.Videos.Remove(video);
        }
    }
}
