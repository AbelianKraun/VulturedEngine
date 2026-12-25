using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Vultured;
using Vultured.Animation;
using Vultured.Splines;
using Vultured.Ui;
using Silk.NET.Input;

namespace Scripts;

public sealed class WebExample : Behaviour
{
    private bool _soundWasDown;
    private bool _lightWasDown;
    private bool _fogWasDown;
    private bool _gradeWasDown;
    private bool _weatherWasDown;
    private bool _puddleWasDown;
    private bool _cloudsWasDown;
    private bool _occlusionWasDown;
    private bool _textWasDown;
    private bool _additiveWasDown;
    private bool _replaceWasDown;
    private bool _emitterWasDown;
    private bool _materialWasDown;
    private bool _borrowWasDown;
    private bool _shadingWasDown;
    private bool _graphWasDown;
    private int _shadingStep;
    private bool _cookieWasDown;
    private int _cookieStep;
    private bool _frostWasDown;
    private bool _spritesWereDown;
    private Node? _sprites;
    private bool _tilesWereDown;
    private Node? _tiles;
    private bool _cratesWereDown;
    private Node? _crates;
    private bool _cablesWereDown;
    private Node? _cables;
    private bool _ballThrown;
    private bool _qualityWasDown;
    private bool _lights2DWereDown;
    private Node? _lights2D;
    private bool _tailWasDown;
    private bool _shotWasDown;
    private bool _glassWasDown;
    private Node? _glass;
    private Mesh? _pane;
    private Node? _tail;
    private Texture? _spriteSheet;
    private int _frostStep;
    private bool _guiWasDown;
    private int _guiClicks;
    private Image? _guiImage;
    private bool _crouchWasDown;
    private int _crouchStep;
    private string _crouchNote = "";
    private bool _waveWasDown;
    private bool _exportWasDown;
    private int _waveStep;
    private string _waveNote = "";
    private bool _videoWasDown;
    private int _videoStep;
    private VideoPlayer? _sphereVideo;
    private bool _meshWasDown;
    private int _meshStep;
    private Mesh? _ribbon;
    private Mesh? _tower;
    private Vertex[] _ribbonVertices = [];
    private DynamicTexture? _window;
    private Texture? _checker;
    private CubeTexture? _rays;
    private Node? _cookieSpot;
    private ParticleEmitter? _fountain;
    private TrailEmitter? _streak;
    private bool _streakWasDown;
    private bool _decalWasDown;
    private int _decalStep;
    private DecalSettings? _paintLook;
    private Texture? _checkerNormal;
    private Texture? _spark;
    private DynamicTexture? _pulse;
    private NodeComponents? _sphereLook;
    private bool _securityWasDown;
    private int _securityStep;
    private ViewTexture? _securityOutput;
    private View? _securityView;
    private Node? _pixelBay;
    private Texture? _pixelSprite;
    private Texture? _pixelChecker;
    private Texture? _pixelStripes;
    private (Vector3 Position, Vector3 Target, float Exposure, float Bloom, bool Fxaa) _beforePixels;
#if VULTURED_BROWSER
    private bool _mouseWasDown;
#endif
    private Task? _sceneChange;

    public override void Start()
    {
        _replaceWasDown = Input.Keyboards[0].IsKeyPressed(Key.R);
        // The same call loads a project image on desktop and in the browser; the export ships it because it is named here.
        _spark = App.LoadTexture("spark.png");
        // The lamp's cube cookie: twelve soft rays around the vertical, built once here rather than on the key press.
        _rays = CubeTexture.Generate(32, direction =>
        {
            var ray = 0.5f + 0.5f * System.MathF.Sin(System.MathF.Atan2(direction.X, direction.Z) * 6);
            return new Vector3(1, 0.8f, 0.5f) * (0.03f + ray * ray * ray);
        });
    }

    public override void Stop()
    {
        _spark?.Dispose();
        _pane?.Dispose();
        _pulse?.Dispose();
        _window?.Dispose();
        _checker?.Dispose();
        _pixelSprite?.Dispose();
        _pixelChecker?.Dispose();
        _pixelStripes?.Dispose();
    }

