using System.Text.Json;
using Vultured.Editor;

namespace Vultured.Tests;

public sealed class BuildReportTests
{
    [Fact]
    public void WebCheckIdentifiesAffectedNodeAndDoesNotFlagAnUnusedOceanPreset()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Sea")
        {
            Components = new() { Water = new() { Waves = WaterWaves.Still, Preset = WaterPreset.Realistic } },
        });
        var file = new SceneFile("Coast", scene, "");
        Assert.Empty(BuildReport.WebWarnings(file));
        node.Components = new() { Water = new() { Waves = WaterWaves.Ocean, Preset = WaterPreset.Realistic } };
        var warning = Assert.Single(BuildReport.WebWarnings(file));
        Assert.Equal(("Coast", "Sea", node.Id, "Realistic ocean"), (warning.Scene, warning.Node, warning.NodeId, warning.Feature));
    }

    [Fact]
    public void WebCheckFlagsOnlyCamerasThatDrawIntoTheWindowBesideTheMainOne()
    {
        var scene = new Scene();
        scene.CreateCamera("Main Camera", System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ, new CameraSettings { Main = true });
        var security = scene.CreateCamera("Security", System.Numerics.Vector3.One, System.Numerics.Vector3.Zero,
            new CameraSettings { OutputWidth = 320, OutputHeight = 180 });
        var file = new SceneFile("Lobby", scene, "");
        Assert.Empty(BuildReport.WebWarnings(file));
        security.Components = security.Components! with { Camera = new CameraSettings { Viewport = new(0, 0, 0.5f, 1) } };
        var warning = Assert.Single(BuildReport.WebWarnings(file));
        Assert.Equal(("Security", "Screen view"), (warning.Node, warning.Feature));
    }

    [Fact]
    public void WebCheckFlagsShadowedSpotAndAreaLightsWhileTheSceneHasABudgetForThem()
    {
        var scene = new Scene();
        var spot = scene.CreateSpotLight("Spot", System.Numerics.Vector3.UnitY, -System.Numerics.Vector3.UnitY, new SpotLightSettings());
        scene.CreateAreaLight("Panel", System.Numerics.Vector3.UnitY, System.Numerics.Quaternion.Identity, new AreaLightSettings { CastShadows = true });
        var file = new SceneFile("Studio", scene, "");
        Assert.Equal(("Panel", "Spot and area shadows"), Assert.Single(BuildReport.WebWarnings(file)) is var w ? (w.Node, w.Feature) : default);
        spot.Components = new() { SpotLight = new() { CastShadows = true } };
        Assert.Equal(2, BuildReport.WebWarnings(file).Count());
        scene.Rendering.SpotShadowBudget = 0;
        Assert.Empty(BuildReport.WebWarnings(file));
    }

    [Fact]
    public void The_build_dialog_keeps_the_scenes_that_start_beside_the_first()
    {
        Assert.Equal(["Props"], BuildChoices.Additive(["Main", "Props", "Level2"], ["Props", "Main", "Gone"]));
        Assert.Equal("Level1", BuildChoices.Startup(["Intro", "Level1", "Level2"], new HashSet<string> { "Level1", "Level2" }, "Main"));
        Assert.Equal("Main", BuildChoices.Startup(null, new HashSet<string> { "Main" }, "Main"));
        Assert.Equal("", BuildChoices.Startup(["Intro"], new HashSet<string>(), "Main"));
    }

    [Theory]
    [InlineData(0, 0.05f, 0.5f)]
    [InlineData(0.5f, 0.45f, 0)]
    [InlineData(2, 0.3f, 0.5f)]
    [InlineData(0.5f, 0.55f, 0.55f)]
    [InlineData(1, -3, 0)]
    [InlineData(1, 20, 8)]
    public void A_pixel_ratio_limit_goes_past_the_values_that_cannot_be_saved(float before, float edited, float expected)
    {
        var ratio = BuildChoices.PixelRatio(before, edited);
        Assert.Equal(expected, ratio);
        new WebSettings { MaxPixelRatio = ratio }.Validate();
    }

    [Fact]
    public void What_an_export_would_refuse_is_known_before_it_starts()
    {
        var path = Directory.CreateTempSubdirectory("vultured-build-options-").FullName;
        try
        {
            var project = new Workspace(path);
            project.Initialize("Game", demo: false);
            BuildExport.CheckOptions(project, new());
            Assert.Contains("1.0.0", Assert.Throws<ArgumentException>(() => BuildExport.CheckOptions(project, new(Version: "1"))).Message);
            Assert.Contains("bundle", Assert.Throws<ArgumentException>(() => BuildExport.CheckOptions(project, new(BundleId: "game"))).Message);
            Assert.ThrowsAny<IOException>(() => BuildExport.CheckOptions(project, new(Icon: "gone.png")));
            Assert.ThrowsAny<IOException>(() => BuildExport.CheckOptions(project, new(Splash: "gone.png")));
            // A page of the browser has neither, unless it installs.
            BuildExport.CheckOptions(project, new(Icon: "gone.png", Splash: "gone.png", Runtime: PlayerPublish.WebRid));
        }
        finally { Directory.Delete(path, recursive: true); }
    }

    [Fact]
    public async Task CliChecksOnlyIncludedSavedScenesWithoutExporting()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var workspace = new Workspace(root.FullName);
            workspace.Initialize("Build check", demo: false);
            var coast = workspace.CreateScene("Coast", demo: false);
            coast.Scene.Rendering.PostProcessing.MotionBlur = true;
            workspace.Save(coast.Name, coast.Scene, coast.Revision);
            Assert.Empty(BuildReport.Preflight(workspace, null));
            var result = await new EditorTools(workspace).Execute("build_web_check",
                JsonSerializer.SerializeToElement(new { scenes = new[] { "Coast" } }), default);
            var warnings = JsonSerializer.SerializeToElement(result, Workspace.Json).GetProperty("warnings");
            Assert.Equal("Motion blur", Assert.Single(warnings.EnumerateArray()).GetProperty("feature").GetString());
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void CookedSizesIncludeEveryRepresentationButOnlyOneRowPerAsset()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            BuildAsset[] assets = [new("A.png", BuildAssetKind.Color), new("B.wav", BuildAssetKind.Native), new("A.png", BuildAssetKind.Native)];
            var entries = new Dictionary<string, string>();
            for (var i = 0; i < assets.Length; i++)
            {
                var path = Path.Combine(root.FullName, i.ToString());
                File.WriteAllBytes(path, new byte[i + 1]);
                entries.Add(assets[i].Entry, path);
            }
            var report = new BuildReport("win-x64", [], BuildReport.Measure(assets, entries), 200);
            Assert.Equal([new BuildAssetSize("A.png", 4, 2), new BuildAssetSize("B.wav", 2, 1)], report.Assets);
            Assert.Equal(6, report.AssetBytes);
            var restored = JsonSerializer.Deserialize<BuildReport>(JsonSerializer.Serialize(report, Workspace.Json), Workspace.Json)!;
            Assert.Equal(report.Assets, restored.Assets);
        }
        finally { root.Delete(recursive: true); }
    }
}
