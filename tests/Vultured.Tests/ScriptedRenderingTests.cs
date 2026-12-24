using System.Numerics;

namespace Vultured.Tests;

/// <summary>
/// Each settings group of <see cref="Scene.Rendering"/> changed by a behaviour, as a game script would, then checked
/// where the renderer reads it and after a save and load.
/// </summary>
public sealed class ScriptedRenderingTests
{
    private sealed class Script(Action<Scene> start, Action<Scene, Time>? update = null) : Behaviour
    {
        public override void Start() => start(Scene);
        public override void Update(Time time) => update?.Invoke(Scene, time);
    }

    private static Scene Run(Action<Scene> start, Action<Scene, Time>? update = null, int frames = 1)
    {
        var scene = new Scene();
        using var session = new ScriptSession(scene, null!, null!, null);
        session.Add(scene.Root, new Script(start, update));
        var time = new Time { FixedStep = 1f / 60f };
        for (var frame = 0; frame < frames; frame++)
        {
            time.Advance(1.0 / 60);
            session.Update(time);
        }
        return scene;
    }

    [Fact]
    public void Script_configures_shadow_budgets_and_quality()
    {
        var scene = Run(s =>
        {
            s.Rendering.PointShadowBudget = 2;
            s.Rendering.PointShadowDistance = 32;
            s.Rendering.SpotShadowBudget = 3;
            s.Rendering.SpotShadowDistance = 25;
            s.Rendering.SoftShadowQuality = SoftShadowQuality.High;
        });

        var settings = RoundTrip(scene).Rendering;
        Assert.Equal(2, settings.PointShadowBudget);
        Assert.Equal(32, settings.PointShadowDistance);
        Assert.Equal(3, settings.SpotShadowBudget);
        Assert.Equal(25, settings.SpotShadowDistance);
        Assert.Equal(SoftShadowQuality.High, settings.SoftShadowQuality);
        scene.Clear();
        Assert.Equal(LocalShadowMath.PointCapacity, scene.Rendering.PointShadowBudget);
        Assert.Equal(60, scene.Rendering.PointShadowDistance);
        Assert.Equal(LocalShadowMath.DefaultConeBudget, scene.Rendering.SpotShadowBudget);
        Assert.Equal(60, scene.Rendering.SpotShadowDistance);
        Assert.Equal(SoftShadowQuality.Medium, scene.Rendering.SoftShadowQuality);
    }

    [Fact]
    public void Script_chooses_neutral_tone_mapping()
    {
        var scene = Run(s => s.Rendering.PostProcessing.ToneMapping = ToneMapping.Neutral);
        Assert.Equal(1, Finish(scene).W);
        Assert.Equal(ToneMapping.Neutral, RoundTrip(scene).Rendering.PostProcessing.ToneMapping);
        scene.Clear();
        Assert.Equal(0, Finish(scene).W);

        static Vector4 Finish(Scene scene) => PostUniforms.Create(scene.Rendering.PostProcessing, 1, 0, 0).Finish;
    }

    [Fact]
    public void Script_chooses_an_AgX_look_and_a_volume_another()
    {
        var scene = Run(s =>
        {
            s.Rendering.PostProcessing.ToneMapping = ToneMapping.AgXPunchy;
            s.CreatePostVolume("Dream", new(10, 0, 0), new() { Shape = PostVolumeShape.Box, Size = new(2), ToneMapping = ToneMapping.AgXGolden });
        });
        Assert.Equal(ToneMapping.AgXPunchy, RoundTrip(scene).Rendering.PostProcessing.ToneMapping);
        var app = FluidTests.Services(scene);
        Assert.Equal(3, Curve(Vector3.Zero));
        Assert.Equal(4, Curve(new(10, 0, 0)));

        float Curve(Vector3 eye) => PostUniforms.Create(app.GetBlendedPost(eye).PostProcessing, 1, 0, 0).Finish.W;
    }