    public override void Update(Vultured.Time time)
    {
        var keyboard = Input.Keyboards[0];
        var mouse = Input.Mice[0];
        var mouseDown = mouse.IsButtonPressed(MouseButton.Left);
        var speed = mouseDown ? 2.4f : 0.75f;
#if VULTURED_BROWSER
        // A click on the GUI is the GUI's: App.Gui.WantsPointer says the pointer is over a widget.
        if (mouseDown && !_mouseWasDown && !App.Gui.WantsPointer)
        {
            var ray = Scene.MainCamera.ScreenPointToRay(mouse.Position, App.ViewportSize);
            if (App.Physics.Raycast(ray) is { } hit && hit.Node.Components?.Surface is { } surface)
                hit.Node.Components = hit.Node.Components with
                {
                    Surface = surface with
                    {
                        EmissiveColor = surface.EmissiveColor == Vector3.Zero ? new(0.35f, 0.12f, 0.02f) : Vector3.Zero,
                    },
                };
        }
        _mouseWasDown = mouseDown;
#endif
        Node.Transform.Rotation *= Quaternion.CreateFromAxisAngle(Vector3.UnitY, speed * time.Delta);

        var soundDown = App.InputBindings.IsDown("Beep");
        if (soundDown && !_soundWasDown) App.PlaySoundEffect("beep.wav", 0.35f);
        _soundWasDown = soundDown;

        var lightDown = keyboard.IsKeyPressed(Key.L);
        if (lightDown && !_lightWasDown)
        {
            // The lamp is a node with a Point light component: hiding the node switches the light off.
            if (Scene.Root.Find("Point light 1") is { } lamp) lamp.Visible = !lamp.Visible;
        }
        _lightWasDown = lightDown;

        // Volumetric fog is a scene setting: turning it on here thickens the air around the lamps on desktop and on the web.
        var fogDown = keyboard.IsKeyPressed(Key.F);
        if (fogDown && !_fogWasDown) Scene.Rendering.Fog.Enabled = !Scene.Rendering.Fog.Enabled;
        _fogWasDown = fogDown;

        // Grading is a scene setting too: G swaps the neutral picture for a cool, faded one with darker corners.
        var gradeDown = keyboard.IsKeyPressed(Key.G);
        if (gradeDown && !_gradeWasDown)
        {
            var post = Scene.Rendering.PostProcessing;
            var graded = post.Saturation < 1;
            post.Saturation = graded ? 1 : 0.3f;
            post.Temperature = graded ? 0 : -0.4f;
            post.Vignette = graded ? 0 : 0.5f;
        }
        _gradeWasDown = gradeDown;

        // Weather is a scene setting: T brings rain in over three seconds, wetting and darkening what the sky reaches,
        // and clears it again.
        var weatherDown = keyboard.IsKeyPressed(Key.T);
        if (weatherDown && !_weatherWasDown)
        {
            var weather = Scene.Weather ??= new WeatherSystem();
            weather.SetPreset(weather.Preset == WeatherPreset.Rain ? WeatherPreset.Clear : WeatherPreset.Rain);
        }
        _weatherWasDown = weatherDown;

        // Water is a node component: P lays a puddle on the ground in front of the camera, which mirrors the scene and
        // rings with the rain; pressing P again splashes it through App.
        var puddleDown = keyboard.IsKeyPressed(Key.P);
        if (puddleDown && !_puddleWasDown)
        {
            if (Scene.Root.Find("Puddle") is { } puddle) App.SplashWater(puddle.WorldMatrix.Translation, 0.4f, 3);
            else
            {
                // Still water mirrors the scene through the scene's screen-space reflections.
                Scene.Rendering.ScreenSpace.Reflections = true;
                puddle = Scene.Root.Add(new Node("Puddle"));
                puddle.Transform.Position = new Vector3(0, 0.01f, 2.5f);
                puddle.Components = new NodeComponents
                {
                    Water = new WaterSettings
                    {
                        Size = new Vector2(3, 2), Waves = WaterWaves.Still, DeepColor = new(0.01f, 0.011f, 0.012f),
                        Absorption = new(26, 28, 30), ShoreBlend = 0.008f, WetShore = 0.02f, ScreenReflections = true,
                        Roughness = 0.035f,
                    },
                    // A Ripple component drops a ring on the water under it every second.
                    Ripple = new RippleSettings { Interval = 1, Radius = 0.3f, Strength = 1.5f },
                };
            }
        }
        _puddleWasDown = puddleDown;

        // Screen-space ambient occlusion is a scene setting: O darkens creases and contacts, with a 0.8 m radius.
        var occlusionDown = keyboard.IsKeyPressed(Key.O);
        if (occlusionDown && !_occlusionWasDown)
        {
            var screenSpace = Scene.Rendering.ScreenSpace;
            screenSpace.AmbientOcclusion = !screenSpace.AmbientOcclusion;
            screenSpace.OcclusionRadius = 0.8f;
        }
        _occlusionWasDown = occlusionDown;

        // The sign is a World Text component: N rewrites it and lets the distance fog swallow far text.
        var textDown = keyboard.IsKeyPressed(Key.N);
        if (textDown && !_textWasDown && Scene.WorldTexts.FirstOrDefault(text => text.Node.Name == "Sign") is { } sign)
        {
            sign.Text = sign.Text == "VULTURED" ? "HELLO, WEB" : "VULTURED";
            Scene.Rendering.WorldTextFogDensity = Scene.Rendering.WorldTextFogDensity > 0 ? 0 : 0.08f;
        }
        _textWasDown = textDown;

        // The cloud layer is part of the scene's Lighting: C clears the sky and brings the clouds back.
        var cloudsDown = keyboard.IsKeyPressed(Key.C);
        if (cloudsDown && !_cloudsWasDown)
            Scene.Lighting = Scene.Lighting with { CloudCoverage = Scene.Lighting.CloudCoverage > 0 ? 0 : 0.5f };
        _cloudsWasDown = cloudsDown;

        // Scripts add their own particle emitters to Scene.Emitters: E starts a fountain over the sphere, a flat fan of
        // velocity-stretched streaks, with a burst and the spark.png sprite. The next presses give it a sprite the script paints every frame, then the soft default,
        // then remove it. While it runs, the script sways its jet.
        var emitterDown = keyboard.IsKeyPressed(Key.E);
        if (emitterDown && !_emitterWasDown)
        {
            if (_fountain is null)
            {
                _fountain = new ParticleEmitter(600, seed: 11)
                {
                    Position = new Vector3(0.95f, 1.2f, -0.2f), Rate = 90, LifetimeMin = 0.8f, LifetimeMax = 1.3f,
                    ConeAngle = 0.15f, SpeedMin = 3, SpeedMax = 3.6f, StartSize = 0.09f, EndSize = 0.03f,
                    Shape = EmitterShape.Fan, FanAngle = 0.45f, FanAxis = Vector3.UnitX, VelocityStretch = 0.05f, MaxStretch = 0.25f,
                    StartColor = new Vector4(0.4f, 1.6f, 3.2f, 1), EndColor = new Vector4(0.1f, 0.3f, 1, 0),
                    Blend = ParticleBlend.Additive, Texture = _spark,
                };
                _fountain.Burst(120);
                Scene.Emitters.Add(_fountain);
            }
            else if (_fountain.Texture == _spark)
                _fountain.Texture = _pulse ??= App.CreateDynamicTexture(32, 32, name: "Fountain pulse");
            else if (_fountain.Texture is not null) _fountain.Texture = null;
            else
            {
                Scene.Emitters.Remove(_fountain);
                _fountain = null;
            }
        }
        _emitterWasDown = emitterDown;
        if (_fountain is not null)
        {
            var sway = System.MathF.Sin((float)time.Total * 1.7f) * 0.35f;
            _fountain.Direction = new Vector3(sway, 1, 0);
            if (_fountain.Texture == _pulse && _pulse is not null) PaintPulse(_pulse, (float)time.Total);
        }

        // Scripts add their own trails to Scene.Trails and feed them a point every frame: I starts a white streak that weaves a
        // figure eight in front of the scene, the next press makes it wider and longer with the checker image repeating every
        // half meter, and the third removes it. The ribbon is built in the engine; the script only calls Update.
        var streakDown = keyboard.IsKeyPressed(Key.I);
        if (streakDown && !_streakWasDown)
        {
            if (_streak is null)
            {
                _streak = new TrailEmitter
                {
                    Width = 0.18f, MaxAge = 1.2f, MinDistance = 0.05f, CornerSubdivisions = 3,
                    WidthCurve = new AnimationCurve([new Keyframe(0, 1), new Keyframe(1, 0.2f)]),
                    Color = new ColorGradient(new Vector4(1, 1, 1, 1), new Vector4(0.3f, 0.7f, 1, 0)),
                };
                Scene.Trails.Add(_streak);
            }
            else if (_streak.Texture is null)
            {
                _streak.Width = 0.45f;
                _streak.MaxAge = 2.5f;
                _streak.MetersPerV = 0.5f;
                _streak.Color = new ColorGradient(new Vector4(1, 0.75f, 0.4f, 1), new Vector4(1, 0.3f, 0.1f, 0.2f));
                _streak.Texture = _checker ??= App.LoadTexture("checker.png");
            }
            else
            {
                Scene.Trails.Remove(_streak);
                _streak = null;
            }
        }
        _streakWasDown = streakDown;
        if (_streak is not null)
        {
            var t = (float)time.Total * 1.6f;
            _streak.Update(time.Delta, new Vector3(0.4f + 1.5f * System.MathF.Sin(t), 1.5f + 0.45f * System.MathF.Sin(2 * t), 2.2f));
        }

        // M dresses the sphere in a material the script builds from two project images, and gives back its own on the
        // next press. App.LoadTexture, App.CreateMaterial and App.Materials work the same on desktop and in the browser.
        var materialDown = keyboard.IsKeyPressed(Key.M);
        if (materialDown && !_materialWasDown && Scene.Root.Find("Metal sphere") is { } sphere)
        {
            if (_sphereLook is null)
            {
                _sphereLook = sphere.Components;
                if (App.Materials.Get("Script checker") is null)
                    App.Materials.Register("Script checker", App.CreateMaterial(new Vector4(1, 0.85f, 0.6f, 1),
                        App.LoadTexture("checker.png"), App.LoadTexture("checker-normal.png", normal: true)));
                App.Materials.Assign(sphere, "Script checker");
            }
            else
            {
                sphere.Components = _sphereLook;
                _sphereLook = null;
            }
        }
        _materialWasDown = materialDown;

        // B reads the maps of the Checker material asset as textures (Material.Albedo, NormalMap, HeightMap) and builds a
        // green copy of it for the sphere; the next press gives the sphere its own look back. Same code on desktop and web.
        var borrowDown = keyboard.IsKeyPressed(Key.B);
        if (borrowDown && !_borrowWasDown && Scene.Root.Find("Metal sphere") is { } ball
            && App.Materials.Get("Checker.material.json") is { } checker)
        {
            if (_sphereLook is null)
            {
                _sphereLook = ball.Components;
                if (App.Materials.Get("Green checker") is null)
                {
                    App.Materials.Register("Green checker", App.CreateMaterial(new Vector4(0.55f, 1, 0.6f, 1),
                        checker.Albedo, checker.NormalMap, checker.HeightMap));
                    Log.Info($"Checker material maps: albedo {checker.Albedo.Key} {checker.Albedo.Width}x{checker.Albedo.Height}, normal {checker.NormalMap?.Key}.");
                }
                App.Materials.Assign(ball, "Green checker");
            }
            else
            {
                ball.Components = _sphereLook;
                _sphereLook = null;
            }
        }
        _borrowWasDown = borrowDown;

        // Q steps the sphere through the shading models a script can set on a Material: toon bands with an inverted hull
        // outline, then a clear coat over a sheen, then parallax relief from a height map; the fourth press gives the
        // sphere its own surface back. Same code on desktop and web.
        var shadingDown = keyboard.IsKeyPressed(Key.Q);
        if (shadingDown && !_shadingWasDown && Scene.Root.Find("Metal sphere") is { } orb)
            UpdateShading(orb);
        _shadingWasDown = shadingDown;

        // 1 dresses the sphere in a surface graph: a checker of matte orange squares and polished dark ones, the same
        // checker driving the colour and the roughness; the next press gives the sphere its own look back.
        // App.CreateGraphMaterial works the same on desktop and in the browser.
        var graphDown = keyboard.IsKeyPressed(Key.Number1);
        if (graphDown && !_graphWasDown && Scene.Root.Find("Metal sphere") is { } globe)
        {
            if (_sphereLook is null)
            {
                _sphereLook = globe.Components;
                if (App.Materials.Get("Graph checker") is null)
                {
                    var graph = new SurfaceGraph(
                    [
                        new(SurfaceOperator.Texture, Vector3.Zero),
                        new(SurfaceOperator.Constant, new Vector3(1, 0.35f, 0.08f)),
                        new(SurfaceOperator.Checker, Vector3.Zero, Factor: 8),
                        new(SurfaceOperator.Multiply, Vector3.Zero, 1, 2),
                        new(SurfaceOperator.Blend, Vector3.Zero, 0, 3, 0.8f),
                        new(SurfaceOperator.Constant, new Vector3(0.05f)),
                        new(SurfaceOperator.Blend, Vector3.Zero, 2, 5, 0.1f),
                    ], Color: 4, Roughness: 6);
                    App.Materials.Register("Graph checker", App.CreateGraphMaterial(graph, Vector4.One));
                }
                App.Materials.Assign(globe, "Graph checker");
            }
            else
            {
                globe.Components = _sphereLook;
                _sphereLook = null;
            }
        }
        _graphWasDown = graphDown;

        // Light cookies are textures a script assigns through App.GetLight. K dims the sun, adds a spot that throws a
        // window the script painted (a DynamicTexture) on the ground and gives the lamp a cube cookie that fans its light
        // into rays. The next press swaps the window for a loaded image, narrows the spot with an IES profile and leaves the
        // sphere out of its light channels; the third removes the spot and the cube cookie and gives the sphere all lights back.
        var cookieDown = keyboard.IsKeyPressed(Key.K);
        if (cookieDown && !_cookieWasDown && Scene.Root.Find("Point light 1") is { } lampNode
            && App.GetLight(lampNode) is { } lampLight && Scene.Root.Find("Sun") is { } sunNode && App.GetLight(sunNode) is { } sun)
        {
            _cookieStep = (_cookieStep + 1) % 3;
            sun.Intensity = _cookieStep == 0 ? 1 : 0.1f;
            if (_cookieStep == 1)
            {
                _cookieSpot = Scene.CreateSpotLight("Cookie spot", new Vector3(-1.9f, 3.4f, 2.4f), new Vector3(0.1f, -1, 0.05f),
                    new SpotLightSettings { Color = new Vector3(1, 0.85f, 0.6f), Intensity = 30, Range = 8, InnerAngle = 0.4f, OuterAngle = 0.5f });
                App.GetLight(_cookieSpot)!.Cookie = _window ??= PaintWindow(App.CreateDynamicTexture(64, 64, name: "Window cookie"));
                lampLight.CubeCookie = _rays;
            }
            else if (_cookieStep == 2 && _cookieSpot is not null)
            {
                var spot = App.GetLight(_cookieSpot)!;
                spot.Cookie = _checker ??= App.LoadTexture("checker.png");
                spot.Profile = App.LoadLightProfile("builtin:NarrowSpot");
                const uint unlit = 1u << 5;
                spot.Channels = ~unlit;
                if (Scene.Root.Find("Metal sphere")?.MeshRenderer is { } left) left.LightChannels = unlit;
            }
            else
            {
                if (_cookieSpot is not null) Scene.Root.Remove(_cookieSpot);
                _cookieSpot = null;
                lampLight.CubeCookie = null;
                if (Scene.Root.Find("Metal sphere")?.MeshRenderer is { } back) back.LightChannels = null;
            }
        }
        _cookieWasDown = cookieDown;

        // U shows a frosted panel over the video board: the scene behind it blurred by the scene's backdrop radius, a light
        // Gaussian first, then a wide Dual Kawase blur; the third press hides it. Canvas2D.DrawBlurredBackground works the
        // same on desktop and web.
        var frostDown = keyboard.IsKeyPressed(Key.U);
        if (frostDown && !_frostWasDown)
        {
            _frostStep = (_frostStep + 1) % 3;
            if (_frostStep > 0) Scene.Rendering.PostProcessing.BackgroundBlurRadius = _frostStep == 1 ? 6 : 32;
        }
        _frostWasDown = frostDown;

        // 2 shows the GUI panel, a tree of Widget components the scene keeps hidden. The script frosts the panel with
        // Panel.BackgroundBlur, counts the button's clicks in the title, reads the slider, and adds an image that shows the
        // video board's player through VideoPlayer.BindImage. The next press hides it. App.Gui and App.GetWidget work the
        // same on desktop and web.
        var guiDown = keyboard.IsKeyPressed(Key.Number2);
        if (guiDown && !_guiWasDown && Scene.Root.Find("GUI panel") is { } guiNode && App.GetWidget<Panel>(guiNode) is { } guiPanel)
        {
            guiNode.Visible = !guiNode.Visible;
            if (_guiImage is null)
            {
                guiPanel.BackgroundBlur = true;
                if (Scene.Rendering.PostProcessing.BackgroundBlurRadius <= 0) Scene.Rendering.PostProcessing.BackgroundBlurRadius = 12;
                if (Scene.Root.Find("GUI button") is { } buttonNode && App.GetWidget<Vultured.Ui.Button>(buttonNode) is { } button)
                    button.Clicked += () => _guiClicks++;
                _guiImage = new Image { Width = 256, Height = 144, HorizontalAlign = Align.Center };
                if (Scene.Root.Find("GUI stack") is { } stackNode) App.GetWidget<Stack>(stackNode)?.Add(_guiImage);
                if (Scene.Root.Find("Video panel") is { } board) App.GetVideo(board)?.BindImage(_guiImage);
            }
        }
        _guiWasDown = guiDown;
        if (_guiImage is not null && Scene.Root.Find("GUI title") is { } titleNode && App.GetWidget<Label>(titleNode) is { } title
            && Scene.Root.Find("GUI slider") is { } sliderNode && App.GetWidget<Slider>(sliderNode) is { } slider)
            title.Text = _guiClicks == 0 ? $"Slider {slider.Value:0.00}" : $"Slider {slider.Value:0.00}, {_guiClicks} clicks";

        UpdateWalker(keyboard.IsKeyPressed(Key.H), time.Delta);
        UpdateRobot(keyboard.IsKeyPressed(Key.J));
        ExportRobot(keyboard.IsKeyPressed(Key.S));
        var video = UpdateVideo(keyboard.IsKeyPressed(Key.V));
        UpdateMeshes(keyboard.IsKeyPressed(Key.X), (float)time.Total);
        UpdateDecals(keyboard.IsKeyPressed(Key.Y));
        UpdateSecurityCamera(keyboard.IsKeyPressed(Key.Z), (float)time.Total);
        if (App.Input.Action("Pixel art").Pressed) TogglePixelArt();
        UpdateSprites(keyboard.IsKeyPressed(Key.Number4));
        UpdateRunner(keyboard.IsKeyPressed(Key.Number5), time.Delta);
        UpdateTiles(keyboard.IsKeyPressed(Key.Number6));
        UpdateCrates(keyboard.IsKeyPressed(Key.Number7));
        UpdateCables(keyboard.IsKeyPressed(Key.Number9));
        UpdateLights2D(keyboard.IsKeyPressed(Key.Number8), (float)time.Total);
        UpdateTail(keyboard.IsKeyPressed(Key.Number0), time.Delta);
        UpdateGlass(keyboard.IsKeyPressed(Key.W));
        UpdateShot(keyboard.IsKeyPressed(Key.D));
        UpdateQuality(keyboard.IsKeyPressed(Key.Comma));

        var additiveDown = keyboard.IsKeyPressed(Key.A);
        var replaceDown = keyboard.IsKeyPressed(Key.R);
        if (_sceneChange is null || _sceneChange.IsCompleted)
        {
            if (_sceneChange?.Exception is { } error) Log.Error(error.Message);
            _sceneChange = null;
            if (additiveDown && !_additiveWasDown)
                _sceneChange = App.Scenes.Loaded.Contains("Accent")
                    ? App.Scenes.Unload("Accent")
                    : App.Scenes.LoadAsync("Accent", SceneLoadMode.Additive);
            if (replaceDown && !_replaceWasDown)
                _sceneChange = App.Scenes.LoadAsync("Main");
        }
        _additiveWasDown = additiveDown;
        _replaceWasDown = replaceDown;

        // Canvas2D draws over the scene on desktop and in the browser alike, text and images.
        const string help = "Click  pick     L  light     K  cookie     U  frost     2  gui     H  crouch     J  wave     V  video     X  mesh     F  fog     G  grade     T  rain     P  puddle     O  occlusion     N  sign     C  clouds     E  emitter     I  trail     Y  decals     Z  camera     M  material     B  borrow     1  graph     3  2D view     4  sprites     5  2D level     6  tiles     7  2D physics     8  2D lights     9  cables     0  springs     W  glass     D  shoot     ,  quality     A  accent     R  reload     Space  beep";
        var canvas = App.Canvas;
        if (_frostStep > 0)
        {
            var panel = new Vector2(320, 150);
            var corner = new Vector2(canvas.Size.X * 0.55f, canvas.Size.Y * 0.18f);
            canvas.DrawBlurredBackground(corner, panel);
            canvas.DrawRect(corner, panel, new Vector4(0.85f, 0.9f, 1, 0.12f));
            canvas.DrawText($"Frosted panel, {Scene.Rendering.PostProcessing.BackgroundBlurRadius:0} px blur", corner + new Vector2(16, 16),
                20, new Vector4(1, 1, 1, 1), maxWidth: panel.X - 32);
        }
        if (_crouchNote.Length > 0) canvas.DrawText(_crouchNote, new Vector2(16, 16), 20, new Vector4(1, 0.8f, 0.55f, 1));
        if (App.Quality.Active != App.Quality.Find("High"))
            canvas.DrawText($"{App.Quality.Active.Name} quality at {App.Quality.ResolutionScale * 100:0} %", new Vector2(16, 72), 20, new Vector4(0.75f, 1, 0.75f, 1));
        if (_waveNote.Length > 0) canvas.DrawText(_waveNote, new Vector2(16, 44), 20, new Vector4(0.6f, 0.9f, 1, 1));
        if (_videoStep > 0 && video is not null)
        {
            canvas.DrawText($"Video {video.Position:0.00} / {video.Duration:0.00} s at {video.PlaybackRate:0.#}x, {(video.IsPlaying ? "playing" : "paused")}, {video.PresentedFrames} frames",
                new Vector2(16, 72), 20, new Vector4(0.75f, 1, 0.7f, 1));
            // The player's texture is a plain Texture: Canvas2D draws the current frame like any image.
            if (_videoStep >= 2 && video.Texture is { } frame)
                canvas.DrawImage(frame, new Vector2(canvas.Size.X - 272, 16), new Vector2(256, 256f * frame.Height / frame.Width));
        }
        if (_securityOutput is not null)
        {
            // A view texture is drawn on the HUD like an image, with this frame's picture.
            var corner = new Vector2(16, 104);
            canvas.DrawImage(_securityOutput, corner, new Vector2(256, 144));
            canvas.DrawText($"Camera {_securityOutput.Width} x {_securityOutput.Height}", corner + new Vector2(8, 6), 16, new Vector4(1, 0.35f, 0.3f, 1));
        }
        var size = canvas.MeasureText(help, 16);
        var at = new Vector2(16 + size.Y + 8, canvas.Size.Y - size.Y - 14);
        canvas.DrawRect(new Vector2(8, at.Y - 5), size + new Vector2(size.Y + 24, 10), new Vector4(0.02f, 0.03f, 0.05f, 0.7f));
        if (_spark is not null) canvas.DrawImage(_spark, new Vector2(16, at.Y), new Vector2(size.Y, size.Y), new Vector4(0.5f, 0.8f, 1, 1));
        canvas.DrawText(help, at, 16, new Vector4(0.9f, 0.93f, 0.97f, 1));
    }

