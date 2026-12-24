using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>Post volumes, automatic exposure and colour tables, changed from scripts and read back as numbers.</summary>
public sealed class PostVolumeTests
{
    /// <summary>The example script: a cellar that darkens the picture around it, fades, and goes away.</summary>
    private sealed class Cellar : Behaviour
    {
        public PostVolume Volume = null!;

        public override void Start()
        {
            var node = Scene.CreatePostVolume("Cellar", new(10, 0, 0), new()
            {
                Shape = PostVolumeShape.Box, Size = new(4, 4, 4), BlendDistance = 2, Priority = 1,
                Exposure = 0.5f, Saturation = 0.2f, Lift = new(0, 0, 0.1f), ToneMapping = ToneMapping.Neutral, AutoExposure = true,
            });
            Volume = App.GetPostVolume(node)!;
        }

        public void Fade(float weight) => Volume.Settings = Volume.Settings with { Weight = weight, Contrast = 2 };
        public void Remove() => Volume.Node.Components = Volume.Node.Components! with { PostVolume = null };
    }

    private static (Scene Scene, AppServices App) Stage()
    {
        var scene = new Scene();
        return (scene, FluidTests.Services(scene));
    }

    [Fact]
    public void A_script_changes_what_a_camera_in_its_volume_draws_with()
    {
        var (scene, app) = Stage();
        scene.Rendering.Exposure = 1.5f;
        using var scripts = new ScriptSession(scene, null!, app, null);
        var cellar = scripts.Add(scene.Root, new Cellar());

        // Outside, half way through the 2 m of blending, and inside. The main camera is the default place.
        scene.MainCamera.Position = new(5, 0, 0);
        Assert.Equal(1.5f, app.GetBlendedPost().Exposure);
        scene.MainCamera.Position = new(7, 0, 0);
        var edge = app.GetBlendedPost();
        Assert.Equal(0.5f, cellar.Volume.WeightAt(scene.MainCamera.Position), 5);
        Assert.Equal(1, edge.Exposure, 5);
        Assert.Equal(0.6f, edge.PostProcessing.Saturation, 5);
        Assert.Equal(0.05f, edge.PostProcessing.Lift.Z, 5);
        // Choices change at half weight.
        Assert.Equal((ToneMapping.Neutral, true), (edge.PostProcessing.ToneMapping, edge.PostProcessing.AutoExposure));
        var before = app.GetBlendedPost(new(6.98f, 0, 0)).PostProcessing;
        Assert.Equal((ToneMapping.Aces, false), (before.ToneMapping, before.AutoExposure));
        var inside = app.GetBlendedPost(new(10, 1, 1));
        Assert.Equal((0.5f, 0.2f), (inside.Exposure, inside.PostProcessing.Saturation));
        // Without an override the scene's value stays, also when the scene changes it.
        scene.Rendering.PostProcessing.Contrast = 1.2f;
        Assert.Equal(1.2f, app.GetBlendedPost(new(10, 0, 0)).PostProcessing.Contrast);

        cellar.Fade(0.25f);
        var faded = app.GetBlendedPost(new(10, 0, 0));
        Assert.Equal(1.25f, faded.Exposure, 5);
        Assert.Equal(1.4f, faded.PostProcessing.Contrast, 5);
        // The scene's own settings are never written.
        Assert.Equal((1.5f, 1f), (scene.Rendering.Exposure, scene.Rendering.PostProcessing.Saturation));

        cellar.Volume.Node.Visible = false;
        Assert.Equal(1.5f, app.GetBlendedPost(new(10, 0, 0)).Exposure);
        cellar.Volume.Node.Visible = true;
        cellar.Remove();
        Assert.Null(app.GetPostVolume(cellar.Volume.Node));
        Assert.Equal(1.5f, app.GetBlendedPost(new(10, 0, 0)).Exposure);
    }

