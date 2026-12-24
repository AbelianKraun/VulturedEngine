using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;
using Vultured.Physics;
using Vultured.Player;
using Vultured.Testing;
using Assert = Xunit.Assert;

namespace Vultured.Tests;

/// <summary>A project with an imported model and custom shaders.</summary>
public abstract class FeatureMeetingProject : IDisposable
{
    private protected const string Model = "Models/materials.gltf", Rim = "Rim.shader.glsl", Rust = "Rust.material.json", Worn = "Worn.material.json";
    private protected readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured-meeting-");
    private readonly ProjectTemplates _templates;

    protected FeatureMeetingProject() => _templates = new(Path.Combine(AppContext.BaseDirectory, "Templates"), Path.Combine(_root.FullName, "user"));

    public void Dispose() => _root.Delete(recursive: true);

    private protected Workspace Project(string template) => _templates.Create(template, Path.Combine(_root.FullName, "game"), "Game");

    private protected static async Task<JsonElement> Call(Workspace project, string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);

    private protected static ProjectAssets Import(Workspace project, ModelImportSettings settings)
    {
        var assets = new ProjectAssets(project.Assets);
        assets.NewFolder("", "Models");
        assets.ImportFile(Path.Combine(Path.GetDirectoryName(GltfImporterTests.PyramidPath())!, "AssetFormats", "materials.gltf"), "Models", model: settings);
        return assets;
    }

    private protected static Node Part(Node model, string name) => model.Children.Single(child => child.Name == name);

    /// <summary>A custom shader that shows the vertex colour alone.</summary>
    private protected static void WriteShaders(ProjectAssets assets)
    {
        assets.CreateShader(Rim);
        File.WriteAllText(assets.TextureFile(Rim), """
            #pragma unlit
            #pragma parameter float strength = 1 range(0, 1)
            void surface(inout SurfaceInput i, inout SurfaceOutput o) { o.albedo = i.color.rgb * parameters.strength; }
            """);
        File.WriteAllText(assets.TextureFile(ShaderAsset.WebTwin(Rim)), "fn surface(i: ptr<function, SurfaceInput>, o: ptr<function, SurfaceOutput>) { (*o).albedo = (*i).color.rgb * parameters.strength; }\n");
        assets.WriteMaterial(Rust, new() { Shader = Rim }, overwrite: false);
        assets.WriteMaterial(Worn, new() { Parent = Rust, ShaderParameters = new ShaderValues().With("strength", 0.5f), Overridden = MaterialProperties.ShaderParameters }, overwrite: false);
    }
}

