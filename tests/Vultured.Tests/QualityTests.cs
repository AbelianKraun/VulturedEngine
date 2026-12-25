using System.Numerics;
using System.Reflection;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Quality tiers and the automatic mode, from scripts, the project settings and simulated frame times.</summary>
public sealed class QualityTests
{
    /// <summary>The example script: a game with tiers of its own that starts players on the cheap one.</summary>
    private sealed class Handheld : Behaviour
    {
        public readonly List<QualityChange> Changes = [];

        public override void Start()
        {
            App.Quality.Changed += Changes.Add;
            App.Quality.Tiers = [new("Pocket") { ResolutionScale = 0.5f, Bloom = false, PointShadows = 0 }, .. App.Quality.Tiers];
            App.Quality.Set("pocket");
        }
    }

    [Fact]
    public void A_script_defines_and_chooses_a_tier_and_hears_of_the_change()
    {
        var scene = new Scene();
        var folder = Directory.CreateTempSubdirectory("vultured-quality-script-").FullName;
        scene.Rendering.PointShadowBudget = 3;
        using var runtime = new SceneRuntime(null!, scene, null, new() { Saves = new(new SaveGames(new FileSaveStorage(folder))) }, isolatedWidgets: true, sharedScripts: null);
        var quality = runtime.App.Quality;
        Assert.Equal("High", quality.Chosen.Name);
        var script = runtime.App.AddBehaviour<Handheld>(scene.Root);

        runtime.Update(new Time());
        Assert.Equal(("Pocket", 0.5f, "Pocket"), (quality.Active.Name, quality.ResolutionScale, runtime.App.Options.Quality));
        Assert.Equal(0, runtime.App.Options.Reduce(scene.Rendering).PointShadowBudget);
        Assert.Equal(3, scene.Rendering.PointShadowBudget);
        Assert.Equal(("Pocket", 0.5f, false), script.Changes.Select(change => (change.Tier, change.ResolutionScale, change.Automatic)).Single());
        Assert.Throws<ArgumentException>(() => quality.Set("Cinema"));
        Assert.Throws<ArgumentException>(() => quality.Tiers = [new("A") { LodBias = 9 }]);

        // Without the chosen tier the default takes over.
        quality.Tiers = QualityTier.Standard;
        Assert.Equal("High", quality.Active.Name);
    }

    public static TheoryData<QualityTier, string[]> OneValueEach => new()
    {
        { new("T") { PointShadows = 1 }, ["PointShadowBudget"] },
        { new("T") { SpotShadows = 2 }, ["SpotShadowBudget"] },
        { new("T") { SoftShadows = SoftShadowQuality.Low }, ["SoftShadowQuality"] },
        { new("T") { ShadowDistance = 0.5f }, ["PointShadowDistance", "SpotShadowDistance"] },
        { new("T") { RayTracing = false }, ["RayTracing"] },
        { new("T") { AmbientOcclusion = false }, ["ScreenSpace.AmbientOcclusion"] },
        { new("T") { ScreenReflections = false }, ["ScreenSpace.Reflections"] },
        { new("T") { ReflectionProbeFaces = 2 }, ["ReflectionProbeFaceBudget"] },
        { new("T") { Bloom = false }, ["Look.BloomStrength"] },
        { new("T") { LightShafts = false }, ["Look.GodRayStrength", "Look.LensFlareStrength"] },
        { new("T") { DepthOfField = false }, ["Post.DepthOfField"] },
        { new("T") { MotionBlur = false }, ["Post.MotionBlur"] },
        { new("T") { Fxaa = false }, ["Post.Fxaa"] },
        // These the renderer takes from the tier itself.
        { new("T") { ResolutionScale = 0.5f, ShadowResolution = 0.5f, MirrorResolution = 0.5f, Fog = FogDetail.Half, LodBias = 0.5f, AnimationPoses = 20, Lights2D = SoftShadowQuality.Low }, [] },
    };