    /// <summary>Gives the player the robot as a .glb file, which the browser downloads.</summary>
    private void ExportRobot(bool down)
    {
        var pressed = down && !_exportWasDown;
        _exportWasDown = down;
        if (!pressed || Scene.Root.Find("Robot") is not { } robot) return;
        var export = App.ExportGltf(robot);
        export.Save("robot.glb");
        Log.Info($"Exported robot.glb: {export.Report.Triangles} triangles, {export.Report.Skins} skeleton, {export.Report.Animations} clip");
    }

    /// <summary>
    /// J replaces the Robot's animator from script: first one that holds the wave with the arm raised (paused at 0.55 s),
    /// then one that plays the wave once at triple speed and stops on its last key, then none, which leaves the arm in its
    /// bind pose, and last a new one from the Animator component's own settings. Same code on desktop and web.
    /// </summary>
    private void UpdateRobot(bool down)
    {
        var pressed = down && !_waveWasDown;
        _waveWasDown = down;
        if (!pressed || Scene.Root.Find("Robot") is not { Components.Animator: { } authored } robot) return;
        // The old animator returns the nodes it moved and its skin to the bind pose before the new one binds the model.
        if (App.GetAnimator(robot) is { } current)
        {
            current.Select(-1);
            current.Model.Unbind();
        }
        _waveStep = (_waveStep + 1) % 4;
        var settings = _waveStep switch
        {
            1 => authored with { StartTime = 0.55f, Play = false },
            2 => authored with { Speed = 3, Loop = false },
            3 => null,
            _ => authored,
        };
        var model = ((ModelAsset)App.Assets.LoadImported("robot.gltf")).Model;
        App.SetAnimator(robot, settings?.Create(ModelInstance.Bind(model, robot)));
        _waveNote = _waveStep switch
        {
            1 => "Robot: wave held at 0.55 s",
            2 => "Robot: wave once at triple speed",
            3 => "Robot: no animator, bind pose",
            _ => "",
        };
        if (_waveNote.Length > 0) Log.Info(_waveNote);
    }

