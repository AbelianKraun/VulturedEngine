using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Vultured;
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
    private ParticleEmitter? _fountain;
#if VULTURED_BROWSER
    private bool _mouseWasDown;
#endif
    private Task? _sceneChange;

    public override void Start()
    {
        _replaceWasDown = Input.Keyboards[0].IsKeyPressed(Key.R);
    }

    public override void Update(Vultured.Time time)
    {
        var keyboard = Input.Keyboards[0];
        var mouse = Input.Mice[0];
        var mouseDown = mouse.IsButtonPressed(MouseButton.Left);
        var speed = mouseDown ? 2.4f : 0.75f;
#if VULTURED_BROWSER
        if (mouseDown && !_mouseWasDown)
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

        // Scripts add their own particle emitters to Scene.Emitters: E starts a fountain over the sphere with a burst,
        // and removes it on the next press. While it runs, the script sways its jet.
        var emitterDown = keyboard.IsKeyPressed(Key.E);
        if (emitterDown && !_emitterWasDown)
        {
            if (_fountain is null)
            {
                _fountain = new ParticleEmitter(600, seed: 11)
                {
                    Position = new Vector3(0.95f, 1.2f, -0.2f), Rate = 90, LifetimeMin = 0.8f, LifetimeMax = 1.3f,
                    ConeAngle = 0.15f, SpeedMin = 3, SpeedMax = 3.6f, StartSize = 0.09f, EndSize = 0.03f,
                    StartColor = new Vector4(0.4f, 1.6f, 3.2f, 1), EndColor = new Vector4(0.1f, 0.3f, 1, 0),
                    Blend = ParticleBlend.Additive,
                };
                _fountain.Burst(120);
                Scene.Emitters.Add(_fountain);
            }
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
        }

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

        // Canvas2D draws over the scene on desktop and in the browser alike.
        const string help = "Click  pick     L  light     F  fog     G  grade     T  rain     P  puddle     O  occlusion     N  sign     C  clouds     E  emitter     A  accent     R  reload     Space  beep";
        var canvas = App.Canvas;
        var size = canvas.MeasureText(help, 16);
        var at = new Vector2(16, canvas.Size.Y - size.Y - 14);
        canvas.DrawRect(at - new Vector2(8, 5), size + new Vector2(16, 10), new Vector4(0.02f, 0.03f, 0.05f, 0.7f));
        canvas.DrawText(help, at, 16, new Vector4(0.9f, 0.93f, 0.97f, 1));
    }
}