    /// <summary>The two players must show the same picture, so their shaders hold the same numbers.</summary>
    [Fact]
    public void Desktop_and_web_share_the_AgX_numbers()
    {
        var desktop = Numbers("src/Vultured/Shaders/tonemap.frag", "vec3 agx(");
        Assert.Equal(desktop, Numbers("src/Vultured.Web/wwwroot/mesh.wgsl", "fn agx("));
        Assert.Contains("0.842479062253094", desktop);

        static string[] Numbers(string file, string start)
        {
            var text = File.ReadAllText(Path.Combine(WebPlayerApiTests.RepositoryRoot(), file)).ReplaceLineEndings("\n");
            var from = text.IndexOf(start, StringComparison.Ordinal);
            var body = text[from..text.IndexOf("\n}", from, StringComparison.Ordinal)];
            return [.. System.Text.RegularExpressions.Regex.Matches(body, @"(?<![\w.])\d+\.\d+").Select(match => match.Value).Where(value => value is not "0.0" and not "1.0").Order()];
        }
    }

    [Fact]
    public void Script_configures_ray_effects_and_mirror_budget()
    {
        var grid = new ProbeGrid(new(1, 2, 3), 1.5f, 4, 5, 6);
        var scene = Run(s =>
        {
            var ray = s.Rendering.RayTracing;
            ray.BuildGeometry = true;
            ray.Shadows = true;
            ray.Reflections = true;
            ray.DiffuseGlobalIllumination = true;
            ray.DebugProbes = true;
            ray.Probes = grid;
            ray.Mask = 7;
            ray.SunRadius = 0.025f;
            ray.LocalLightRadius = 0.3f;
            ray.ReflectionRoughness = 0.45f;
            ray.ReflectionDistance = 70;
            ray.ProbeHysteresis = 0.8f;
            s.MirrorBudget = 2;
        });

        var copy = RoundTrip(scene);
        var ray = copy.Rendering.RayTracing;
        Assert.True(ray.BuildGeometry && ray.Shadows && ray.Reflections && ray.DiffuseGlobalIllumination && ray.DebugProbes);
        Assert.Equal(grid, ray.Probes);
        Assert.Equal(7, ray.Mask);
        Assert.Equal(0.025f, ray.SunRadius);
        Assert.Equal(0.3f, ray.LocalLightRadius);
        Assert.Equal(0.45f, ray.ReflectionRoughness);
        Assert.Equal(70, ray.ReflectionDistance);
        Assert.Equal(0.8f, ray.ProbeHysteresis);
        Assert.Equal(2, copy.MirrorBudget);
        scene.Clear();
        Assert.False(scene.Rendering.RayTracing.Shadows);
        Assert.Equal(3, scene.MirrorBudget);
    }