    [Theory, MemberData(nameof(OneValueEach))]
    public void A_tier_changes_the_settings_it_names_and_nothing_else(QualityTier tier, string[] changed)
    {
        var scene = new Scene();
        var rendering = scene.Rendering;
        rendering.ScreenSpace = new() { AmbientOcclusion = true, Reflections = true };
        rendering.RayTracing.Shadows = true;
        rendering.SoftShadowQuality = SoftShadowQuality.High;
        rendering.ReflectionProbeFaceBudget = 6;
        (rendering.PostProcessing.DepthOfField, rendering.PostProcessing.MotionBlur) = (true, true);
        var options = new PlayerOptions();
        var before = Drawn();
        var authored = SceneSerializer.Save(scene);

        options.Graphics.Tiers = [tier];
        var after = Drawn();
        Assert.Equal(changed.Order(), before.Keys.Where(key => !Equals(before[key], after[key])).Order());
        Assert.Same(tier, options.Reduce(rendering).Tier);
        Assert.Equal(authored, SceneSerializer.Save(scene));

        Dictionary<string, object?> Drawn()
        {
            var values = new Dictionary<string, object?>();
            var reduced = options.Reduce(rendering);
            Read("", reduced);
            Read("ScreenSpace.", reduced.ScreenSpace);
            var look = new PostVolumes { Options = options }.Refresh([scene]).Blend(rendering, default);
            Read("Look.", look);
            Read("Post.", look.PostProcessing);
            foreach (var part in new[] { "ScreenSpace", "Look.PostProcessing", "Look.Fog" }) values.Remove(part);
            return values;

            void Read(string prefix, object from)
            {
                foreach (var property in from.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)) values[prefix + property.Name] = property.GetValue(from);
            }
        }
    }

    [Fact]
    public void A_tier_never_turns_on_what_the_scene_leaves_off()
    {
        var options = new PlayerOptions();
        var plain = new SceneRendering { PointShadowBudget = 0, SoftShadowQuality = SoftShadowQuality.Low };
        plain.PostProcessing.Fxaa = false;
        foreach (var tier in QualityTier.Standard)
        {
            options.Quality = tier.Name;
            var drawn = options.Reduce(plain);
            Assert.Equal((0, SoftShadowQuality.Low, false), (drawn.PointShadowBudget, drawn.SoftShadowQuality, drawn.ScreenSpace.AmbientOcclusion));
            Assert.Equal((false, false), (options.Adjust(plain.PostProcessing).Fxaa, options.Adjust(plain.PostProcessing).DepthOfField));
        }
    }

    [Fact]
    public void High_draws_a_scene_as_authored_and_scenes_do_not_save_a_tier()
    {
        var options = new PlayerOptions();
        var scene = new Scene();
        Assert.Same(scene.Rendering, options.Reduce(scene.Rendering));
        Assert.Equal((1280, 720), options.Graphics.Active.PictureSize(1280, 720));
        Assert.Equal((2048, 512, 16u, 32u), (options.Graphics.Active.SunShadowSize(2048), options.Graphics.Active.LocalShadowSize(512),
            options.Graphics.Active.Light2DSamples.Search, options.Graphics.Active.Light2DSamples.Penumbra));
        options.Quality = "Low";
        Assert.Equal((960, 540), options.Graphics.Active.PictureSize(1280, 720));
        Assert.Equal((1024, 256), (options.Graphics.Active.SunShadowSize(2048), options.Graphics.Active.LocalShadowSize(512)));
        Assert.DoesNotContain("tier", SceneSerializer.Save(scene), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_choice_is_kept_and_a_tier_that_is_gone_gives_way_to_the_projects()
    {
        var saved = new SaveSection([]);
        var options = Start(new() { Quality = "medium" }, QualityTier.Standard);
        Assert.Equal("Medium", options.Quality);
        Assert.Empty(saved.Keys);
        (options.Quality, options.AutoQuality, options.TargetFrameRate) = ("ultra", true, 90);
        options = Start(new() { Quality = "medium" }, QualityTier.Standard);
        Assert.Equal(("Ultra", true, 90), (options.Quality, options.AutoQuality, options.TargetFrameRate));
        options = Start(new() { Quality = "Fast" }, [new("Fast") { ResolutionScale = 0.5f }, new("Nice")]);
        Assert.Equal(("Fast", 0.5f), (options.Quality, options.Graphics.ResolutionScale));

        PlayerOptions Start(PlayerOptionSettings defaults, IReadOnlyList<QualityTier> tiers)
        {
            var started = new PlayerOptions();
            started.Start(defaults, () => saved, tiers);
            return started;
        }
    }

    // The automatic mode

    /// <summary>A game whose graphics card needs <see cref="Work"/> seconds at High and full resolution.</summary>
    private sealed class Machine
    {
        private readonly Random _noise = new(7);
        public readonly PlayerOptions Options = new();
        public readonly List<QualityChange> Changes = [];
        public double Seconds;
        public float Work, Refresh = 1 / 240f, Processor = 0.002f;
        public bool HasClock = true;

        public Machine(float work, int target = 60, string quality = "High")
        {
            Work = work;
            (Options.Quality, Options.TargetFrameRate, Options.AutoQuality) = (quality, target, true);
            Options.Graphics.Changed += Changes.Add;
        }

        public QualityControl Quality => Options.Graphics;

        public float Cost
        {
            get
            {
                var tier = Quality.Active.Name switch { "Low" => 0.45f, "Medium" => 0.75f, "High" => 1, _ => 1.4f };
                return Work * tier * (0.2f + 0.8f * Quality.ResolutionScale * Quality.ResolutionScale);
            }
        }

        public Machine Run(double seconds, bool loading = false)
        {
            for (var end = Seconds + seconds; Seconds < end;)
            {
                var graphics = Cost * (0.95f + 0.1f * _noise.NextSingle());
                // A frame shows at the display's next refresh.
                var interval = MathF.Ceiling(MathF.Max(graphics, Processor) / Refresh - 0.02f) * Refresh;
                Seconds += interval;
                Quality.Advance(new(interval, Processor, HasClock ? graphics : null), loading);
            }
            return this;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Automatic_quality_settles_below_the_budget_and_stays(bool hasClock)
    {
        var machine = new Machine(0.021f) { HasClock = hasClock };
        machine.Run(15);
        Assert.Equal("High", machine.Quality.Active.Name);
        Assert.InRange(machine.Quality.ResolutionScale, 0.7f, 0.9f);
        Assert.True(machine.Cost < 1 / 60f, $"{machine.Cost}");
        Assert.All(machine.Changes, change => Assert.True(change.Automatic));
        Assert.Equal("High", machine.Options.Quality);

        var steps = machine.Changes.Count;
        machine.Run(120);
        // Without a clock it may try whether there is room again, ever more rarely.
        Assert.InRange(machine.Changes.Count - steps, 0, hasClock ? 0 : 10);
    }

    [Fact]
    public void Automatic_quality_lowers_the_resolution_before_the_tier_and_goes_back_the_same_way()
    {
        var machine = new Machine(0.045f).Run(30);
        Assert.Equal(("High", 0.9f), (machine.Changes[0].Tier, machine.Changes[0].ResolutionScale));
        var firstTier = machine.Changes.FindIndex(change => change.Tier != "High");
        Assert.Equal(3, firstTier);
        Assert.Equal("Medium", machine.Changes[firstTier].Tier);
        Assert.True(machine.Cost < 1 / 60f);

        machine.Changes.Clear();
        machine.Work = 0.006f;
        machine.Run(60);
        Assert.Equal(("High", 1f), (machine.Quality.Active.Name, machine.Quality.ResolutionScale));
        Assert.True(machine.Changes[0].ResolutionScale > 0.7f);
        Assert.All(machine.Changes, change => Assert.Contains("ms", change.Reason));

        // It never goes above what the player chose.
        machine.Run(60);
        Assert.Equal("High", machine.Quality.Active.Name);
    }

    [Fact]
    public void Automatic_quality_does_not_swing_when_the_load_sits_at_the_limit()
    {
        foreach (var hasClock in new[] { true, false })
        for (var work = 0.0150f; work < 0.0260f; work += 0.0005f)
        {
            var machine = new Machine(work) { HasClock = hasClock }.Run(20);
            var before = machine.Changes.Count;
            machine.Run(300);
            Assert.True(machine.Changes.Count - before <= (hasClock ? 2 : 12), $"{work}, clock {hasClock}: {machine.Changes.Count - before} changes in five minutes");
        }
    }

    [Fact]
    public void Automatic_quality_finds_room_behind_a_display_that_waits()
    {
        var machine = new Machine(0.030f) { HasClock = false, Refresh = 1 / 60f }.Run(20);
        Assert.True(machine.Quality.ResolutionScale < 1);
        machine.Work = 0.008f;
        machine.Run(120);
        Assert.Equal(("High", 1f), (machine.Quality.Active.Name, machine.Quality.ResolutionScale));
    }

    [Fact]
    public void Automatic_quality_keeps_the_picture_when_a_simpler_one_does_not_help()
    {
        // 120 fps on a 60 Hz display.
        var display = new Machine(0.004f, target: 120) { HasClock = false, Refresh = 1 / 60f }.Run(60);
        Assert.Equal(("High", 1f), (display.Quality.Active.Name, display.Quality.ResolutionScale));
        // A slow script.
        var script = new Machine(0.004f) { HasClock = false, Processor = 0.03f }.Run(60);
        Assert.Empty(script.Changes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Automatic_quality_stays_low_in_a_heavy_scene_that_follows_a_light_one(bool hasClock)
    {
        // The menu needed one step, and the picture was at the top when the heavy scene began.
        var machine = new Machine(0.018f) { HasClock = hasClock }.Run(20);
        machine.Work = 0.110f;
        machine.Run(1, loading: true).Run(60);
        Assert.Equal("Low", machine.Quality.Active.Name);
        Assert.DoesNotContain(machine.Changes, change => change.Reason.Contains("does not help"));
    }

    [Fact]
    public void Automatic_quality_follows_a_load_that_grows_slowly_to_the_bottom()
    {
        var machine = new Machine(0.016f);
        for (; machine.Work < 0.110f; machine.Work += 0.001f) machine.Run(1);
        machine.Run(30);
        Assert.Equal("Low", machine.Quality.Active.Name);
        Assert.DoesNotContain(machine.Changes, change => change.Reason.Contains("does not help"));
    }

    [Fact]
    public void Automatic_quality_lowers_a_picture_that_takes_longer_than_a_stall()
    {
        var machine = new Machine(0.4f).Run(30);
        Assert.Equal("Low", machine.Quality.Active.Name);
        // One long frame changes nothing.
        var fine = new Machine(0.010f).Run(5);
        for (var stall = 0; stall < 20; stall++)
        {
            fine.Quality.Advance(new(0.5f, 0.002f, 0.5f), hold: false);
            fine.Run(0.2);
        }
        Assert.Empty(fine.Changes);
    }

    [Fact]
    public void Automatic_quality_tries_again_when_the_load_that_nothing_lowered_changes()
    {
        var machine = new Machine(0.004f, target: 120) { HasClock = false, Refresh = 1 / 60f }.Run(60);
        Assert.Equal(("High", 1f), (machine.Quality.Active.Name, machine.Quality.ResolutionScale));
        machine.Refresh = 1 / 240f;
        machine.Work = 0.035f;
        machine.Run(30);
        Assert.NotEqual("High", machine.Quality.Active.Name);
    }

    [Fact]
    public void Automatic_quality_waits_while_a_scene_loads_and_is_off_by_default()
    {
        var machine = new Machine(0.045f).Run(20, loading: true);
        Assert.Empty(machine.Changes);
        machine.Run(1.5);
        Assert.Empty(machine.Changes);
        machine.Run(20);
        Assert.NotEmpty(machine.Changes);

        machine.Options.AutoQuality = false;
        Assert.Equal(("High", 1f), (machine.Quality.Active.Name, machine.Quality.ResolutionScale));
        machine.Changes.Clear();
        machine.Run(20);
        Assert.Empty(machine.Changes);
        Assert.False(new PlayerOptionSettings().AutoQuality);
    }

    // The project

    [Fact]
    public async Task The_project_holds_the_tiers_and_each_platforms_own()
    {
        var path = Directory.CreateTempSubdirectory("vultured-quality-").FullName;
        try
        {
            var project = new Workspace(path);
            project.Initialize("Quality", demo: false);
            var before = File.ReadAllText(project.ProjectFile);
            var tools = new EditorTools(project);
            Task<object> Call(string name, object arguments) => tools.Execute(name, JsonSerializer.SerializeToElement(arguments), CancellationToken.None);

            await Call("project_quality_set", new { tier = "Handheld", position = 0, resolutionScale = 0.5, softShadows = "low", fog = "half", bloom = false, web = "handheld" });
            await Call("project_quality_set", new { tier = "Ultra", remove = true });
            var quality = new Workspace(path).Settings.Quality!;
            Assert.Equal(["Handheld", "Low", "Medium", "High"], quality.Tiers!.Select(tier => tier.Name));
            Assert.Equal(new QualityTier("Handheld") { ResolutionScale = 0.5f, SoftShadows = SoftShadowQuality.Low, Fog = FogDetail.Half, Bloom = false }, quality.Tiers![0]);
            Assert.Equal(("handheld", "High"), (new Workspace(path).Settings.StartOptions(web: true)!.Quality, new Workspace(path).Settings.StartOptions()?.Quality ?? "High"));
            Assert.Equal(("handheld", "High"), (quality.Over(new(), web: true).Quality, quality.Over(new(), web: false).Quality));

            // The options and the platforms follow a tier to its new name, and the options leave one that goes.
            await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("project_options_set", new { quality = "Hgih" }));
            await Call("project_quality_set", new { tier = "High", rename = "Best", position = 0 });
            Assert.Equal("Best", new Workspace(path).Settings.Options!.Quality);
            await Call("project_quality_set", new { tier = "Handheld", rename = "Pocket" });
            Assert.Equal("Pocket", new Workspace(path).Settings.Quality!.Web);
            await Call("project_quality_set", new { tier = "Pocket", rename = "Handheld" });
            await Call("project_quality_set", new { tier = "Best", remove = true });
            Assert.Equal("Medium", new Workspace(path).Settings.Options!.Quality);
            await Call("project_quality_set", new { tier = "High" });
            await Call("project_options_set", new { quality = "High" });

            await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("project_quality_set", new { desktop = "Cinema" }));
            await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("project_quality_set", new { tier = "Low", resolutionScale = 0 }));
            await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("project_quality_set", new { tier = "Handheld", remove = true }));
            await Call("project_quality_set", new { reset = true });
            Assert.Null(new Workspace(path).Settings.Quality);
            Assert.Equal(before, File.ReadAllText(project.ProjectFile));

            // So does the mobile preset of the web export.
            await Call("project_web_set", new { mobilePreset = "always", mobileQuality = "Low" });
            await Call("project_quality_set", new { tier = "Low", rename = "Thrifty" });
            Assert.Equal("Thrifty", new Workspace(path).Settings.Build!.Web!.Mobile.Quality);
        }
        finally { Directory.Delete(path, recursive: true); }
    }

    /// <summary>The web player reads the package with generated code, which must keep the neutral value of what is left out.</summary>
    [Fact]
    public void A_tier_that_names_one_value_reads_back_with_the_others_neutral()
    {
        var tier = JsonSerializer.Deserialize<QualityTier>("""{ "name": "Lean", "lodBias": 0.5 }""", Workspace.Json);
        Assert.Equal(new QualityTier("Lean") { LodBias = 0.5f }, tier);
    }
}