    /// <summary>
    /// V drives the Video panel's player from script: it pauses on the frame at 1.5 s, then plays at double speed with its
    /// picture also drawn on the HUD, then a second player of the same clip, opened from script, loops on the metal
    /// sphere; the fourth press removes that player and returns the panel to normal speed. Same code on desktop and web.
    /// </summary>
    private VideoPlayer? UpdateVideo(bool down)
    {
        var pressed = down && !_videoWasDown;
        _videoWasDown = down;
        if (Scene.Root.Find("Video panel") is not { } panel || App.GetVideo(panel) is not { } player) return null;
        if (!pressed) return player;
        _videoStep = (_videoStep + 1) % 4;
        switch (_videoStep)
        {
            case 1:
                player.Pause();
                player.Seek(1.5);
                break;
            case 2:
                player.PlaybackRate = 2;
                player.Play();
                break;
            case 3:
                _sphereVideo = App.Videos.Open(App.AssetPath("video-signal.webm"));
                _sphereVideo.Loop = true;
                _sphereVideo.Volume = 0;
                _sphereVideo.BindMaterial(Scene.Root.Find("Metal sphere"));
                _sphereVideo.Play();
                break;
            default:
                if (_sphereVideo is not null) App.Videos.Remove(_sphereVideo);
                _sphereVideo = null;
                player.PlaybackRate = 1;
                break;
        }
        Log.Info($"Video step {_videoStep}");
        return player;
    }

    /// <summary>
    /// A security camera, the same code on desktop and web. Z adds a second camera that renders into a 320 x 180
    /// ViewTexture, shown on a monitor at the back left (App.CreateViewMaterial) and on the HUD (Canvas2D.DrawImage),
    /// and pans across the scene. The second press shrinks its output to 96 x 54, raises its exposure and leaves the metal
    /// sphere out of its layer mask; the third removes the view, the monitor and the texture.
    /// </summary>
    private void UpdateSecurityCamera(bool down, float seconds)
    {
        var pressed = down && !_securityWasDown;
        _securityWasDown = down;
        if (pressed)
        {
            _securityStep = (_securityStep + 1) % 3;
            var sphere = Scene.Root.Find("Metal sphere");
            switch (_securityStep)
            {
                case 1:
                    _securityOutput = App.CreateViewTexture(320, 180, "Security camera");
                    _securityView = new View(new Camera { FieldOfView = 1.1f, Near = 0.1f, Far = 60 }) { Target = _securityOutput };
                    Scene.Views.Add(_securityView);
                    if (Scene.Root.Find("Textured cube") is { } cube && App.GetMeshRenderer(cube) is { Mesh: { } box })
                    {
                        var monitor = new Node("Security monitor", box, App.CreateViewMaterial(_securityOutput));
                        monitor.Transform.Position = new Vector3(-2.6f, 2.2f, -2.0f);
                        monitor.Transform.Scale = new Vector3(1.6f, 0.9f, 0.04f);
                        Scene.Root.Add(monitor);
                    }
                    Log.Info("Security camera on");
                    break;
                case 2:
                    _securityOutput!.Resize(96, 54);
                    _securityView!.Exposure = 3;
                    _securityView.LayerMask = 1;
                    if (sphere is not null) sphere.LayerMask = 2;
                    Log.Info("Security camera at 96 x 54, exposure 3, without layer 2");
                    break;
                default:
                    Scene.Views.Remove(_securityView!);
                    if (Scene.Root.Find("Security monitor") is { } shown) Scene.Root.Remove(shown);
                    if (sphere is not null) sphere.LayerMask = 1;
                    _securityOutput!.Dispose();
                    (_securityOutput, _securityView) = (null, null);
                    Log.Info("Security camera off");
                    break;
            }
        }
        if (_securityView is null) return;
        // The camera pans slowly to and fro over the stations, from high on the left.
        var camera = _securityView.Camera;
        camera.Position = new Vector3(-3.6f, 2.6f, 3.2f);
        camera.LookAt(new Vector3(0.8f + 1.4f * System.MathF.Sin(seconds * 0.5f), 0.7f, -0.6f));
    }

    private const int RibbonColumns = 24, RibbonRows = 8;
    private const float RibbonLength = 2.4f, RibbonWidth = 0.8f;

    /// <summary>
    /// Script-made geometry, the same code on desktop and web. X shows the hidden Ribbon node with a mesh made by
    /// App.CreateMesh, which the script waves every frame, and adds a tapered tower built from an editable copy of the
    /// textured cube's mesh, drawn with the cube's own material. The next press takes the ribbon's current shape as its
    /// Triangle mesh collider; the third hides the ribbon and removes the tower.
    /// </summary>
    private void UpdateMeshes(bool down, float seconds)
    {
        if (Scene.Root.Find("Ribbon") is not { } shown || App.GetMeshRenderer(shown) is not { } ribbonRenderer) return;
        var pressed = down && !_meshWasDown;
        _meshWasDown = down;
        if (pressed) _meshStep = (_meshStep + 1) % 3;
        if (pressed && _meshStep == 1)
        {
            _ribbon ??= App.CreateMesh(RibbonGrid(), MeshUsage.Dynamic);
            ribbonRenderer.Mesh = _ribbon;
            shown.Visible = true;
            if (Scene.Root.Find("Textured cube") is { } cube && App.GetMeshRenderer(cube) is { Mesh.Source: { } source } renderer)
            {
                // Narrow the copy's top: the cube's own mesh is shared and read-only, its copy is the script's.
                _tower ??= App.CreateMesh(source);
                _tower.SetVertices(source.Vertices.Select(v => v with
                {
                    Position = v.Position.Y > 0 ? new Vector3(v.Position.X * 0.35f, 1.2f, v.Position.Z * 0.35f) : v.Position,
                }).ToArray());
                _tower.RecalculateNormals();
                var tower = new Node("Tower", _tower, renderer.Material);
                tower.Transform.Position = new Vector3(-1.9f, 0.5f, 2.2f);
                Scene.Root.Add(tower);
            }
            Log.Info($"Ribbon of {_ribbon.VertexCount} vertices and a tower of {_tower?.VertexCount ?? 0}");
        }
        if (!shown.Visible || _ribbon is null) return;
        if (pressed && _meshStep == 2)
        {
            App.RebuildMeshCollider(shown);
            Log.Info("Ribbon collider rebuilt");
#if VULTURED_BROWSER
            // The browser's query physics has its own ray API (see the mouse pick above).
            var middle = shown.WorldMatrix.Translation;
            var hit = App.Physics.Raycast(new Ray(middle + new Vector3(0, 2, 0), -Vector3.UnitY), 4);
            Log.Info(hit is { } found && found.Node == shown
                ? $"Ribbon collider hit at y {found.Point.Y:0.00}" : "Ribbon collider missed");
#endif
        }
        if (pressed && _meshStep == 0)
        {
            shown.Visible = false;
            if (Scene.Root.Find("Tower") is { } tower) Scene.Root.Remove(tower);
            Log.Info("Ribbon hidden and tower removed");
            return;
        }
        // The wave: the engine recomputes the normals, then the renderer uploads the mesh once this frame.
        for (var row = 0; row <= RibbonRows; row++)
        for (var column = 0; column <= RibbonColumns; column++)
        {
            var i = row * (RibbonColumns + 1) + column;
            var x = _ribbonVertices[i].Position.X;
            var lift = 0.18f * System.MathF.Sin(x * 3.2f - seconds * 3) * (0.4f + x / RibbonLength + 0.5f);
            _ribbonVertices[i] = _ribbonVertices[i] with { Position = new Vector3(x, lift, _ribbonVertices[i].Position.Z) };
        }
        _ribbon.SetVertices(_ribbonVertices);
        _ribbon.RecalculateNormals();
    }