    private static Scene RoundTrip(Scene scene) => SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);

    [Fact]
    public void Script_drives_exposure_lens_and_motion_blur()
    {
        var scene = Run(s =>
        {
            s.Rendering.Exposure = 1.3f;
            s.Rendering.BloomStrength = 0.2f;
            s.Rendering.GodRayStrength = 0;
            s.Rendering.LensFlareStrength = 0.7f;
            var post = s.Rendering.PostProcessing;
            post.DepthOfField = true;
            post.FocusDistance = 3;
            post.Aperture = 1.4f;
            post.FocalLength = 85;
            post.MotionBlur = true;
            post.ShutterAngle = 270;
            post.Vignette = 0.4f;
            post.Fxaa = false;
        });

        var post = scene.Rendering.PostProcessing;
        Assert.True(LensEffects.NeedsDof(post, scene.MainCamera));
        Assert.True(LensEffects.NeedsMotion(post));
        Assert.Equal(270f / 720f, PostProcessMath.ExposureParameters(post, PostProcessMath.MotionReferenceSeconds).X);
        Assert.Equal(new Vector2(3, 0.085f), new Vector2(PostProcessMath.Lens(post, 720).X, PostProcessMath.Lens(post, 720).Y));

        var loaded = RoundTrip(scene).Rendering;
        Assert.Equal(post, loaded.PostProcessing);
        Assert.Equal((1.3f, 0.2f, 0f, 0.7f), (loaded.Exposure, loaded.BloomStrength, loaded.GodRayStrength, loaded.LensFlareStrength));
    }

    [Fact]
    public void Script_toggles_fog_and_replaces_its_volumes()
    {
        uint initialVersion = 0;
        var scene = Run(s =>
        {
            initialVersion = s.Rendering.Fog.HistoryVersion;
            s.Rendering.Fog.Density = 0.05f;
            s.Rendering.Fog.Albedo = new Vector3(0.8f, 0.7f, 0.6f);
            s.Rendering.Fog.SetVolumes([FogVolume.Box(new(0, 1, 0), new(2, 1, 3), 0.02f), FogVolume.Sphere(new(4, 1, 0), 1.5f, 0.1f)]);
        }, (s, _) => s.Rendering.Fog.Enabled = !s.Rendering.Fog.Enabled, frames: 3);

        var fog = scene.Rendering.Fog;
        Assert.True(fog.Enabled);
        Assert.Equal(2, fog.Volumes.Length);
        Assert.NotEqual(initialVersion, fog.HistoryVersion);

        var loaded = RoundTrip(scene).Rendering.Fog;
        Assert.True(loaded.Enabled);
        Assert.Equal(0.05f, loaded.Density);
        Assert.Equal(fog.Albedo, loaded.Albedo);
        Assert.Equal(fog.Volumes.ToArray(), loaded.Volumes.ToArray());
    }

    [Fact]
    public void Script_clears_fog_inside_a_volume_and_changes_it_at_runtime()
    {
        var room = new Vector3(0, 1.5f, -3);
        var frame = 0;
        var scene = Run(s =>
        {
            s.Rendering.Fog.Enabled = true;
            s.Rendering.Fog.Density = 0.1f;
            s.Rendering.Fog.HeightFalloff = 0;
            s.Rendering.Fog.SetVolumes([FogVolume.Box(new(0, 1, 0), new(10), 0.05f), FogVolume.ClearBox(room, new(2, 1.5f, 2), 0.95f)]);
        }, (s, _) =>
        {
            // On the second frame the script reads the clear volume back and lets more fog drift in.
            if (++frame != 2) return;
            var volumes = s.Rendering.Fog.Volumes.ToArray();
            var index = Array.FindIndex(volumes, volume => volume.Blend == FogVolumeBlend.Clear);
            volumes[index] = volumes[index].With(volumes[index].Center, volumes[index].HalfExtents, 0.6f);
            s.Rendering.Fog.SetVolumes(volumes);
        }, frames: 3);

        var fog = scene.Rendering.Fog;
        var outside = FogMath.LocalDensity(fog, FogMath.Density(fog, null), room + new Vector3(0, 0, 5));
        var inside = FogMath.LocalDensity(fog, FogMath.Density(fog, null), room);
        Assert.Equal(0.15f, outside, 5);
        Assert.Equal(0.15f * 0.4f, inside, 5);

        var loaded = RoundTrip(scene).Rendering.Fog;
        Assert.Equal(fog.Volumes.ToArray(), loaded.Volumes.ToArray());
        Assert.Equal(FogVolumeBlend.Clear, loaded.Volumes[1].Blend);
        Assert.Equal(inside, FogMath.LocalDensity(loaded, FogMath.Density(loaded, null), room), 6);
    }

    [Fact]
    public void Script_enables_occlusion_and_reflections()
    {
        var scene = Run(s =>
        {
            s.Rendering.ScreenSpace.AmbientOcclusion = true;
            s.Rendering.ScreenSpace.Reflections = true;
            s.Rendering.ScreenSpace.OcclusionRadius = 3;
            s.Rendering.ScreenSpace.ReflectionDistance = 500; // Clamped by the renderer.
        });

        var screen = scene.Rendering.ScreenSpace;
        Assert.Equal(new Vector4(3, 100, 0.18f, 1), screen.Parameters);

        var loaded = RoundTrip(scene).Rendering.ScreenSpace;
        Assert.True(loaded.AmbientOcclusion && loaded.Reflections);
        Assert.Equal(screen.Parameters, loaded.Parameters);
    }

    [Fact]
    public void Script_switches_on_outlines()
    {
        var scene = Run(s =>
        {
            s.Rendering.Outlines.InvertedHull = true;
            s.Rendering.Outlines.ScreenSpace = true;
            s.Rendering.Outlines.Thickness = 3;
            s.Rendering.Outlines.Color = new Vector4(0.1f, 0.2f, 0.3f, 1);
        });

        var outlines = scene.Rendering.Outlines;
        Assert.True(outlines.HasScreenPass);
        Assert.Equal(3, outlines.Parameters.X);

        var loaded = RoundTrip(scene).Rendering.Outlines;
        Assert.True(loaded.InvertedHull && loaded.HasScreenPass);
        Assert.Equal(outlines.Color, loaded.Color);
        Assert.Equal(outlines.Parameters, loaded.Parameters);
    }

    [Fact]
    public void Script_sets_time_of_day_clouds_and_sky()
    {
        var scene = Run(s =>
        {
            s.Rendering.TimeOfDay = new TimeOfDay { Hour = 6, Latitude = 40, Speed = 0.5, Date = new DateOnly(2026, 6, 21) };
            s.Rendering.SkyboxKey = "sky.hdr";
            s.Rendering.SubsurfaceRadius = 0.1f;
            s.Rendering.WorldTextFogDensity = 0.02f;
        }, (s, _) => s.Lighting = s.Lighting with { CloudCoverage = 0.8f });

        var clock = scene.Rendering.TimeOfDay!;
        Assert.InRange(clock.Evaluate().Sun.Y, -0.2f, 0.3f); // Around sunrise.
        Assert.Equal(0.8f, scene.Lighting.CloudCoverage);

        var loaded = RoundTrip(scene);
        var copy = loaded.Rendering.TimeOfDay!;
        Assert.Equal((clock.Hour, clock.Date, clock.Latitude, clock.Speed), (copy.Hour, copy.Date, copy.Latitude, copy.Speed));
        Assert.Equal(clock.SunDirection, copy.SunDirection);
        Assert.Equal("sky.hdr", loaded.Rendering.SkyboxKey);
        Assert.Null(loaded.Rendering.Skybox);
        Assert.Equal(0.1f, loaded.Rendering.SubsurfaceRadius);
        Assert.Equal(0.02f, loaded.Rendering.WorldTextFogDensity);
        Assert.Equal(0.8f, loaded.Lighting.CloudCoverage);
    }

    [Fact]
    public void Script_adds_a_view_lights_weather_and_ocean()
    {
        var scene = Run(s =>
        {
            s.Views.Add(new View(s.MainCamera) { Viewport = new ViewportRect(0, 0, 0.5f, 1) });
            s.Views.Add(new View(new Camera()) { Viewport = new ViewportRect(0.5f, 0, 0.5f, 1) });
            s.CreatePointLight("Lamp", new(0, 2, 0), new PointLightSettings { Color = new(4, 3, 2), Range = 6 });
            s.Weather = new WeatherSystem(WeatherPreset.Clear);
            s.Root.Add(new Node("Ocean") { Components = new() { Water = new() { Shape = WaterShape.Infinite, Waves = WaterWaves.Ocean, Preset = WaterPreset.Stylized } } });
        }, (s, _) => s.Weather!.SetPreset(WeatherPreset.Snow, 0));

        Assert.Equal(2, scene.Views.Count);
        Assert.Equal(WeatherPreset.Snow, scene.Weather!.Preset);

        var loaded = RoundTrip(scene);
        Assert.Equal(scene.Root.Find("Lamp")!.Components, loaded.Root.Find("Lamp")!.Components);
        Assert.Equal(WeatherPreset.Snow, loaded.Weather!.Preset);
        Assert.Equal(scene.Root.Find("Ocean")!.Components, loaded.Root.Find("Ocean")!.Components);
    }

    [Fact]
    public void Clearing_the_scene_restores_default_rendering()
    {
        var scene = Run(s =>
        {
            s.Rendering.Fog.Enabled = true;
            s.Rendering.ScreenSpace.Reflections = true;
            s.Rendering.Exposure = 2;
            s.LightUiTheme = true;
        });

        scene.Clear();

        Assert.False(scene.Rendering.Fog.Enabled);
        Assert.False(scene.Rendering.ScreenSpace.Reflections);
        Assert.Equal(new SceneRendering().Exposure, scene.Rendering.Exposure);
        Assert.False(scene.LightUiTheme);
        Assert.Empty(scene.Rendering.CustomPostProcessing);
    }
}
