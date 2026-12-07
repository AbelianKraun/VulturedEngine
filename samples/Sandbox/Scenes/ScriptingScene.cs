using System.Numerics;
using Vultured;
using Vultured.Physics;
using Silk.NET.Input;

/// <summary>
/// Everything in this scene comes from <see cref="Behaviour"/> scripts run by a <see cref="SceneRuntime"/>, the way a
/// game built in the editor runs: the scene itself only attaches one script per node. Each script reaches Vultured
/// through <see cref="Behaviour.Scene"/> and <see cref="Behaviour.App"/>, never through the renderer.
/// </summary>
internal sealed class ScriptingScene : DemoScene
{
    private SceneRuntime? _runtime;

    public override string Name => "scripting";
    public override string Description => "Contenuto creato solo da script Behaviour: seconda vista, cielo, effetti, luci e corpi, meteo e oceano.";

    protected override void OnLoad()
    {
        _runtime = new SceneRuntime(App, Scene);
        var game = _runtime.App;
        game.AddBehaviour<SecondViewScript>(Scene.Root.Add(new Node("Second view")));
        game.AddBehaviour<SkyClockScript>(Scene.Root.Add(new Node("Sky clock")));
        game.AddBehaviour<EffectsScript>(Scene.Root.Add(new Node("Effects")));
        game.AddBehaviour<SpawnerScript>(Scene.Root.Add(new Node("Spawner")));
        game.AddBehaviour<WeatherOceanScript>(Scene.Root.Add(new Node("Weather and ocean")));
        game.AddBehaviour<HintScript>(Scene.Root.Add(new Node("Hint")));
    }

    public override void Update(float deltaSeconds) => _runtime!.Update(Time);

    protected override void OnUnload() => _runtime?.Dispose();
}

/// <summary>A behaviour that reacts to a key once per press.</summary>
internal abstract class KeyScript : Behaviour
{
    private readonly HashSet<Key> _held = [];

    protected bool Pressed(Key key)
    {
        if (Input.Keyboards.Count > 0 && Input.Keyboards[0].IsKeyPressed(key)) return _held.Add(key);
        _held.Remove(key);
        return false;
    }
}

/// <summary>Places the main camera and adds a picture-in-picture view from a camera orbiting the island.</summary>
internal sealed class SecondViewScript : Behaviour
{
    private readonly Camera _orbit = new() { FieldOfView = 0.9f, Far = 600 };

    public override void Start()
    {
        Scene.MainCamera.Position = new Vector3(8.5f, 3.6f, 10.5f);
        Scene.MainCamera.Far = 600;
        Scene.MainCamera.LookAt(new Vector3(0, 0.8f, 0));
        Scene.Views.Add(new View(Scene.MainCamera));
        Scene.Views.Add(new View(_orbit) { Viewport = new ViewportRect(0.66f, 0.04f, 0.31f, 0.31f), Order = 1 });
    }

    public override void Update(Time time)
    {
        var angle = 2.2f + (float)time.Total * 0.25f;
        _orbit.Position = new Vector3(MathF.Sin(angle) * 12, 7, MathF.Cos(angle) * 12);
        _orbit.LookAt(new Vector3(0, 0.6f, 0));
    }
}

/// <summary>Drives the physical sky clock and lets the cloud cover breathe. T speeds the clock up.</summary>
internal sealed class SkyClockScript : KeyScript
{
    public override void Start() =>
        Scene.Rendering.TimeOfDay = new TimeOfDay { Date = new DateOnly(2026, 7, 10), Hour = 16.8, Latitude = 41, Speed = 0.04 };

    public override void Update(Time time)
    {
        var clock = Scene.Rendering.TimeOfDay!;
        if (Pressed(Key.T)) clock.Speed = clock.Speed > 0.1 ? 0.04 : 0.6;
        var t = (float)time.Total;
        Scene.Lighting = Scene.Lighting with { CloudCoverage = 0.38f + 0.18f * MathF.Sin(t * 0.5f), WindVelocity = new(6, 2) };
    }
}

/// <summary>Volumetric fog, SSR, depth of field and a CRT custom pass, each toggled by a key.</summary>
internal sealed class EffectsScript : KeyScript
{
    private CustomPostPass _crt = null!;