    /// <summary>A flat grid of <see cref="RibbonColumns"/> by <see cref="RibbonRows"/> quads, centred on the origin and facing up.</summary>
    private MeshData RibbonGrid()
    {
        var data = new MeshData();
        for (var row = 0; row <= RibbonRows; row++)
        for (var column = 0; column <= RibbonColumns; column++)
        {
            var uv = new Vector2((float)column / RibbonColumns, (float)row / RibbonRows);
            var position = new Vector3((uv.X - 0.5f) * RibbonLength, 0, (uv.Y - 0.5f) * RibbonWidth);
            data.Vertices.Add(new Vertex(position, Vector3.UnitY, uv * new Vector2(3, 1), new Vector4(1, 0, 0, 1)));
        }
        for (var row = 0; row < RibbonRows; row++)
        for (var column = 0; column < RibbonColumns; column++)
        {
            var a = (uint)(row * (RibbonColumns + 1) + column);
            var b = a + RibbonColumns + 1;
            data.Indices.AddRange([a, b, a + 1, a + 1, b, b + 1]);
        }
        _ribbonVertices = data.Vertices.ToArray();
        return data;
    }

    /// <summary>
    /// The Walker is a node with a Character component that the script moves (its Keyboard is off). H sends it crouching
    /// under the low beam, where TryStand fails; the next press walks it out, trying to stand every frame until the beam
    /// no longer blocks it; the third destroys its controller and hides it. Same code on desktop and web.
    /// </summary>
    private void UpdateWalker(bool down, float seconds)
    {
        if (Scene.Root.Find("Walker") is not { } walker || App.GetCharacter(walker) is not { IsDestroyed: false } character) return;
        var pressed = down && !_crouchWasDown;
        _crouchWasDown = down;
        if (pressed && ++_crouchStep == 1) character.Crouch();
        if (_crouchStep == 3)
        {
            character.Destroy();
            walker.Visible = false;
            _crouchNote = "";
            return;
        }

        const float underBeam = 3.0f, beside = 4.3f, speed = 1.2f;
        var target = _crouchStep == 1 ? underBeam : beside;
        var gap = target - character.FootPosition.X;
        var velocity = seconds > 0 ? System.Math.Clamp(gap / seconds, -speed, speed) : 0;
        character.Move(new Vector3(velocity, 0, 0), seconds);
        var note = _crouchNote;
        var arrived = System.MathF.Abs(target - character.FootPosition.X) < 0.01f;
        if (_crouchStep == 1 && arrived && !_crouchNote.Contains("TryStand"))
            _crouchNote = $"Under the beam: TryStand {(character.TryStand() ? "stood up" : "is blocked")}";
        if (_crouchStep == 2 && character.IsCrouching && character.TryStand())
            _crouchNote = $"Clear of the beam at x {character.FootPosition.X:0.00}: TryStand stood up";
        if (_crouchStep > 0 && _crouchNote.Length == 0) _crouchNote = "Crouching";
        if (_crouchNote != note) Log.Info(_crouchNote);
        if (walker.Find("Walker body") is { } body)
        {
            // The capsule mesh is 2 m tall: the body follows the controller's height, with the feet kept on the ground.
            body.Transform.Scale = new Vector3(0.6f, character.Height / 2, 0.6f);
            body.Transform.Position = new Vector3(0, character.Height / 2, 0);
        }
    }

