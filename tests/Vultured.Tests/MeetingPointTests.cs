using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;
using Vultured.Testing;
using Assert = Xunit.Assert;

namespace Vultured.Tests;

/// <summary>Weather, terrain layers and holes, photo mode, canvases and hitboxes where one meets another, an export or the list of problems.</summary>
public sealed class MeetingPointTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured-points-");
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public MeetingPointTests()
    {
        _project = new ProjectTemplates(Path.Combine(AppContext.BaseDirectory, "Templates"), Path.Combine(_root.FullName, "user")).Create("empty", Path.Combine(_root.FullName, "game"), "Game");
        _assets = new(_project.Assets);
    }

    public void Dispose() => _root.Delete(recursive: true);

    private void Author(Action<Scene> edit) => _project.Edit("Main", null, scene => { edit(scene); return true; });

    private static Node Block(Vector3 position, Vector3 size, string name = "Block") => new(name)
    {
        Transform = { Position = position, Scale = size },
        Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube", Material = "builtin:Default" }, Body = new() { BoxSize = Vector3.One } },
    };

    private void Image(string name) => File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "AssetFormats", "swatch.png"), Path.Combine(_project.Assets, name));

    /// <summary>
    /// Flat ground in the seventh material of eight, with a hole over a cellar whose roof covers half of it. Snow lies on the ground and
    /// where the hole lets it in, not under the roof, and the shadows of the clouds fall the same way.
    /// </summary>
    [GraphicsFact]
    public async Task Weather_falls_on_a_painted_layer_and_through_a_hole_but_not_through_the_roof_of_a_cellar()
    {
        File.WriteAllText(Path.Combine(_project.Assets, "Slate.surfacetype"), """{ "tag": "Slate" }""");
        LandscapeSettings land = new()
        {
            Height = 0, Collision = true, Holes = [new(Vector2.Zero, 5, Square: true)], Brushes = [new(6, Vector2.Zero, 30, 1, 0)],
            Layers = [.. Enumerable.Range(0, 8).Select(index => new LandscapeLayer(null, 1, 1) { Tint = new(0.3f), Surface = index == 6 ? "Slate.surfacetype" : null })],
        };
        var ground = new LandscapeEditing(_assets).Field(land).GetHeight(0, 0);
        Author(scene =>
        {
            foreach (var light in scene.Root.Children.Where(node => node.Components?.DirectionalLight is not null).ToArray()) scene.Root.Remove(light);
            scene.Root.Add(new Node("Sun") { Transform = { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -1.4f) }, Components = new() { DirectionalLight = new() { Intensity = 3 } } });
            scene.Landscape = land;
            scene.Root.Add(Block(new(0, ground - 6, 0), new(14, 1, 14), "Floor"));
            scene.Root.Add(Block(new(4, ground - 1.5f, 0), new(8, 0.5f, 14), "Roof"));
        });
        var folder = Path.Combine(_project.PathOnDisk, ScriptSources.TestRoot);
        foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
        File.WriteAllText(Path.Combine(folder, "Checks.cs"), """
            using System.Linq;
            using System.Numerics;
            using Vultured;
            using Vultured.Testing;
            namespace Game;
            public sealed class Checks : GameTest
            {
                private float _ground;
                [Test(Width = 160, Height = 90)] public async Task Looks()
                {
                    _ground = App.Terrain.Heightfield!.GetHeight(12, 0);
                    Scene.Rendering.PostProcessing.AutoExposure = false;
                    Scene.Rendering.Exposure *= 0.3f;
                    var fair = new WeatherProfile { CloudCoverage = 0, CloudDarkness = 0 };
                    Scene.Weather = new WeatherSystem();
                    Scene.Weather.SetProfile(fair, 0);
                    await Shoot("dry");
                    Scene.Weather.SetProfile(fair with { SnowCover = 1 }, 0);
                    await Shoot("snow");
                    Scene.Weather.SetProfile(fair with { Wetness = 1, Puddles = 0 }, 0);
                    await Shoot("wet");
                    // A closed sky at full strength is one shadow, whatever moves in it.
                    Scene.Weather.SetProfile(fair with { CloudCoverage = 1 }, 0);
                    await Shoot("clouds");
                    Scene.Lighting = Scene.Lighting with { CloudShadowStrength = 1 };
                    await Shoot("shadows");
                    Assert.True(App.Physics.Raycast(new Ray(new(12, _ground + 3, 0), -Vector3.UnitY), 5, out var hit), "the ground has no collider");
                    Assert.Equal("Slate.surfacetype", hit.Surface?.Key);
                    Assert.False(App.Physics.Raycast(new Ray(new(-2, _ground + 3, 0), -Vector3.UnitY), 5, out _), "the hole has ground");
                }
                private async Task Shoot(string name)
                {
                    foreach (var (place, at) in new[] { ("ground", new Vector3(12, _ground, 0)), ("open", new Vector3(-2.5f, _ground - 5.5f, 0)), ("sheltered", new Vector3(3, _ground - 5.5f, 0)) })
                    {
                        Scene.MainCamera.Position = at + new Vector3(0, 2, 0.4f);
                        Scene.MainCamera.LookAt(at);
                        await Frames(12);
                        await Capture(place + " " + name);
                    }
                }
            }
            """);
        var output = Path.Combine(_root.FullName, "results");

        var test = Assert.Single((await GameTestRunner.Run(_project, new(Output: output), CancellationToken.None)).Tests);

        Assert.True(test.Passed, test.Message);
        var light = Directory.GetFiles(output, "*.png", SearchOption.AllDirectories).ToDictionary(file => Path.GetFileNameWithoutExtension(file), file =>
        {
            var picture = Picture.Load(file);
            return Enumerable.Range(0, picture.Width * picture.Height).Average(at => (double)picture.Rgba[at * 4 + 1]);
        });
        var report = string.Join(", ", light.Select(entry => $"{entry.Key} {entry.Value:0.0}"));
        double Of(string name) => light.Single(entry => entry.Key.EndsWith(name, StringComparison.Ordinal)).Value;
        foreach (var place in new[] { "ground", "open" })
        {
            Assert.True(Of($"{place} snow") > Of($"{place} dry") * 1.15, report);
            Assert.True(Of($"{place} wet") < Of($"{place} dry") * 0.95, report);
            Assert.True(Of($"{place} shadows") < Of($"{place} clouds") * 0.9, report);
        }
        foreach (var weather in new[] { "snow", "wet" })
            Assert.True(Math.Abs(Of($"sheltered {weather}") - Of("sheltered dry")) < Math.Max(2, Of("sheltered dry") * 0.05), report);
    }

    [Fact]
    public void An_export_carries_what_weather_terrain_canvases_and_photo_mode_name_and_no_tests()
    {
        foreach (var name in new[] { "L0.png", "L5.png", "L5n.png", "L5r.png", "L5o.png", "L5h.png", "logo.png", "face.png" }) Image(name);
        foreach (var name in new[] { "Drizzle", "Peak", "Later" }) _assets.WriteWeatherProfile(name + ".weather", WeatherProfile.From(WeatherPreset.Rain), overwrite: false);
        File.WriteAllText(Path.Combine(_project.Assets, "Mud.surfacetype"), """{ "tag": "Soft" }""");
        Author(scene =>
        {
            scene.Landscape = new()
            {
                Holes = [new(Vector2.Zero, 3)],
                Layers = [new("L0.png", 1, 1), .. LandscapeLayer.Defaults, new("L5.png", 1, 1) { NormalMap = "L5n.png", RoughnessMap = "L5r.png", OcclusionMap = "L5o.png", HeightMap = "L5h.png", Surface = "Mud.surfacetype" }],
            };
            scene.Root.Add(new Node("Peak") { Components = new() { WeatherRegion = new() { Profile = "Peak.weather" } } });
            scene.Root.Add(new Node("Photo") { Components = new() { PhotoMode = new() { Logo = "logo.png" } } });
            var screen = scene.Root.Add(new Node("Screen") { Components = new() { WorldCanvas = new() } });
            screen.Add(new Node("Face") { Components = new() { Widget = new() { Kind = WidgetKind.Image, Image = "face.png" } } });
            scene.Root.Add(new Node("Hero") { Components = new() { Hitboxes = new() { Shapes = [new() { Name = "Head", Bone = "Head", Group = "Weak spot" }] } } });
        });
        File.WriteAllText(Path.Combine(_project.PathOnDisk, ScriptSources.TestRoot, "Extra.cs"), """// "Only.png" """);

        var saved = _project.Load("Main");
        var shipped = BuildExport.Requested(_project, _assets, [saved], [], []).Select(asset => asset.Key).ToHashSet();

        Assert.Superset(new HashSet<string> { "L0.png", "L5.png", "L5n.png", "L5r.png", "L5o.png", "L5h.png", "Mud.surfacetype", "Drizzle.weather", "Peak.weather", "Later.weather", "logo.png", "face.png" }, shipped);
        Assert.DoesNotContain(shipped, key => key.Contains("Tests", StringComparison.Ordinal) || key == "Only.png");
        // Holes and hitboxes have no file of their own: the scene that the build packs holds them.
        using var stream = new MemoryStream();
        CookedDocument.WriteScene(stream, saved.Scene);
        stream.Position = 0;
        var packed = CookedDocument.ReadScene(stream);
        Assert.Equal(saved.Scene.Landscape!.Holes, packed.Landscape!.Holes);
        Assert.Equal("Weak spot", packed.Root.Find("Hero")!.Components!.Hitboxes!.Shapes![0].Group);
    }

    [Fact]
    public void Problems_name_the_weather_layers_and_logos_that_are_broken_or_gone()
    {
        File.WriteAllText(Path.Combine(_project.Assets, "Broken.weather"), """{ "rain": 9 }""");
        File.WriteAllText(Path.Combine(_project.Assets, "Layer.png"), "not a picture");
        Author(scene =>
        {
            scene.Landscape = new() { Layers = [.. LandscapeLayer.Defaults, new("Layer.png", 1, 1) { NormalMap = "gone.png" }] };
            scene.Root.Add(new Node("Peak") { Components = new() { WeatherRegion = new() { Profile = "Gone.weather" } } });
            scene.Root.Add(new Node("Photo") { Components = new() { PhotoMode = new() { Logo = "lost.png" } } });
        });

        var assets = new ProjectAssets(_project.Assets);
        var imports = ProjectScan.Import(assets).Select(problem => problem.Asset).ToHashSet();
        var scan = ProjectScan.Run(_project, []);

        Assert.Superset(new HashSet<string?> { "Broken.weather", "Layer.png" }, imports);
        Assert.Contains(scan, problem => problem.Message.Contains("gone.png"));
        Assert.Contains(scan, problem => problem.Node == "Peak" && problem.Message.Contains("Gone.weather"));
        Assert.Contains(scan, problem => problem.Node == "Photo" && problem.Message.Contains("lost.png"));
    }
}