    [Fact]
    public void Without_a_volume_at_the_camera_the_scene_settings_pass_through_untouched()
    {
        var scene = new Scene();
        scene.CreatePostVolume("Far", new(100, 0, 0), new() { Shape = PostVolumeShape.Sphere, Exposure = 3, FogDensity = 1 });
        var blended = new PostVolumes().Refresh([scene]).Blend(scene.Rendering, default);
        Assert.Same(scene.Rendering.PostProcessing, blended.PostProcessing);
        Assert.Same(scene.Rendering.Fog, blended.Fog);
        Assert.Null(blended.Lut);
    }

    [Fact]
    public void Volumes_blend_by_priority_and_then_in_hierarchy_order_across_loaded_scenes()
    {
        var (scene, app) = Stage();
        scene.CreatePostVolume("Last", default, new() { Priority = 5, Weight = 0.5f, Vignette = 1 });
        scene.CreatePostVolume("First", default, new() { Priority = -1, Vignette = 0.4f, FilmGrain = 0.3f });
        scene.CreatePostVolume("Second", default, new() { Priority = -1, Vignette = 0.2f });
        Assert.Equal(0.6f, app.GetBlendedPost().PostProcessing.Vignette, 5);
        Assert.Equal(0.3f, app.GetBlendedPost().PostProcessing.FilmGrain, 5);

        // A volume of an additive scene joins the active scene's.
        var added = new Scene();
        added.CreatePostVolume("Added", default, new() { Priority = 9, Vignette = 0 });
        added.LoadedWith = scene.LoadedWith = [scene, added];
        Assert.Equal(0, app.GetBlendedPost().PostProcessing.Vignette);
        Assert.Equal(0, FluidTests.Services(added).GetBlendedPost().PostProcessing.Vignette);
    }

    [Fact]
    public void The_shape_follows_the_node_and_the_blend_distance_stays_in_metres()
    {
        var (scene, app) = Stage();
        var node = scene.CreatePostVolume("Room", new(0, 0, 0), new() { Shape = PostVolumeShape.Box, Size = new(2, 2, 6), BlendDistance = 2, Vignette = 1 });
        var volume = app.GetPostVolume(node)!;
        Assert.Equal(0.5f, volume.WeightAt(new(0, 0, 4)), 5);
        node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        Assert.Equal(0, volume.WeightAt(new(0, 0, 4)));
        Assert.Equal(0.5f, volume.WeightAt(new(4, 0, 0)), 4);
        node.Transform.Scale = new(2);
        Assert.Equal(0.5f, volume.WeightAt(new(7, 0, 0)), 4);
        // Past a corner the distance is to the corner.
        Assert.Equal(1 - MathF.Sqrt(2) / 2, volume.WeightAt(new(7, 3, 0)), 4);

        volume.Settings = volume.Settings with { Shape = PostVolumeShape.Sphere, Radius = 1.5f, BlendDistance = 0 };
        Assert.Equal((1f, 0f), (volume.WeightAt(new(0, 2.99f, 0)), volume.WeightAt(new(0, 3.01f, 0))));
        volume.Settings = volume.Settings with { Shape = PostVolumeShape.Global, Weight = 0.3f };
        Assert.Equal(0.3f, volume.WeightAt(new(1000, 0, 0)));

        // A flattened node has no inside.
        volume.Settings = volume.Settings with { Shape = PostVolumeShape.Box };
        node.Transform.Scale = new(1, 0, 1);
        Assert.Equal(0, volume.WeightAt(default));
    }