/// <summary>Imported models, custom shaders, colliders, lights, the 2D tools and exports where one feature meets another.</summary>
[Collection("Physics")]
public sealed class FeatureMeetingTests : FeatureMeetingProject
{
    [Fact]
    public void An_export_carries_shaders_graphs_profiles_hulls_and_the_import_and_no_tests()
    {
        var project = Project("empty");
        var assets = Import(project, new() { Collider = ModelCollider.ConvexPieces, OneBody = true, ImportAnimations = false, ImportLights = true, Scale = 2 });
        WriteShaders(assets);
        File.WriteAllText(Path.Combine(project.Assets, "Lamp.ies"), LightProfileTests.File("2 1 | 0 90\n 0\n 100 0"));
        project.Edit("Main", null, scene =>
        {
            var model = assets.Instantiate(scene, Model, null);
            Part(model, "Sheen").MeshRenderer!.Settings = Part(model, "Sheen").MeshRenderer!.Settings with { Material = MaterialAssets.Prefix + Worn };
            var lamp = Part(model, "Key light");
            lamp.Components = lamp.Components! with { SpotLight = lamp.Components.SpotLight! with { Profile = "Lamp.ies", Channels = 2 } };
            scene.Root.Add(new Node("Graph") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" }, Surface = new() { Graph = new([new(SurfaceOperator.Constant, Vector3.UnitX)], Color: 0) } } });
            return 0;
        });
        SceneFile[] content = [project.Load("Main")];
        assets = new(project.Assets);
        var requested = BuildExport.Requested(project, assets, content, [], []).ToArray();
        var entries = new Dictionary<string, string>();
        var cache = new CookCache(ProjectAssets.CacheDirectory(project.PathOnDisk));

        var shaders = ShaderCook.Desktop(requested, content, assets, null, cache, entries, default);
        Assert.False(shaders.Compiler);
        BuildExport.CookHulls(content.Select(file => file.Scene), assets, cache, entries, default);

        Assert.Superset(new HashSet<string> { Model, Rim, Rust, Worn, "Lamp.ies" }, requested.Select(asset => asset.Key).ToHashSet());
        Assert.DoesNotContain(requested, asset => asset.Key.Contains("Tests", StringComparison.Ordinal));
        var parts = SceneEditing.Traverse(content[0].Scene.Root).Count(node => node.Components?.Colliders is not null);
        Assert.Equal(7, parts);
        Assert.InRange(entries.Keys.Count(entry => entry.StartsWith(PackageEntries.HullsEntry(""), StringComparison.Ordinal)), 1, parts);
        // The browser draws the same shader from its twin, so nothing is left to warn about.
        Assert.Empty(ShaderCook.Web(requested, content, assets));
        // The packed model is the imported one: twice as large.
        using var packed = File.OpenRead(cache.Asset(requested.Single(asset => asset.Key == Model), assets));
        var model = ((ModelAsset)NativeAssetFile.Read(packed)).Model;
        Assert.Equal(assets.Read(Model).Meshes[0].Primitives[0].Bounds, model.Meshes[0].Primitives[0].Bounds);
        Assert.Equal(2, model.Settings!.Scale);
    }

    [PhysXFact]
    public async Task An_imported_body_lists_its_hulls_and_each_shape_has_its_own_surface()
    {
        var project = Project("empty");
        var assets = Import(project, new() { Collider = ModelCollider.ConvexPieces, OneBody = true, ImportAnimations = false });
        File.WriteAllText(Path.Combine(project.Assets, "Wood.surfacetype"), """{ "tag": "Hard" }""");
        var id = Guid.Empty;
        project.Edit("Main", null, scene => id = assets.Instantiate(scene, Model, null).Id);
        var sheen = Part(SceneEditing.Find(project.Load("Main").Scene, id), "Sheen").Id;

        await Call(project, "component_set", new { scene = "Main", nodeId = sheen, component = "colliders", settings = new { shapes = new[] { new { shape = "ConvexPieces", surface = "Wood.surfacetype" } } } });

        var list = (await Call(project, "collider_list", new { scene = "Main", nodeId = sheen }));
        Assert.Equal((id.ToString(), 7), (list.GetProperty("bodyId").GetString(), list.GetProperty("shapes").GetArrayLength()));
        Assert.True((await Call(project, "collider_split", new { scene = "Main", nodeId = sheen, index = 0 })).GetProperty("hulls").GetArrayLength() > 0);

        using var world = new PhysicsWorld();
        var root = SceneEditing.Find(project.Load("Main").Scene, id);
        var geometry = new SceneRays(assets);
        var body = PhysicsAuthoring.CreateBody(world, root, root.Components!.Body!, geometry.MeshFor);
        Assert.Equal("Wood.surfacetype", body.FindCollider("Sheen")!.Material.Surface);
        Assert.Null(body.FindCollider("Clear coat")!.Material.Surface);
    }

    private sealed class HeroLight : Behaviour
    {
        public override void Start()
        {
            var light = App.GetLight(Node.Children.Single(child => child.Name == "Key light"))!;
            light.Channels = 1u << 8;
            light.Profile = App.LoadLightProfile("builtin:NarrowSpot");
            Node.Children.Single(child => child.Name == "Sheen").MeshRenderer!.LightChannels = 1u << 8;
        }
    }

    [Fact]
    public void A_script_gives_an_imported_light_channels_and_a_profile()
    {
        var project = Project("empty");
        var assets = Import(project, new() { ImportLights = true, ImportAnimations = false });
        var scene = new Scene();
        var model = assets.Instantiate(scene, Model, null);
        var app = new AppServices(null!, scene, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);
        scene.ResolveSceneProfile = assets.ReadLightProfile;
        using var scripts = new ScriptSession(scene, null!, app, null);
        var lamp = Part(model, "Key light");
        Assert.Equal(LightChannels.All, app.GetLight(lamp)!.Channels);

        scripts.Add(model, new HeroLight());

        Assert.Equal(1u << 8, lamp.Components!.SpotLight!.Channels);
        Assert.Same(app.LoadLightProfile("builtin:NarrowSpot"), app.GetLight(lamp)!.Profile);
        Assert.Equal(1u << 8, Part(model, "Sheen").Components!.MeshRenderer!.LightChannels);
    }

    [Fact]
    public async Task The_2D_tools_edit_the_shapes_of_the_platformer_template()
    {
        var project = Project("2d-platformer");
        var scene = project.Load("Main").Scene;
        var crate = SceneEditing.Traverse(scene.Root).First(node => node.Components is { RigidBody2D: not null, ShadowCaster2D: not null });
        var lamp = SceneEditing.Traverse(scene.Root).First(node => node.Components?.Light2D is { Type: Light2DType.Point });
        var corners = new[] { new[] { -0.5f, -0.5f }, [0.5f, -0.5f], [0.5f, 0.5f], [-0.5f, 0.5f] };

        await Set(crate, "rigidBody2D", new { colliders = new[] { new { shape = "Polygon", points = corners.Select(at => new { x = at[0], y = at[1] }) } } });
        await Set(crate, "shadowCaster2D", new { shape = "Polygon" });
        await Set(lamp, "light2D", new { type = "Freeform" });
        await Edit(crate, "rigidBody2D", new { action = "Move", index = 2, point = new[] { 0.25f, 0.75f } });
        await Edit(crate, "shadowCaster2D", new { action = "Set", points = corners });
        await Edit(lamp, "light2D", new { action = "Insert", index = 1, point = new[] { 0, -5 } });

        scene = project.Load("Main").Scene;
        crate = SceneEditing.Find(scene, crate.Id);
        Assert.Equal(new Vector2(0.25f, 0.75f), crate.Components!.RigidBody2D!.Colliders[0].Outline[2]);
        Assert.Equal(new Vector2(0.5f, 0.5f), crate.Components.ShadowCaster2D!.Points[2]);
        Assert.Contains(new Vector2(0, -5), SceneEditing.Find(scene, lamp.Id).Components!.Light2D!.Points);

        Task Set(Node node, string component, object settings) => Call(project, "component_set", new { scene = "Main", nodeId = node.Id, component, settings });
        Task Edit(Node node, string component, object arguments)
        {
            var all = JsonSerializer.SerializeToNode(arguments)!.AsObject();
            (all["scene"], all["nodeId"], all["component"]) = ("Main", node.Id.ToString(), component);
            return Call(project, "outline_2d_edit", all);
        }
    }

    [Fact]
    public async Task What_an_importer_refuses_is_in_the_problems_list()
    {
        var project = Project("empty");
        var assets = new ProjectAssets(project.Assets);
        File.WriteAllText(Path.Combine(project.Assets, "Broken.ies"), "not a lamp");
        File.WriteAllText(Path.Combine(project.Assets, "Broken.gltf"), "{");
        File.WriteAllText(Path.Combine(project.Assets, "Broken.shader.glsl"), "void surface(inout SurfaceInput i, inout SurfaceOutput o) { o.albedo = nothing; }");
        File.WriteAllText(Path.Combine(project.Assets, "Broken.atlas"), """{ "images": ["Gone.png"] }""");
        assets.WriteMaterial("Broken.material.json", new() { Shader = "Broken.shader.glsl" }, overwrite: false);

        var problems = (await Call(project, "problems_list", new { })).GetProperty("problems").GetRawText();

        Assert.All(["Broken.ies", "Broken.gltf", "Broken.shader.glsl", "Broken.atlas"], file => Assert.Contains(file, problems));
    }
}

/// <summary>The same, in pictures of a game in a process of its own, so they run beside other tests.</summary>
public sealed class FeatureMeetingPictureTests : FeatureMeetingProject
{
    [GraphicsFact]
    public async Task A_custom_shader_draws_the_vertex_colours_of_a_model_with_instances_and_overrides()
    {
        var project = Project("empty");
        var assets = Import(project, new() { ImportAnimations = false });
        WriteShaders(assets);
        project.Edit("Main", null, scene =>
        {
            var model = assets.Instantiate(scene, Model, null);
            foreach (var child in model.Children) child.Visible = child.Name == "Vertex colors";
            return 0;
        });

        var full = await Brightness(new() { Material = MaterialAssets.Prefix + Rust });
        var half = await Brightness(new() { Material = MaterialAssets.Prefix + Worn });
        var none = await Brightness(new() { Material = MaterialAssets.Prefix + Worn, Overrides = new() { ShaderParameters = new ShaderValues().With("strength", 0f) } });

        Assert.True(full.Coloured > 200, $"The vertex colours do not reach the shader: {full}.");
        // The sky around the part is in all three pictures.
        Assert.True(full.Sum > half.Sum * 1.05 && half.Sum > none.Sum * 1.2, $"The instance or the override does not change the picture: {full}, {half}, {none}.");

        async Task<(double Sum, int Coloured)> Brightness(MeshRendererSettings drawn)
        {
            project.Edit("Main", project.GetRevision("Main"), scene =>
            {
                var part = SceneEditing.Traverse(scene.Root).Single(node => node.Name == "Vertex colors");
                part.Components = part.Components! with { MeshRenderer = drawn with { Mesh = part.Components.MeshRenderer!.Mesh } };
                return 0;
            });
            var output = $"Captures/{Guid.NewGuid():N}.png";
            var result = await Call(project, "render_capture", new { output, nodes = new[] { "Vertex colors" }, angles = new[] { "front" }, isolate = true });
            var picture = Picture.Load(result.GetProperty("images")[0].GetProperty("output").GetString()!);
            var (sum, coloured) = (0.0, 0);
            for (var y = picture.Height / 4; y < picture.Height * 3 / 4; y++)
                for (var x = picture.Width / 2 - picture.Height / 4; x < picture.Width / 2 + picture.Height / 4; x++)
                {
                    var at = (y * picture.Width + x) * 4;
                    var (r, g, b) = (picture.Rgba[at], picture.Rgba[at + 1], picture.Rgba[at + 2]);
                    sum += r + g + b;
                    if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > 100) coloured++;
                }
            return (sum, coloured);
        }
    }