    public override void Start()
    {
        var rendering = Scene.Rendering;
        rendering.Fog.Enabled = true;
        rendering.Fog.Density = 0.012f;
        rendering.Fog.HeightFalloff = 0.35f;
        rendering.Fog.SetVolumes([FogVolume.Box(new(0, 1, -5), new(9, 1.5f, 3), 0.03f)]);
        rendering.ScreenSpace.Reflections = true;
        rendering.ScreenSpace.AmbientOcclusion = true;
        rendering.PostProcessing.FocusDistance = 13;
        rendering.PostProcessing.Aperture = 2;
        _crt = App.CreateCustomPostPass(Path.Combine(AppContext.BaseDirectory, "Assets", "Shaders", "crt.glsl"),
            [new("strength", ShaderParameterType.Float)]);
        _crt.Parameters.SetFloat("strength", 0.21f);
        _crt.Enabled = false;
        rendering.CustomPostProcessing.Add(_crt);
    }

    public override void Update(Time time)
    {
        var rendering = Scene.Rendering;
        if (Pressed(Key.F)) rendering.Fog.Enabled = !rendering.Fog.Enabled;
        if (Pressed(Key.R)) rendering.ScreenSpace.Reflections = !rendering.ScreenSpace.Reflections;
        if (Pressed(Key.G)) rendering.ScreenSpace.AmbientOcclusion = !rendering.ScreenSpace.AmbientOcclusion;
        if (Pressed(Key.D)) rendering.PostProcessing.DepthOfField = !rendering.PostProcessing.DepthOfField;
        if (Pressed(Key.C)) _crt.Enabled = !_crt.Enabled;
    }
}

/// <summary>Builds the island, then drops glowing bodies that each carry a point light. Space drops another.</summary>
internal sealed class SpawnerScript : KeyScript
{
    private const int MaxBodies = 24;
    private readonly List<(Node Node, PhysicsBody? Body, Node Light)> _bodies = [];
    private PhysicsWorld? _world;
    private Mesh _sphere = null!, _cube = null!;

    public override void Start()
    {
        _sphere = App.Own(Mesh.Create(App.Graphics, MeshData.Sphere()));
        _cube = App.Own(Mesh.Create(App.Graphics, MeshData.Cube()));
        var island = Scene.Root.Add(new Node("Island", _cube, App.CreateMaterial(new(0.46f, 0.42f, 0.34f, 1))));
        island.Transform.Position = new Vector3(0, 0, 0);
        island.Transform.Scale = new Vector3(14, 0.6f, 14);
        island.MeshRenderer!.Material!.Roughness = 0.35f;
        var pillar = Scene.Root.Add(new Node("Pillar", _cube, App.CreateMaterial(new(0.2f, 0.24f, 0.3f, 1))));
        pillar.Transform.Position = new Vector3(-2.5f, 1.8f, -4);
        pillar.Transform.Scale = new Vector3(1.2f, 3, 1.2f);
        try
        {
            _world = App.Physics;
            _world.CreateStatic(new ColliderShape.Box(island.Transform.Scale), island.Transform.Position);
            _world.CreateStatic(new ColliderShape.Box(pillar.Transform.Scale), pillar.Transform.Position);
        }
        catch (PhysicsUnavailableException error)
        {
            Log.Warning($"Physics disabled. {error.Message}");
        }
        for (var i = 0; i < 6; i++)
        {
            var angle = i * MathF.Tau / 6;
            Spawn(new Vector3(MathF.Cos(angle) * 2.6f, 2.5f + i * 0.9f, MathF.Sin(angle) * 2.6f), i);
        }
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.Space) && _bodies.Count < MaxBodies)
            Spawn(new Vector3(0.3f * (_bodies.Count % 5) - 0.6f, 6, 0.2f * (_bodies.Count % 3)), _bodies.Count);
        foreach (var (node, body, light) in _bodies)
        {
            if (body is null || body.IsDestroyed) continue;
            body.GetInterpolatedPose(_world!.Alpha, out var position, out var rotation);
            node.Transform.Position = position;
            node.Transform.Rotation = rotation;
            light.Transform.Position = position + new Vector3(0, 0.6f, 0);
        }
    }

    private void Spawn(Vector3 position, int index)
    {
        var color = SharedAssets.HueToRgb(index * 0.17f % 1);
        var sphere = index % 2 == 0;
        var material = App.CreateMaterial(new Vector4(color * 0.6f + new Vector3(0.1f), 1));
        material.Roughness = 0.3f;
        material.EmissiveColor = color * 0.8f;
        var size = sphere ? 0.7f : 0.6f;
        var node = Scene.Root.Add(new Node(sphere ? "Glowing sphere" : "Glowing crate", sphere ? _sphere : _cube, material));
        node.Transform.Position = position;
        node.Transform.Scale = new Vector3(size);
        var body = _world?.CreateDynamic(sphere ? new ColliderShape.Sphere(size / 2) : new ColliderShape.Box(new Vector3(size)), position,
            Quaternion.CreateFromYawPitchRoll(index * 0.7f, index * 0.3f, 0));
        _bodies.Add((node, body, Scene.CreatePointLight("Body light", position, new() { Color = color * 5, Range = 4.5f })));
    }
}