    [Fact]
    public void Transparency_and_fog_beams_change_at_half_the_weight()
    {
        var (scene, app) = Stage();
        scene.Rendering.Fog.Enabled = true;
        var node = scene.CreatePostVolume("Greenhouse", default, new() { Weight = 0.4f, Transparency = TransparencyMode.WeightedBlended, FogBeams = FogBeamQuality.High });
        Assert.Equal((TransparencyMode.Sorted, FogBeamQuality.Medium, FogBeamQuality.Medium), Now());
        var volume = app.GetPostVolume(node)!;
        volume.Settings = volume.Settings with { Weight = 0.5f };
        Assert.Equal((TransparencyMode.WeightedBlended, FogBeamQuality.High, FogBeamQuality.High), Now());
        // The scene keeps what it says, and the rest of its fog holds.
        Assert.Equal((TransparencyMode.Sorted, FogBeamQuality.Medium), (scene.Rendering.Transparency, scene.Rendering.Fog.BeamQuality));
        Assert.Equal((true, scene.Rendering.Fog.Density), (app.GetBlendedPost().Fog.Enabled, app.GetBlendedPost().FogDensity));
        Assert.Throws<ArgumentException>(() => volume.Settings = new() { Transparency = (TransparencyMode)7 });

        (TransparencyMode, FogBeamQuality, FogBeamQuality) Now() => app.GetBlendedPost() is var look ? (look.Transparency, look.FogBeams, look.Fog.BeamQuality) : default;
    }

    [Fact]
    public void Fog_blends_from_none_when_the_scene_has_it_off()
    {
        var (scene, app) = Stage();
        scene.Rendering.Fog.Enabled = false;
        scene.Rendering.Fog.Density = 0.8f;
        scene.Rendering.Fog.SetVolumes([new()]);
        scene.CreatePostVolume("Haze", default, new() { Weight = 0.25f, FogDensity = 0.4f, FogColor = Vector3.Zero });
        var blended = app.GetBlendedPost();
        Assert.Equal(0.1f, blended.FogDensity, 5);
        Assert.Equal(scene.Rendering.Fog.Albedo.X * 0.75f, blended.FogColor.X, 5);
        Assert.Equal((true, 0.1f), (blended.Fog.Enabled, blended.Fog.Density));
        Assert.Equal(1, blended.Fog.Volumes.Length);
        Assert.Equal((false, 0.8f), (scene.Rendering.Fog.Enabled, scene.Rendering.Fog.Density));
    }

    [Fact]
    public void Colour_tables_fade_in_from_none_and_cross_through_the_plain_picture()
    {
        var (scene, app) = Stage();
        Texture sepia = new DynamicTexture(256, 16), teal = new DynamicTexture(256, 16);
        scene.ResolveSceneTexture = (key, _) => key == "sepia.png" ? sepia : null;
        var node = scene.CreatePostVolume("Grade", default, new() { Weight = 0.25f, Lut = "sepia.png", LutStrength = 0.8f });
        var volume = app.GetPostVolume(node)!;
        Check(sepia, 0.2f, "sepia.png");

        // The script's table replaces the key; over a scene table it takes turns with it.
        volume.LutTexture = teal;
        scene.Rendering.PostProcessing.Lut = "sepia.png";
        Check(sepia, 0.5f, "sepia.png");
        volume.Settings = volume.Settings with { Weight = 0.75f };
        Check(teal, 0.4f, null);
        // An empty key takes the scene's away.
        volume.LutTexture = null;
        volume.Settings = volume.Settings with { Lut = "" };
        Check(sepia, 0.25f, "sepia.png");

        void Check(Texture texture, float strength, string? key)
        {
            var blended = app.GetBlendedPost();
            Assert.Same(texture, blended.Lut);
            Assert.Equal(strength, blended.PostProcessing.LutStrength, 5);
            Assert.Equal(key, blended.PostProcessing.Lut);
        }
    }

    /// <summary>A table that a script assigns weighs its strength once, as one named by its key does.</summary>
    [Theory]
    [InlineData(0.25f, 0.2f)]
    [InlineData(0.5f, 0.4f)]
    [InlineData(1, 0.8f)]
    public void A_scripts_table_fades_in_by_the_volumes_strength(float weight, float strength)
    {
        var (scene, app) = Stage();
        var node = scene.CreatePostVolume("Grade", default, new() { Weight = weight, LutStrength = 0.8f });
        app.GetPostVolume(node)!.LutTexture = new DynamicTexture(256, 16);
        Assert.Equal(strength, app.GetBlendedPost().PostProcessing.LutStrength, 5);
    }