    /// <summary>Paints a four-pane window: warm glass between dark bars, which the spot projects onto the ground.</summary>
    private static DynamicTexture PaintWindow(DynamicTexture texture)
    {
        var size = texture.Width;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var bar = System.Math.Abs(x - size / 2) < 3 || System.Math.Abs(y - size / 2) < 3 || x < 4 || y < 4
                || x >= size - 4 || y >= size - 4;
            var i = (y * size + x) * 4;
            pixels[i] = (byte)(bar ? 10 : 255);
            pixels[i + 1] = (byte)(bar ? 10 : 230);
            pixels[i + 2] = (byte)(bar ? 10 : 170);
            pixels[i + 3] = 255;
        }
        texture.SetPixels(new TexelRect(0, 0, size, size), pixels);
        return texture;
    }

    /// <summary>Paints a soft ring whose radius and colour pulse with time: the fountain's particles change as it does.</summary>
    private static void PaintPulse(DynamicTexture texture, float seconds)
    {
        var size = texture.Width;
        var radius = (0.55f + 0.3f * System.MathF.Sin(seconds * 6)) * size / 2;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var distance = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(size / 2f));
            var alpha = System.Math.Clamp(1 - System.MathF.Abs(distance - radius) / 3, 0, 1);
            var i = (y * size + x) * 4;
            pixels[i] = 255;
            pixels[i + 1] = (byte)(160 + 95 * System.MathF.Sin(seconds * 3));
            pixels[i + 2] = 80;
            pixels[i + 3] = (byte)(alpha * 255);
        }
        texture.SetPixels(new TexelRect(0, 0, size, size), pixels);
    }

    // Y scatters six glowing impacts on the ground through App.Decals and repaints the authored Paint mark with the spark
    // image through App.GetDecal; the next press turns the mark blue, larger and half transparent by editing its Decal
    // component; the third hides every decal with Scene.DecalsEnabled; the fourth clears the impacts and restores the
    // mark. The same calls work on desktop and in the browser.
    private void UpdateShading(Node sphere)
    {
        _shadingStep = (_shadingStep + 1) % 4;
        if (_shadingStep == 1) _sphereLook ??= sphere.Components;
        var name = _shadingStep switch { 1 => "Toon sphere", 2 => "Coated sphere", 3 => "Relief sphere", _ => null };
        Scene.Rendering.Outlines.InvertedHull = _shadingStep == 1;
        if (name is null)
        {
            sphere.Components = _sphereLook;
            _sphereLook = null;
            Log.Info("Shading: the sphere's own surface.");
            return;
        }
        if (App.Materials.Get(name) is null)
        {
            var material = _shadingStep switch
            {
                1 => App.CreateMaterial(new Vector4(0.95f, 0.45f, 0.2f, 1)),
                2 => App.CreateMaterial(new Vector4(0.5f, 0.05f, 0.1f, 1)),
                _ => App.CreateMaterial(Vector4.One, App.LoadTexture("checker.png"), App.LoadTexture("checker-normal.png", normal: true),
                    App.LoadTexture("checker.png", srgb: false)),
            };
            if (_shadingStep == 1)
            {
                material.ShadingModel = ShadingModel.Toon;
                material.ToonBands = 3;
                material.ToonRimStrength = 0.5f;
                material.OutlineWidth = 3;
                material.OutlineColor = new Vector3(0.02f, 0.01f, 0.04f);
            }
            else if (_shadingStep == 2)
            {
                material.Roughness = 0.7f;
                material.Layers = new MaterialLayers
                {
                    ClearCoat = 1, ClearCoatRoughness = 0.05f, SheenColor = new Vector3(1, 0.7f, 0.9f), SheenRoughness = 0.5f,
                };
            }
            else
            {
                material.Displacement = new DisplacementSettings { Mode = DisplacementMode.Parallax, HeightScale = 0.1f };
                material.Uv = new UvTransform { Tiling = new Vector2(2, 2) };
            }
            App.Materials.Register(name, material);
        }
        App.Materials.Assign(sphere, name);
        Log.Info($"Shading: {name}.");
    }

    // The action Pixel art of Controls.input.json, on 3 and a pad's Y, shows pixel art in 2D, above the scene: an orthographic main camera, a point light, a sprite the script draws and a
    // project image it loads, both sampled as pixel art, and Neutral tone mapping with exposure 1 and no bloom, so the
    // colours reach the screen as authored. The next press goes back.
    private void TogglePixelArt()
    {
        var camera = Scene.MainCamera;
        var rendering = Scene.Rendering;
        if (_pixelBay is null)
        {
            string[] heart = [".kk..kk.", "krrkkrrk", "krwrrrrk", "krrrrrrk", ".krrrrk.", "..krrk..", "...kk...", "........"];
            var pixels = new byte[8 * 8 * 4];
            for (var i = 0; i < 64; i++)
            {
                byte[] color = heart[i / 8][i % 8] switch { 'k' => [38, 20, 40, 255], 'r' => [228, 59, 68, 255], 'w' => [255, 255, 255, 255], _ => [0, 0, 0, 0] };
                color.CopyTo(pixels, i * 4);
            }
            _pixelSprite = new Texture(App.Graphics, 8, 8, pixels, sampling: TextureSampling.PixelArt);
            _pixelChecker = App.LoadTexture("checker.png", sampling: TextureSampling.PixelArt);
            // Without a sampling argument a texture repeats, so one small image tiles the strip.
            _pixelStripes = new Texture(App.Graphics, 2, 1, [228, 59, 68, 255, 255, 255, 255, 255]);

            _pixelBay = Scene.Root.Add(new Node("Pixel art bay") { Visible = false, Transform = { Position = new(0, 60, 0) } });
            var data = MeshData.Plane();
            var tiled = MeshData.Plane(uvRepeat: 12);
            void Quad(string name, Texture image, Vector3 position, float size, float height = 1)
            {
                var material = App.CreateMaterial(Vector4.One, image);
                material.AlphaMode = AlphaMode.Mask;
                var quad = _pixelBay.Add(new Node(name, App.CreateMesh(image == _pixelStripes ? tiled : data), material));
                quad.Transform.Position = position;
                quad.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, System.MathF.PI / 2);
                quad.Transform.Scale = new(size, 1, size * height);
            }
            Quad("Pixel wall", _pixelChecker, Vector3.Zero, 8);
            Quad("Pixel heart", _pixelSprite, new(0, 0, 0.4f), 2);
            Quad("Pixel stripes", _pixelStripes, new(0, -1.35f, 0.4f), 6, 0.04f);
            var lamp = _pixelBay.Add(new Node("Pixel lamp") { Components = new() { PointLight = new() { Color = new(1, 0.8f, 0.5f), Intensity = 8, Range = 6 } } });
            lamp.Transform.Position = new(-1.4f, 1, 1.6f);
        }
        _pixelBay.Visible = !_pixelBay.Visible;
        if (_pixelBay.Visible)
        {
            _beforePixels = (camera.Position, camera.Position + camera.Forward, rendering.Exposure, rendering.BloomStrength, rendering.PostProcessing.Fxaa);
            camera.Projection = ProjectionMode.Orthographic;
            camera.OrthographicSize = 1.6f;
            camera.Position = new(0, 60, 8);
            camera.LookAt(new(0, 60, 0));
            (rendering.Exposure, rendering.BloomStrength, rendering.PostProcessing.Fxaa) = (1, 0, false);
            rendering.PostProcessing.ToneMapping = ToneMapping.Neutral;
        }
        else
        {
            camera.Projection = ProjectionMode.Perspective;
            camera.Position = _beforePixels.Position;
            camera.LookAt(_beforePixels.Target);
            (rendering.Exposure, rendering.BloomStrength, rendering.PostProcessing.Fxaa) = (_beforePixels.Exposure, _beforePixels.Bloom, _beforePixels.Fxaa);
            rendering.PostProcessing.ToneMapping = ToneMapping.Aces;
        }
    }

    private Node? _level;
    private Texture? _runnerSheet;
    private float _runnerDirection = 1;
    private bool _runnerWasDown;

    // 5 opens a 2D level above the scene: a sprite animator runs a strip of frames, and a pixel-perfect Camera 2D follows
    // the runner between the level's walls, over a parallax row of pillars. It draws at art resolution; the next press draws at
    // the canvas's, and the third removes the level.
    private void UpdateRunner(bool down, float seconds)
    {
        var pressed = down && !_runnerWasDown;
        _runnerWasDown = down;
        if (_level is not null)
        {
            var runner = _level.Find("Runner")!;
            var x = runner.Transform.Position.X + _runnerDirection * 4 * seconds;
            if (System.MathF.Abs(x) > 11) _runnerDirection = -System.MathF.Sign(x);
            runner.Transform.Position = new(System.Math.Clamp(x, -11, 11), 90, 0);
            App.GetSpriteAnimator(runner)!.FlipX = _runnerDirection < 0;
        }
        if (!pressed) return;
        if (_level is null)
        {
            if (_runnerSheet is null)
            {
                // Four 8x8 frames of a runner with moving legs, then a solid cell.
                var pixels = new byte[40 * 8 * 4];
                for (var i = 0; i < 320; i++)
                {
                    var (x, y, cell) = (i % 8, i / 40, i % 40 / 8);
                    var on = cell == 4 || (y < 3 ? x is > 2 and < 6 : y < 6 ? x is > 1 and < 6 : cell % 2 == 0 ? x is 2 or 5 : cell == 1 ? x == 3 : x == 4);
                    byte[] color = !on ? [0, 0, 0, 0] : cell == 4 ? [255, 255, 255, 255] : y < 3 ? [246, 200, 160, 255] : [228, 59, 68, 255];
                    color.CopyTo(pixels, i * 4);
                }
                _runnerSheet = new Texture(App.Graphics, 40, 8, pixels, sampling: TextureSampling.PixelArt) { Sprites = SpriteSheet.Grid(40, 8, 8, 8, "run/") };
            }
            _level = Scene.Root.Add(new Node("2D level"));
            Add("Backdrop", new(0, 0, -3), new() { Parallax = Vector2.Zero, Tint = new(0.15f, 0.2f, 0.4f, 1), Mode = SpriteDrawMode.Sliced, Size = new(40, 30) });
            for (var pillar = -4; pillar <= 4; pillar++)
                Add($"Pillar {pillar}", new(pillar * 2, 90, -2), new() { Parallax = new(0.5f, 1), Tint = new(0.3f, 0.4f, 0.7f, 1), Mode = SpriteDrawMode.Sliced, Size = new(0.5f, 6), OrderInLayer = 1 });
            Add("Floor", new(0, 88.25f, -1), new() { Tint = new(0.3f, 0.7f, 0.35f, 1), Mode = SpriteDrawMode.Sliced, Size = new(24, 3), OrderInLayer = 2 });
            var runner = Add("Runner", new(0, 90, 0), new() { Region = "run/0", OrderInLayer = 3 });
            runner.Components = runner.Components! with { SpriteAnimator = new() { Clips = [SpriteClip.FromStrip("Run", "run/", 0, 4, framesPerSecond: 12)] } };
            LookAtLevel(true);
            var camera = _level.Add(new Node("Level camera")
            {
                Components = new()
                {
                    Camera = new() { Main = true, Projection = ProjectionMode.Orthographic },
                    Camera2D = new()
                    {
                        PixelPerfect = true, ReferenceWidth = 160, ReferenceHeight = 120, PixelsPerUnit = 16, Upscale = true, TargetNode = runner.Id.ToString(),
                        LookAhead = new(0.3f, 0), Confine = true, BoundsMin = new(-12, 86), BoundsMax = new(12, 96),
                    },
                },
            });
            camera.Transform.Position = new(0, 90, 10);
        }
        else if (App.GetCamera2D(_level.Find("Level camera")!)! is { Settings.Upscale: true } camera)
        {
            camera.Settings = camera.Settings with { Upscale = false };
            camera.Shake(0.3f, 0.4f);
        }
        else
        {
            Scene.Root.Remove(_level);
            _level = null;
            LookAtLevel(false);
        }

        Node Add(string name, Vector3 position, SpriteSettings settings)
        {
            var node = _level!.Add(new Node(name) { Components = new() { Sprite = settings with { PixelsPerUnit = 16, Region = settings.Region ?? "run/4" } } });
            node.Transform.Position = position;
            App.GetSprite(node)!.Texture = _runnerSheet;
            return node;
        }
    }

    private Node? _sceneCamera;

    /// <summary>The scene shows its main camera, so the level's takes over by being the only one.</summary>
    private void LookAtLevel(bool level)
    {
        if (level) _sceneCamera = Scene.MainCameraNode;
        if (_sceneCamera?.Components is { Camera: { } camera } components) _sceneCamera.Components = components with { Camera = camera with { Main = !level } };
    }

    /// <summary>Two 8x8 cells: a disc, and a framed panel with borders of 2 pixels.</summary>
    private Texture CutSheet()
    {
        var pixels = new byte[16 * 8 * 4];
        for (var i = 0; i < 128; i++)
        {
            var (x, y) = (i % 16, i / 16);
            var edge = x is 8 or 15 || y is 0 or 7;
            byte[] color = x < 8 ? new Vector2(x - 3.5f, y - 3.5f).Length() < 4 ? [255, 255, 255, 255] : [0, 0, 0, 0]
                : edge ? [254, 231, 97, 255] : [58, 68, 102, 255];
            color.CopyTo(pixels, i * 4);
        }
        return new Texture(App.Graphics, 16, 8, pixels, sampling: TextureSampling.PixelArt)
        {
            Sprites = new SpriteSheet(16, 8, [new("disc", 0, 0, 8, 8), new("panel", 8, 0, 8, 8) { Borders = new(2) }]),
        };
    }

    // 4 adds three sprites from one sheet the script cuts into regions, two plain and one nine-sliced, above the cube, and a
    // sprite rig that sways on two bones. The next press lights the panel, puts it behind on its own sorting layer and swaps the
    // image of the rig; the third removes them.
    private void UpdateSprites(bool down)
    {
        var pressed = down && !_spritesWereDown;
        _spritesWereDown = down;
        if (!pressed) return;
        if (_sprites is null)
        {
            _spriteSheet ??= CutSheet();
            if (!App.SortingLayers.Contains("Back")) App.SortingLayers.Add("Back", 0);
            _sprites = Scene.Root.Add(new Node("Sprites") { Transform = { Position = new(0, 2.6f, 0.5f) } });
            Add("Panel", default, new() { Region = "panel", PixelsPerUnit = 16, Mode = SpriteDrawMode.Sliced, Size = new(2.4f, 0.8f) });
            Add("Left disc", new(-0.6f, 0, 0.1f), new() { Region = "disc", PixelsPerUnit = 16, OrderInLayer = 1, Tint = new(1, 0.3f, 0.3f, 1) });
            Add("Right disc", new(0.6f, 0, 0.1f), new() { Region = "disc", PixelsPerUnit = 16, OrderInLayer = 1, FlipX = true });
            // A pennant with two bones: its mesh bends between them while the clip turns the second one.
            var cloth = new SpriteRigAsset
            {
                PixelsPerUnit = 16,
                Bones = [new() { Name = "Pole", Length = 0.25f }, new() { Name = "End", Parent = "Pole", Position = new(0.25f, 0), Length = 0.25f }],
                Parts =
                [
                    new()
                    {
                        Name = "Cloth", Bone = "Pole", Sprite = "panel",
                        Sprites =
                        [
                            new() { Region = "panel", Position = new(0.25f, 0), Mesh = RigMeshes.Rectangle(8, 8, 4, 1) }, new() { Region = "disc", Position = new(0.25f, 0) },
                        ],
                    },
                ],
                Clips = [new() { Name = "Sway", Bones = [new() { Bone = "End", Rotation = [new(0, -40), new(0.5f, 40), new(1, -40)] }] }],
            }.AutoWeights("Cloth", _spriteSheet.Sprites);
            var pennant = Scene.NewSpriteRig("Pennant", new() { OrderInLayer = 2 }, cloth, _spriteSheet);
            pennant.Transform.Position = new(1.3f, 0, 0.1f);
            App.Spawn(pennant, _sprites);
        }
        else if (App.GetSprite(_sprites.Find("Panel")!)! is { Settings.Lit: false } panel)
        {
            panel.Settings = panel.Settings with { Lit = true, SortingLayer = "Back" };
            App.GetSpriteRig(_sprites.Find("Pennant")!)!.SetSprite("Cloth", "disc");
        }
        else
        {
            Scene.Root.Remove(_sprites);
            _sprites = null;
        }

        void Add(string name, Vector3 position, SpriteSettings settings)
        {
            var node = _sprites!.Add(new Node(name) { Components = new() { Sprite = settings } });
            node.Transform.Position = position;
            App.GetSprite(node)!.Texture = _spriteSheet;
        }
    }

    // 6 builds a tilemap over the scene: a wall of panels two chunks wide, with discs on a layer in front. The next press
    // digs the tile a ray from above hits, and the third removes the map.
    private void UpdateTiles(bool down)
    {
        var pressed = down && !_tilesWereDown;
        _tilesWereDown = down;
        if (!pressed) return;
        if (_tiles is null)
        {
            _tiles = Scene.Root.Add(new Node("Tiles") { Transform = { Position = new(-5, 2.9f, 0) } });
            _tiles.Components = new() { Tilemap = new() { CellSize = new(0.25f), Layers = [new() { Name = "Wall" }, new() { Name = "Discs", OrderInLayer = 1, Collision = false }] } };
            var map = App.GetTilemap(_tiles)!;
            map.Texture = _spriteSheet ??= CutSheet();
            map.Tileset = new()
            {
                Tiles =
                [
                    new() { Id = 1, Name = "Wall", Region = "panel", Collision = TileCollision.Full, Properties = new() { ["ground"] = "stone" } },
                    new() { Id = 2, Name = "Disc", Region = "disc" },
                ],
            };
            map.Fill(0, new(0, 0), new(39, 1), 1);
            map.SetTile(1, map.WorldToCell(new(0.1f, 3, 0)), 2);
        }
        else if (App.GetTilemap(_tiles) is { } map && map.GetTile(0, 20, 1) != 0)
        {
            var ray = new Ray(new(0.1f, 6, 0), -Vector3.UnitY);
#if VULTURED_BROWSER
            var dug = App.Physics.Raycast(ray, 4) is { } hit && hit.Node == _tiles ? hit.Point : (Vector3?)null;
#else
            var dug = App.Physics.Raycast(ray, 4, out var hit) && hit.Body.Tag as Node == _tiles ? hit.Point : (Vector3?)null;
#endif
            if (dug is { } point) map.SetTile(0, map.WorldToCell(point - Vector3.UnitY * 0.01f), 0);
        }
        else
        {
            Scene.Root.Remove(_tiles);
            _tiles = null;
        }
    }

    // 7 simulates 2D physics in front of the scene: crates that fall on a static line and turn green where they land, a disc that
    // swings on a hinge, and a character that walks to a wall. The next press throws a disc at the crates, and the third
    // removes it all.
    private void UpdateCrates(bool down)
    {
        var pressed = down && !_cratesWereDown;
        _cratesWereDown = down;
        if (!pressed) return;
        if (_crates is null)
        {
            _spriteSheet ??= CutSheet();
            _ballThrown = false;
            _crates = Scene.Root.Add(new Node("2D physics") { Transform = { Position = new(0, 1.5f, 1.4f) } });
            Add("Floor", new(0, -0.05f), "panel", new(6, 0.1f), Body(Shape(new(6, 0.1f))) with { Motion = BodyMotion.Static });
            Add("Wall", new(2.95f, 0.3f), "panel", new(0.1f, 0.6f), Body(Shape(new(0.1f, 0.6f))) with { Motion = BodyMotion.Static });
            for (var i = 0; i < 4; i++)
                App.AddBehaviour<LandingCrate>(Add($"Crate {i}", new(-1.2f, 0.4f + i * 0.4f), "panel", new(0.3f), Body(Shape(new(0.3f)))));
            var swing = Add("Swing", new(0.8f, 1), "disc", new(0.3f), Body(new Collider2DSettings { Shape = Collider2DShape.Circle, Radius = 0.15f }));
            swing.Components = swing.Components! with { Joint2D = new() { Anchor = new(-0.5f, 0) } };
            var walker = _crates.Add(new Node("Walker") { Components = new()
            {
                Sprite = new() { Region = "disc", Mode = SpriteDrawMode.Sliced, Size = new(0.3f, 0.6f), Pivot = new(0.5f, 0) },
                Character2D = new() { Radius = 0.15f, Height = 0.6f, MoveSpeed = 2, Keyboard = false },
            } });
            App.GetSprite(walker)!.Texture = _spriteSheet;
            App.GetCharacter2D(walker)!.Move(2);
        }
        else if (!_ballThrown)
        {
            _ballThrown = true;
            var ball = Add("Ball", new(-2.8f, 0.5f), "disc", new(0.3f), Body(new Collider2DSettings { Shape = Collider2DShape.Circle, Radius = 0.15f }) with { Mass = 4 });
            App.GetBody2D(ball)!.LinearVelocity = new(9, 1);
        }
        else
        {
            Scene.Root.Remove(_crates);
            _crates = null;
        }

        static Collider2DSettings Shape(Vector2 size) => new() { Size = size };
        static RigidBody2DSettings Body(Collider2DSettings shape) => new() { Colliders = [shape] };

        Node Add(string name, Vector2 position, string region, Vector2 size, RigidBody2DSettings body)
        {
            var node = _crates!.Add(new Node(name) { Components = new() { RigidBody2D = body, Sprite = new() { Region = region, Mode = SpriteDrawMode.Sliced, Size = size } } });
            node.Transform.Position = new(position, 0);
            App.GetSprite(node)!.Texture = _spriteSheet;
            return node;
        }
    }

    // 9 hangs a static wire and a simulated rope that falls over a beam. The next press cuts the rope where it lies on the beam,
    // and the third removes it all.
    private void UpdateCables(bool down)
    {
        var pressed = down && !_cablesWereDown;
        _cablesWereDown = down;
        if (!pressed) return;
        if (_cables is null)
        {
            var paint = App.Materials.Get("Checker.material.json");
            _cables = Scene.Root.Add(new Node("Cables"));
            var beam = _cables.Add(new Node("Beam", App.CreateMesh(MeshData.Cube(1)), paint) { Transform = { Position = new(0, 1.6f, 1.6f), Scale = new(0.3f, 0.3f, 1) } });
            beam.Components = beam.Components! with { Body = new() };
            _cables.Add(Scene.CreateCable("Wire", new(-2, 2.6f, 1.6f), new(2, 2.6f, 1.6f), new() { Mode = CableMode.Static, Slack = 0.05f, Radius = 0.02f }, paint));
            // Tight at first, then let out until it lies on the beam.
            var tight = _cables.Add(Scene.CreateCable("Rope", new(-1.2f, 2.3f, 1.6f), new(1.2f, 2.3f, 1.6f), new() { Slack = 0, Segments = 24, Radius = 0.04f }, paint));
            App.GetCable(tight)!.Length = 3.6f;
        }
        else if (_cables.Find("Rope") is { } rope && App.GetCable(rope) is { Settings.EndFree: false } cable) cable.Cut();
        else
        {
            App.Destroy(_cables);
            _cables = null;
        }
    }

    // 0 pulls a tail of discs on spring bones out to one side, and it swings until it hangs from the peg, held off the ball
    // beside it. The next press blows a wind at it, and the third removes it.
    private void UpdateTail(bool down, float seconds)
    {
        var pressed = down && !_tailWasDown;
        _tailWasDown = down;
        if (_tail is not null)
        {
            var x = _tail.Transform.Position.X;
            _tail.Transform.Position = new(System.MathF.Min(0, x + 1.5f * seconds), 3, 0.6f);
        }
        if (!pressed) return;
        if (_tail is null)
        {
            _spriteSheet ??= CutSheet();
            _tail = Scene.Root.Add(new Node("Tail") { Transform = { Position = new(-1, 3, 0.6f) } });
            var bone = _tail;
            for (var index = 0; index < 6; index++)
            {
                bone = bone.Add(new Node($"Tail {index}") { Components = new() { Sprite = new() { Region = "disc", PixelsPerUnit = 80 - 8 * index } } });
                if (index > 0) bone.Transform.Position = new(0, -0.2f, 0);
                App.GetSprite(bone)!.Texture = _spriteSheet;
            }
            _tail.Components = new()
            {
                SpringBones = new()
                {
                    Chains = [new() { Root = "Tail 0", Stiffness = 1, Damping = 0.6f, Gravity = 9.81f, Radius = 0.05f }],
                    Colliders = [new() { Offset = new(0.25f, -0.8f, 0), Radius = 0.25f }],
                },
            };
        }
        else if (App.GetSpringBones(_tail) is { Settings.Wind.X: 0 } springs)
            springs.Settings = springs.Settings with { Wind = new(-12, 0, 0) };
        else
        {
            Scene.Root.Remove(_tail);
            _tail = null;
        }
    }

    /// <summary>
    /// D gives the Robot hitboxes made from its skeleton and four poses a second, held, and shoots from the camera at the bone
    /// of its arm. The next press takes both away.
    /// </summary>
    private void UpdateShot(bool down)
    {
        var pressed = down && !_shotWasDown;
        _shotWasDown = down;
        if (!pressed || Scene.Root.Find("Robot") is not { } robot || App.GetAnimator(robot) is not { } animator) return;
        if (robot.Components?.Hitboxes is not null)
        {
            robot.Components = robot.Components with { Hitboxes = null };
            (animator.UpdateRates, animator.HoldPose) = ([], false);
            return;
        }
        (animator.UpdateRates, animator.HoldPose) = ([new(0, 4)], true);
        App.Hitboxes.Fit(robot);
        var eye = Scene.MainCamera.Position;
        var arm = robot.Find("Arm")!.WorldMatrix.Translation;
        Log.Info(App.Hitboxes.Raycast(eye, Vector3.Normalize(arm - eye), 100, out var hit)
            ? $"The shot hit the {hit.Node.Name}'s {hit.Name}, group {hit.Group}" : "The shot missed");
    }

    /// <summary>
    /// W stands three coloured panes across each other, which sorting by distance blends in the wrong order. The next press
    /// averages the layers of each pixel through <c>Scene.Rendering.Transparency</c>, and the third removes them.
    /// </summary>
    private void UpdateGlass(bool down)
    {
        var pressed = down && !_glassWasDown;
        _glassWasDown = down;
        if (!pressed) return;
        if (_glass is null)
        {
            _pane ??= App.CreateMesh(MeshData.Cube());
            _glass = Scene.Root.Add(new Node("Glass") { Transform = { Position = new(0, 1.4f, 2) } });
            Vector4[] colors = [new(0.95f, 0.12f, 0.1f, 0.5f), new(0.1f, 0.8f, 0.2f, 0.5f), new(0.1f, 0.25f, 0.95f, 0.5f)];
            for (var i = 0; i < colors.Length; i++)
            {
                var material = App.CreateMaterial(colors[i]);
                (material.Roughness, material.AlphaMode) = (0.15f, AlphaMode.Blend);
                var pane = _glass.Add(new Node($"Pane {i + 1}", _pane, material));
                pane.Transform.Scale = new(1.6f, 1.2f, 0.03f);
                pane.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (i * 60 + 20) * System.MathF.PI / 180);
            }
        }
        else if (Scene.Rendering.Transparency == TransparencyMode.Sorted) Scene.Rendering.Transparency = TransparencyMode.WeightedBlended;
        else
        {
            Scene.Rendering.Transparency = TransparencyMode.Sorted;
            Scene.Root.Remove(_glass);
            _glass = null;
        }
    }

    /// <summary>Comma steps through the project's quality tiers, as the settings menu's Quality row does.</summary>
    private void UpdateQuality(bool down)
    {
        if (down && !_qualityWasDown)
        {
            var tiers = App.Quality.Tiers;
            for (var i = 0; i < tiers.Count; i++)
            {
                if (tiers[i] != App.Quality.Chosen) continue;
                App.Quality.Set(tiers[(i + 1) % tiers.Count].Name);
                break;
            }
        }
        _qualityWasDown = down;
    }

    // 8 hangs a dark wall over the scene, lit by 2D lights alone: a torch that sways behind two discs, whose shadows soften
    // with the distance, a spot light, a window the script painted, a freeform puddle and a glowing additive disc. The next press sharpens the
    // shadows and lets the scene's lights in; the third removes the wall.
    private void UpdateLights2D(bool down, float time)
    {
        var pressed = down && !_lights2DWereDown;
        _lights2DWereDown = down;
        if (_lights2D?.Find("Torch") is { } swaying) swaying.Transform.Position = new(0.35f * System.MathF.Sin(time), -0.1f, 0.2f);
        if (!pressed) return;
        if (_lights2D is null)
        {
            _spriteSheet ??= CutSheet();
            Scene.Rendering.SpriteLighting = SpriteLighting.Lights2DOnly;
            _lights2D = Scene.Root.Add(new Node("2D lights") { Transform = { Position = new(0, 2.4f, 0.6f) } });
            Add("Wall", default, new() { Sprite = new() { Region = "panel", PixelsPerUnit = 8, Mode = SpriteDrawMode.Tiled, Size = new(5, 2), Lit = true } });
            foreach (var x in new[] { -1f, 1 })
                Add($"Disc {x}", new(x, 0, 0.1f), new()
                {
                    Sprite = new() { Region = "disc", PixelsPerUnit = 24, Lit = true, OrderInLayer = 1 },
                    ShadowCaster2D = new(),
                });
            Add("Ember", new(0, 0.7f, 0.1f), new()
            {
                Sprite = new() { Region = "disc", PixelsPerUnit = 32, OrderInLayer = 1, Blend = SpriteBlend.Additive, Tint = new(0.6f, 0.15f, 0, 1), Emission = new(1.5f, 0.4f, 0) },
            });
            Add("Moonlight", default, new() { Light2D = new() { Type = Light2DType.Global, Color = new(0.3f, 0.4f, 0.8f), Intensity = 0.25f } });
            Add("Torch", default, new() { Light2D = new() { Color = new(1, 0.6f, 0.25f), Intensity = 2.5f, Radius = 2.6f, ShadowSoftness = 0.15f } });
            Add("Spot", new(-2.4f, 0.9f, 0.2f), new() { Light2D = new() { Type = Light2DType.Spot, Color = new(0.3f, 1, 0.5f), Intensity = 2, Radius = 3 } })
                .Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.6f);
            Add("Window", new(1.9f, 0.4f, 0.2f), new() { Light2D = new() { Type = Light2DType.Sprite, Region = "panel", PixelsPerUnit = 8, Intensity = 1.5f, CastShadows = false } });
            Add("Puddle", new(0, -0.8f, 0.2f), new()
            {
                Light2D = new() { Type = Light2DType.Freeform, Color = new(0.2f, 0.7f, 1), Radius = 0.25f, Points = [new(-0.8f, -0.1f), new(0, -0.05f), new(0.8f, -0.1f), new(0.6f, 0.1f), new(-0.6f, 0.1f)] },
            });
            App.GetLight2D(_lights2D.Find("Window")!)!.Cookie = _spriteSheet;
        }
        else if (App.GetLight2D(_lights2D.Find("Torch")!)! is { Settings.ShadowSoftness: > 0 } torch)
        {
            torch.Settings = torch.Settings with { ShadowSoftness = 0 };
            Scene.Rendering.SpriteLighting = SpriteLighting.SceneAndLights2D;
        }
        else
        {
            Scene.Root.Remove(_lights2D);
            _lights2D = null;
        }

        Node Add(string name, Vector3 position, NodeComponents components)
        {
            var node = _lights2D!.Add(new Node(name) { Components = components, Transform = { Position = position } });
            if (components.Sprite is not null) App.GetSprite(node)!.Texture = _spriteSheet;
            return node;
        }
    }

    private void UpdateDecals(bool down)
    {
        if (!down || _decalWasDown || Scene.Root.Find("Paint mark") is not { Components.Decal: { } look } paint)
        {
            _decalWasDown = down;
            return;
        }
        _decalWasDown = true;
        _decalStep = (_decalStep + 1) % 4;
        if (_decalStep == 1)
        {
            _spark ??= App.LoadTexture("spark.png");
            var impact = new DecalSettings { Tint = new Vector4(1, 0.8f, 0.3f, 1), Roughness = 0.2f, SortOrder = 1 };
            for (var i = 0; i < 6; i++)
            {
                var angle = i * System.MathF.Tau / 6;
                App.Decals.Spawn(new DecalMaterial(_spark), new Vector3(-0.4f + 1.1f * System.MathF.Cos(angle), 0, 3.1f + 0.8f * System.MathF.Sin(angle)),
                    Vector3.UnitY, new Vector3(0.7f, 0.7f, 0.3f), 30, impact);
            }
            App.GetDecal(paint)!.Material = new DecalMaterial(_spark, _checkerNormal ??= App.LoadTexture("checker-normal.png", srgb: false, normal: true));
        }
        else if (_decalStep == 2)
        {
            _paintLook = look;
            paint.Components = paint.Components with
            {
                Decal = look with { Tint = new Vector4(0.25f, 0.55f, 1, 1), Size = new Vector3(2.4f, 2.4f, 0.5f), Blend = 0.6f },
            };
        }
        else if (_decalStep == 3) Scene.DecalsEnabled = false;
        else
        {
            Scene.DecalsEnabled = true;
            App.Decals.Clear();
            App.GetDecal(paint)!.Material = null;
            if (_paintLook is not null) paint.Components = paint.Components with { Decal = _paintLook };
        }
        Log.Info($"Decal step {_decalStep}: {App.Decals.Count} impacts");
    }
}

/// <summary>Turns its sprite green when its 2D body first lands on something.</summary>
public sealed class LandingCrate : Behaviour
{
    public override void OnCollisionEnter(Collision collision)
    {
        var sprite = App.GetSprite(Node)!;
        sprite.Settings = sprite.Settings with { Tint = new(0.4f, 1, 0.4f, 1) };
    }
}