/// <summary>Starts clear with a Gerstner ocean, then brings in rain. 1–4 pick the weather, O cycles the ocean preset.</summary>
internal sealed class WeatherOceanScript : KeyScript
{
    private bool _rainStarted;

    public override void Start()
    {
        Scene.Weather = new WeatherSystem(WeatherPreset.Clear, seed: 7);
        var ocean = Scene.Root.Add(new Node("Ocean")
        {
            Components = new()
            {
                Water = new WaterSettings
                {
                    Shape = WaterShape.Infinite, Size = new(64, 64), Waves = WaterWaves.Ocean, Preset = WaterPreset.Gerstner, WindSpeed = 9,
                },
            },
        });
        ocean.Transform.Position = new(0, -0.1f, 0);
    }

    public override void Update(Time time)
    {
        var weather = Scene.Weather!;
        if (!_rainStarted && time.Total > 2)
        {
            weather.SetPreset(WeatherPreset.Rain, transitionSeconds: 2);
            _rainStarted = true;
        }
        if (Pressed(Key.Number1)) weather.SetPreset(WeatherPreset.Clear);
        if (Pressed(Key.Number2)) weather.SetPreset(WeatherPreset.Rain);
        if (Pressed(Key.Number3)) weather.SetPreset(WeatherPreset.Snow);
        if (Pressed(Key.Number4)) weather.SetPreset(WeatherPreset.Storm);
        if (Pressed(Key.O) && App.GetWater(Scene.Root.Find("Ocean")!) is { } ocean)
            ocean.Settings = ocean.Settings with { Preset = (WaterPreset)(((int)ocean.Settings.Preset + 1) % Enum.GetValues<WaterPreset>().Length) };
    }
}

/// <summary>Draws the key hint with <see cref="AppServices.Canvas"/> from the state the other scripts changed.</summary>
internal sealed class HintScript : Behaviour
{
    public override void Update(Time time)
    {
        var rendering = Scene.Rendering;
        static string On(bool value) => value ? "ON" : "OFF";
        var crt = rendering.CustomPostProcessing.Count > 0 && rendering.CustomPostProcessing[0].Enabled;
        var text = $"F  Nebbia {On(rendering.Fog.Enabled)}   R  SSR {On(rendering.ScreenSpace.Reflections)}   " +
            $"G  GTAO {On(rendering.ScreenSpace.AmbientOcclusion)}   D  DOF {On(rendering.PostProcessing.DepthOfField)}   " +
            $"C  CRT {On(crt)}   T  Tempo   Spazio  Corpo   1-4  {Scene.Weather?.Preset}   O  {(Scene.Root.Find("Ocean") is { } ocean ? App.GetWater(ocean)?.Settings.Preset : null)}";
        var canvas = App.Canvas;
        var size = canvas.MeasureText(text, 17);
        var position = new Vector2(18, canvas.Size.Y - size.Y - 16);
        canvas.DrawRect(position - new Vector2(8, 5), size + new Vector2(16, 10), new(0.035f, 0.055f, 0.08f, 0.88f));
        canvas.DrawText(text, position, 17, new(0.95f, 0.98f, 1, 1));
    }
}