    [Fact]
    public void The_blend_a_script_reads_is_a_copy_outside_the_volumes_too()
    {
        var (scene, app) = Stage();
        app.GetBlendedPost().PostProcessing.Saturation = 0;
        Assert.Equal(1, scene.Rendering.PostProcessing.Saturation);
    }

    [Fact]
    public void An_image_that_is_no_colour_table_is_refused_or_reported_once()
    {
        var (scene, app) = Stage();
        List<string> warnings = [];
        void Listen(LogLevel level, string message, LogContext context) { if (message.Contains("300x7", StringComparison.Ordinal)) warnings.Add(message); }
        Log.Traced += Listen;
        try
        {
            scene.Rendering.PostProcessing.LutTexture = new DynamicTexture(300, 7);
            app.GetBlendedPost();
            app.GetBlendedPost();
        }
        finally { Log.Traced -= Listen; }
        Assert.Single(warnings);

        var folder = Directory.CreateTempSubdirectory("vultured-tables-");
        try
        {
            var project = new Workspace(folder.FullName);
            project.Initialize("Tables", demo: false);
            foreach (var (name, width, height) in new[] { ("photo.tga", 64, 64), ("table.tga", 256, 16) })
            {
                // An uncompressed TGA: a header and 24 bits per pixel.
                var image = new byte[18 + width * height * 3];
                (image[2], image[12], image[13], image[14], image[16]) = (2, (byte)width, (byte)(width >> 8), (byte)height, 24);
                File.WriteAllBytes(Path.Combine(project.Assets, name), image);
            }
            var assets = new ProjectAssets(project.Assets);
            var type = ComponentEditing.Find("postVolume");
            var node = new Scene().Root.Add(new Node("Grade"));
            Assert.Contains("1024x32", Assert.Throws<ArgumentException>(() => type.Set(node, new() { ["lut"] = "photo.tga" }, assets)).Message);
            type.Set(node, new() { ["lut"] = "table.tga" }, assets);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void Settings_survive_a_save_and_invalid_ones_make_no_volume()
    {
        var (scene, app) = Stage();
        var settings = new PostVolumeSettings { Shape = PostVolumeShape.Sphere, Radius = 3, Priority = 2, Gain = new(1, 0.9f, 0.8f), Fxaa = false, Lut = "a.png" };
        scene.CreatePostVolume("Saved", default, settings);
        scene.Rendering.PostProcessing.AutoExposure = true;
        scene.Rendering.PostProcessing.Metering = ExposureMetering.Average;
        scene.Rendering.PostProcessing.Gamma = new(1.1f);
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException());
        Assert.Equal(settings, loaded.Root.Find("Saved")!.Components!.PostVolume);
        Assert.Equal(scene.Rendering.PostProcessing, loaded.Rendering.PostProcessing);

        Assert.Throws<ArgumentException>(() => scene.CreatePostVolume("Bad", default, new() { Saturation = 3 }));
        Assert.Throws<ArgumentException>(() => new PostVolumeSettings { MinEv = 2, MaxEv = 1 }.Validate());
        new PostVolumeSettings { MinEv = 7 }.Validate();
        new PostVolumeSettings { MaxEv = -7 }.Validate();
        // A scene file can hold what the setters refuse.
        var broken = scene.Root.Add(new Node("Broken") { Components = new() { PostVolume = new() { Weight = 2, Vignette = 1 } } });
        Assert.Equal(0, app.GetPostVolume(broken)!.WeightAt(default));
        Assert.Equal(0, app.GetBlendedPost(new(50, 0, 0)).PostProcessing.Vignette);
    }

    private static float Measure(ExposureMetering metering, int size, Func<int, int, float> luminance)
    {
        var picture = new Half[size * size * 4];
        for (var i = 0; i < size * size; i++)
            picture[i * 4] = picture[i * 4 + 1] = picture[i * 4 + 2] = (Half)luminance(i % size, i / size);
        return ExposureMeter.Measure(picture, size, size, metering);
    }

    [Fact]
    public void The_meter_averages_brightness_in_stops_without_the_extremes()
    {
        Assert.Equal(0, Measure(ExposureMetering.Average, 10, (_, _) => 0.18f), 2);
        Assert.Equal(3, Measure(ExposureMetering.Average, 10, (_, _) => 1.44f), 2);
        // Half a stop down and half two up average to one half.
        Assert.Equal(0.63f, Measure(ExposureMetering.Average, 20, (x, _) => x < 10 ? 0.09f : 0.72f), 1);
        // Four lamps and ten black pixels of a hundred do not move it.
        Assert.Equal(0, Measure(ExposureMetering.Average, 10, (x, y) => y == 0 ? 0 : y == 1 && x < 4 ? 60000 : 0.18f), 2);
        Assert.Equal(-16, Measure(ExposureMetering.Average, 4, (_, _) => 0));
    }

    [Fact]
    public void Centre_weighted_metering_follows_the_middle_of_the_picture()
    {
        static float Subject(int x, int y) => x is >= 5 and < 15 && y is >= 5 and < 15 ? 0.72f : 0.045f;
        var average = Measure(ExposureMetering.Average, 20, Subject);
        var centre = Measure(ExposureMetering.CenterWeighted, 20, Subject);
        Assert.InRange(average, -1.4f, -0.7f);
        Assert.True(centre > average + 0.3f, $"{centre} should follow the bright subject more than {average}");
    }

    [Fact]
    public void The_eye_snaps_first_then_adapts_at_its_two_speeds_within_the_limits()
    {
        var scene = new Scene();
        var (meter, post) = (scene.ExposureMeter, scene.Rendering.PostProcessing);
        ulong frame = 0;
        float Step(float seconds) => meter.Advance(post, seconds, ++frame);
        meter.Measured(3);
        Assert.Equal(1, Step(1));

        meter = new();
        (post.AutoExposure, post.AdaptationSpeedUp, post.AdaptationSpeedDown, post.ExposureCompensation) = (true, 4, 1, 0.5f);
        Assert.Equal(1, Step(1));
        meter.Measured(2);
        Assert.Equal(MathF.Pow(2, -1.5f), Step(1f / 60), 5);
        // Into the dark: from -1.5 towards 3.5 stops, one e-fold in one second whatever the frame rate.
        meter.Measured(-3);
        for (var i = 0; i < 50; i++) Step(0.02f);
        Assert.Equal(3.5f - 5 * MathF.Exp(-1), meter.Stops, 3);
        // Two views of one meter advance it once a frame.
        var stops = meter.Stops;
        meter.Advance(post, 1, frame);
        Assert.Equal(stops, meter.Stops);
        // Back into the light it is four times as fast.
        meter.Measured(2);
        Step(0.25f);
        Assert.Equal(-1.5f + (stops + 1.5f) * MathF.Exp(-1), meter.Stops, 3);

        // The limits bound what is metered, and a reset makes the next measurement count at once.
        meter.Measured(-12);
        meter.Reset();
        Step(1);
        meter.Measured(-12);
        Step(1f / 60);
        Assert.Equal(0.5f - post.MinEv, meter.Stops, 5);
        // Switched off, it returns to the fixed exposure and stays there.
        post.AutoExposure = false;
        for (var i = 0; i < 20; i++) Step(1);
        Assert.Equal(0, meter.Stops);
        // Switched on again, it starts from there and adapts.
        post.AutoExposure = true;
        meter.Measured(-1);
        Step(0.1f);
        Assert.Equal(1.5f * (1 - MathF.Exp(-0.1f)), meter.Stops, 4);
    }

    [Fact]
    public void Grading_values_reach_the_shader_and_a_table_has_the_documented_layout()
    {
        var post = new PostProcessSettings { Tint = -0.5f, Lift = new(0.1f, 0, 0), Gamma = new(1.2f), Gain = new(1, 1, 0.5f), LutStrength = 0.75f };
        var packed = PostUniforms.Create(post, 1, 0, 0, lutSize: 16);
        Assert.Equal(new Vector4(0.1f, 0, 0, -0.5f), packed.Lift);
        Assert.Equal(new Vector4(1.2f, 1.2f, 1.2f, 16), packed.Gamma);
        Assert.Equal(new Vector4(1, 1, 0.5f, 0.75f), packed.Gain);
        Assert.Equal(0, PostUniforms.Create(post, 1, 0, 0).Gamma.W);

        var strip = ColorLut.Neutral(4);
        Assert.Equal(4 * 4 * 4 * 4, strip.Length);
        // Red 1, green 2, blue 3 of 3: tile 3, column 1, row 2.
        Assert.Equal([85, 170, 255, 255], strip.AsSpan((2 * 16 + 3 * 4 + 1) * 4, 4).ToArray());
        Assert.Equal(0, ColorLut.Create(color => Vector3.One - color, 4)[(3 * 16 + 15) * 4]);
        Assert.Equal((16, 0, 0), (ColorLut.Size(256, 16), ColorLut.Size(256, 256), ColorLut.Size(128 * 128, 128)));
    }

    [Fact]
    public void The_inspector_overrides_start_from_the_scene_and_the_build_ships_the_tables()
    {
        var assets = new ProjectAssets(".");
        var component = ComponentEditing.Find("postVolume");
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Volume"));
        ComponentEditing.AddDefault(node, component, assets);
        Assert.Equal(["shape", "priority", "weight"], Placement());
        component.Set(node, new JsonObject { ["shape"] = "Box" }, assets);
        Assert.Equal(["shape", "size", "priority", "blendDistance", "weight"], Placement());

        // Each override exists, starts at the scene's value and leaves the blend as it was.
        scene.Rendering.Exposure = 1.3f;
        scene.Rendering.Fog.Albedo = new(0.2f, 0.3f, 0.4f);
        scene.Rendering.PostProcessing.Metering = ExposureMetering.Average;
        var overrides = component.Fields.Where(field => field.Type != field.Value || field.Name == "lut").ToArray();
        var patch = new JsonObject();
        foreach (var field in overrides.Where(field => field.Name != "lut")) patch[field.Name] = PostVolumeEditing.SceneValue(scene.Rendering, field.Name);
        component.Set(node, patch, assets);
        var blended = new PostVolumes().Refresh([scene]).Blend(scene.Rendering, default);
        Assert.Equal(scene.Rendering.PostProcessing, blended.PostProcessing);
        Assert.Equal((1.3f, new Vector3(0.2f, 0.3f, 0.4f)), (blended.Exposure, blended.FogColor));
        Assert.Contains("\"type\":\"enum\",\"values\":[\"CenterWeighted\",\"Average\"]",
            JsonSerializer.Serialize(overrides.Single(field => field.Name == "metering").Describe()));
        Assert.Throws<ArgumentException>(() => component.Set(node, new JsonObject { ["gain"] = new JsonObject { ["x"] = 9 } }, assets));
        component.Set(node, new JsonObject { ["exposure"] = null }, assets);
        Assert.Null(node.Components!.PostVolume!.Exposure);

        node.Components = new() { PostVolume = new() { Lut = "Grades/Cold.png", MotionBlur = true } };
        scene.Rendering.PostProcessing.Lut = "Grades/Warm.png";
        var shipped = BuildDependencies.ForScene(scene).Select(asset => asset.Key).ToArray();
        Assert.Contains("Grades/Cold.png", shipped);
        Assert.Contains("Grades/Warm.png", shipped);
        Assert.Equal("Post volume", Assert.Single(BuildReport.WebWarnings(new SceneFile("Hall", scene, ""))).Feature);

        string[] Placement()
        {
            var settings = component.Serialize(component.Get(node)!);
            return [.. component.Fields.TakeWhile(field => field.Name != "exposure").Select(field => field.Name)
                .Where(name => EditorApp.ShowsField(node, component, name, settings))];
        }
    }
}