    /// <summary>Caustics on a floor with a custom shader, on every quality tier, and none for a floor out of the sun's channels.</summary>
    [GraphicsFact]
    public async Task Caustics_fall_on_custom_shaders_in_every_tier_and_follow_the_light_channels()
    {
        var project = Project("empty");
        var assets = new ProjectAssets(project.Assets);
        assets.CreateShader(Rim);
        File.WriteAllText(assets.TextureFile(Rim), "void surface(inout SurfaceInput i, inout SurfaceOutput o) { o.albedo = vec3(0.6); o.roughness = 1.0; }\n");
        assets.WriteMaterial(Rust, new() { Shader = Rim }, overwrite: false);
        project.Edit("Main", null, scene =>
        {
            foreach (var light in scene.Root.Children.Where(node => node.Components?.DirectionalLight is not null).ToArray()) scene.Root.Remove(light);
            scene.Root.Add(new Node("Sun") { Transform = { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -1.3f) }, Components = new() { DirectionalLight = new() { Intensity = 4 } } });
            scene.Root.Add(new Node("Floor")
            {
                Transform = { Position = new(0, -6, 0), Scale = new(60, 1, 60) },
                Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube", Material = MaterialAssets.Prefix + Rust } },
            });
            return scene.Root.Add(new Node("Pool")
            {
                Components = new() { Water = new() { Shape = WaterShape.Infinite, Underwater = new() { Density = 0.1f, LightFade = 0, GodRays = 0, Particles = 0, Distortion = 0, CausticsDepth = 30 } } },
            });
        });
        var folder = Path.Combine(project.PathOnDisk, ScriptSources.TestRoot);
        foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
        File.WriteAllText(Path.Combine(folder, "Checks.cs"), """
            using System.Linq;
            using Vultured.Testing;
            namespace Game;
            public sealed class Checks : GameTest
            {
                [Test(Width = 320, Height = 180)] public async Task Looks()
                {
                    var water = App.GetWater(Scene.Root.Children.Single(node => node.Name == "Pool"))!;
                    var floor = Scene.Root.Children.Single(node => node.Name == "Floor");
                    Scene.MainCamera.Position = new(0, -2, 0);
                    Scene.MainCamera.LookAt(new(0, -8, -4));
                    await Shoot("0 plain");
                    water.Settings = water.Settings with { Underwater = water.Settings.Underwater with { Caustics = 1.5f } };
                    foreach (var tier in App.Quality.Tiers.ToArray()) { App.Quality.Set(tier.Name); await Shoot("1 " + tier.Name); }
                    floor.MeshRenderer!.LightChannels = 2;
                    App.GetLight(Scene.Root.Children.Single(node => node.Name == "Sun"))!.Channels = 1;
                    await Shoot("2 out of the channels");
                }
                private async Task Shoot(string name) { await Frames(40); await Capture(name); }
            }
            """);
        var output = Path.Combine(_root.FullName, "results");

        var test = Assert.Single((await GameTestRunner.Run(project, new(Output: output), CancellationToken.None)).Tests);

        Assert.True(test.Passed, test.Message);
        var contrast = Directory.GetFiles(output, "*.png", SearchOption.AllDirectories).ToDictionary(file => Path.GetFileNameWithoutExtension(file), Contrast);
        var lit = contrast.Where(entry => entry.Key.Contains("1 ")).ToArray();
        var report = string.Join(", ", contrast);
        Assert.True(lit.Length >= 3, report);
        Assert.All(lit, entry => Assert.True(entry.Value > 0.1, report));
        Assert.All(contrast.Except(lit), entry => Assert.True(entry.Value < 0.05, report));

        // How far the brightness of the floor strays from its average.
        static double Contrast(string file)
        {
            var picture = Picture.Load(file);
            var light = Enumerable.Range(0, picture.Width * picture.Height).Select(at => (double)picture.Rgba[at * 4 + 1]).ToArray();
            var mean = light.Average();
            return Math.Sqrt(light.Average(value => (value - mean) * (value - mean))) / Math.Max(mean, 1);
        }
    }
}
