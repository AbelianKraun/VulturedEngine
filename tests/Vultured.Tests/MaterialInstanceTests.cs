using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

public sealed class MaterialInstanceTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("vultured-material-instances-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    // GPU-free stand-ins: the scene only compares these by reference.
    private static T Fake<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    private static Material Parent() => new(null!, null, Vector4.One, default);

    private static AppServices Services(List<IDisposable>? owned = null) =>
        new(null!, null!, null!, null!, null!, null!, null!, null!, null!, resource => owned?.Add(resource), null!, null!, null!, null!);

    private static List<RenderItem> Items(Scene scene)
    {
        var items = new List<RenderItem>();
        scene.CollectRenderItems(items);
        return items;
    }

    private static int Draws(Scene scene)
    {
        var batches = new List<DrawBatch<RenderItem>>();
        DrawBatching.Build<RenderItem>(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Items(scene)), DrawBatching.SameMeshAndMaterial, batches, 0);
        return batches.Count;
    }

    [Fact]
    public void An_instance_follows_its_parents_until_it_sets_a_property_and_again_once_reverted()
    {
        var parent = Parent();
        var middle = new Material(parent);
        var leaf = new Material(middle);
        parent.Roughness = 0.2f;
        middle.Metallic = 0.7f;
        leaf.BaseColor = new(1, 0, 0, 1);

        Assert.Equal((0.2f, 0.7f, new Vector4(1, 0, 0, 1)), (leaf.Roughness, leaf.Metallic, leaf.BaseColor));
        Assert.Equal((MaterialProperties.Metallic, MaterialProperties.BaseColor), (middle.Overridden, leaf.Overridden));
        Assert.Equal(0, parent.Metallic);

        parent.Roughness = 0.9f;
        middle.Metallic = 0.1f;
        Assert.Equal((0.9f, 0.1f), (leaf.Roughness, leaf.Metallic));

        leaf.Revert(MaterialProperties.BaseColor);
        middle.Revert();
        Assert.Equal((Vector4.One, 0f, MaterialProperties.None), (leaf.BaseColor, leaf.Metallic, middle.Overridden));
        Assert.Throws<InvalidOperationException>(() => parent.Revert());
    }

    [Fact]
    public void An_instance_can_set_one_part_of_the_UV_transform()
    {
        var parent = Parent();
        parent.Uv = new() { Tiling = new(2, 2), Offset = new(0.5f, 0) };
        var instance = new Material(parent);
        instance.SetUv(new() { Tiling = new(9, 9), Rotation = 1 }, MaterialProperties.UvRotation);

        parent.Uv = parent.Uv with { Tiling = new(3, 3) };

        Assert.Equal(new UvTransform { Tiling = new(3, 3), Offset = new(0.5f, 0), Rotation = 1 }, instance.Uv);
    }

    [Fact]
    public void A_behaviour_makes_instances_and_overrides_what_one_node_draws()
    {
        var owned = new List<IDisposable>();
        var parent = Parent();
        parent.Roughness = 0.8f;
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Ball", Fake<Mesh>(), parent));
        var other = scene.Root.Add(new Node("Other", node.MeshRenderer!.Mesh, parent));
        using var scripts = new ScriptSession(scene, null!, Services(owned), null);

        var script = scripts.Add(node, new Painter());
        Assert.Same(parent, node.MeshRenderer.Material!.Parent);
        Assert.Contains(node.MeshRenderer.Material, owned);
        var values = script.App.GetMaterialValues(node)!.Value;
        Assert.Equal((new Vector4(0, 0, 1, 1), 0.8f, 0.4f), (values.BaseColor, values.Roughness, values.Metallic));

        scripts.Update(new Time());
        values = script.App.GetMaterialValues(node)!.Value;
        Assert.Equal((new Vector4(0, 1, 0, 1), 0.25f, new Vector2(0.5f, 0)), (values.BaseColor, values.Roughness, values.Uv.Offset));
        Assert.Equal(0.8f, script.App.GetMaterialValues(other)!.Value.Roughness);
        var drawn = Items(scene).Single(item => item.MotionKey == node);
        Assert.Equal(new Vector4(0.4f, 0.25f, 0, 0), SurfaceConstants.For(in drawn).Factors);
        Assert.Equal(new Vector4(0, 1, 0, 1), SurfaceConstants.For(in drawn).BaseColor);

        Assert.True(scripts.Remove(script));
        Assert.Null(node.MeshRenderer.Overrides);
        Assert.Equal((0.8f, 0.4f), (script.App.GetMaterialValues(node)!.Value.Roughness, node.MeshRenderer.Values!.Value.Metallic));
        Assert.Throws<ArgumentException>(() => script.App.SetMaterialOverrides(scene.Root, new()));
    }

    private sealed class Painter : Behaviour
    {
        public override void Start()
        {
            var instance = App.CreateMaterialInstance(Node.MeshRenderer!.Material!);
            instance.BaseColor = new(0, 0, 1, 1);
            Node.MeshRenderer.Material = instance;
            App.SetMaterialOverrides(Node, new() { Metallic = 0.4f });
            instance.Metallic = 0.4f;
        }

        public override void Update(Time time)
        {
            App.SetMaterialOverrides(Node, App.GetMaterialOverrides(Node)! with
            {
                BaseColor = new(0, 1, 0, 1), Roughness = 0.25f, UvOffset = new(0.5f, 0),
            });
        }

        public override void Stop() => App.ClearMaterialOverrides(Node);
    }

    [Fact]
    public void Objects_that_differ_in_numbers_and_colours_share_a_draw_and_a_swapped_texture_takes_one_more()
    {
        var parent = Parent();
        var mesh = Fake<Mesh>();
        var scene = new Scene();
        for (var index = 0; index < 10; index++)
            scene.Root.Add(new Node($"Ball {index}", mesh, parent)).MeshRenderer!.Overrides =
                new() { BaseColor = new(index / 10f, 0, 0, 1), Roughness = index / 10f, UvOffset = new(index, 0), EmissiveColor = new(index) };
        var instance = new Material(new Material(parent) { Roughness = 0.1f }) { Metallic = 1 };
        scene.Root.Add(new Node("Instance", mesh, instance));

        Assert.Equal(1, Draws(scene));
        Assert.Equal(11, Items(scene).Select(item => item.Values).Distinct().Count());

        // Settings a pipeline or a draw is made from keep a call of their own.
        instance.ShadingModel = ShadingModel.Toon;
        Assert.Equal(2, Draws(scene));
        instance.Revert(MaterialProperties.ShadingModel);
        Assert.Equal(1, Draws(scene));

        // Two nodes swap in the same texture: the renderer finds equal maps on both.
        var texture = Fake<Texture>();
        foreach (var node in scene.Root.Children.Take(2))
            node.MeshRenderer!.Overrides = node.MeshRenderer.Overrides!.With(MaterialMap.Albedo, texture);
        var swapped = Items(scene).Where(item => item.Swapped is not null).ToArray();
        Assert.Equal(2, swapped.Length);
        Assert.Equal(swapped[0].Swapped!.Maps, swapped[1].Swapped!.Maps);
        Assert.Same(texture, swapped[0].Swapped!.Maps.Albedo);
    }

    [Fact]
    public void Every_material_setting_can_be_inherited()
    {
        foreach (var property in typeof(SurfaceSettings).GetProperties(BindingFlags.Instance | BindingFlags.Public)
                     .Where(property => property.CanWrite && property.Name is not (nameof(SurfaceSettings.Parent) or nameof(SurfaceSettings.Overridden)
                         // Each value inherits on its own: ShaderAssetTests.
                         or nameof(SurfaceSettings.ShaderParameters) or nameof(SurfaceSettings.InheritedShaderParameters))))
        {
            Assert.True(Enum.TryParse<MaterialProperties>(property.Name, out var flag), $"{property.Name} has no flag");
            var parent = new SurfaceSettings();
            property.SetValue(parent, Other(property.PropertyType, property.GetValue(parent)));
            var child = new SurfaceSettings { Parent = "Parent.material.json" };
            Assert.Equal(property.GetValue(parent), property.GetValue(child.Over(parent)));
            Assert.Equal(property.GetValue(child), property.GetValue((child with { Overridden = flag }).Over(parent)));
            Assert.Equal(property.GetValue(child), property.GetValue(child.Over(new())));
        }

        static object Other(Type type, object? value) => value switch
        {
            float number => number + 0.25f,
            int number => number + 1,
            bool flag => !flag,
            Enum choice => Enum.GetValues(type).Cast<object>().First(other => !other.Equals(choice)),
            Vector2 vector => vector + Vector2.One,
            Vector3 vector => vector + Vector3.One,
            Vector4 vector => vector + Vector4.One,
            _ when type == typeof(string) => "other.png",
            _ when type == typeof(MaterialLayers) => MaterialLayers.Default with { ClearCoat = 1 },
            _ => new SurfaceGraph([new(SurfaceOperator.Constant, Vector3.One)], Color: 0),
        };
    }

    private Workspace Project()
    {
        var workspace = new Workspace(_directory);
        workspace.Initialize("Materials");
        return workspace;
    }

    [Fact]
    public void An_instance_asset_stores_what_it_overrides_and_reads_the_rest_through_the_chain()
    {
        var assets = new ProjectAssets(Project().Assets);
        assets.WriteMaterial("Metal.material.json", new() { Metallic = 1, Roughness = 0.3f, UvTiling = new(2, 2) }, overwrite: false);
        assets.WriteMaterial("Rusty.material.json", new() { Parent = "Metal.material.json", Roughness = 0.9f, Overridden = MaterialProperties.Roughness }, false);
        assets.WriteMaterial("Red.material.json", new() { Parent = "Rusty.material.json", BaseColor = new(1, 0, 0, 1), Overridden = MaterialProperties.BaseColor }, false);

        var stored = JsonNode.Parse(File.ReadAllText(assets.TextureFile("Red.material.json")))!.AsObject();
        Assert.Equal(["baseColor", "parent"], stored.Select(entry => entry.Key).Order(StringComparer.Ordinal));
        var red = assets.ReadMaterial("Red.material.json");
        Assert.Equal((1f, 0.9f, new Vector2(2, 2), new Vector4(1, 0, 0, 1)), (red.Metallic, red.Roughness, red.UvTiling, red.BaseColor));
        Assert.Equal(["Rusty.material.json", "Metal.material.json"], assets.MaterialParents("Red.material.json"));

        assets.WriteMaterial("Metal.material.json", new() { Metallic = 0.5f, Roughness = 0.1f }, overwrite: true);
        red = assets.ReadMaterial("Red.material.json");
        Assert.Equal((0.5f, 0.9f, Vector2.One), (red.Metallic, red.Roughness, red.UvTiling));

        Assert.Equal(0.1f, assets.RevertMaterial("Rusty.material.json", MaterialProperties.Roughness).Roughness);
        Assert.Equal(0.1f, assets.ReadMaterial("Red.material.json").Roughness);
    }

    [Fact]
    public void An_instance_cooks_again_when_its_parent_changes_and_ships_with_it()
    {
        var assets = new ProjectAssets(Project().Assets);
        assets.WriteMaterial("Base.material.json", new() { Roughness = 0.3f }, overwrite: false);
        var key = assets.CreateMaterialInstance("Base.material.json");
        Assert.Equal("Base-instance.material.json", key);
        Assert.Equal("Base-instance-2.material.json", assets.CreateMaterialInstance("Base.material.json"));
        var cooked = ((MaterialAsset)assets.LoadImported(key)).Surface;
        Assert.Equal(("Base.material.json", 0.3f), (cooked.Parent, cooked.Roughness));

        assets.WriteMaterial("Base.material.json", new() { Roughness = 0.6f }, overwrite: true);

        Assert.Equal(0.6f, ((MaterialAsset)assets.LoadImported(key)).Surface.Roughness);
        Assert.Contains(new BuildAsset("Base.material.json", BuildAssetKind.Native), BuildDependencies.ForMaterial(key, assets));
        assets.MoveAsset("Base.material.json", "Shared.material.json");
        Assert.Equal("Shared.material.json", assets.ReadMaterial(key).Parent);
        Assert.Contains("Assets/" + key, assets.ReferencesTo("Shared.material.json"));
    }

    [Fact]
    public void A_missing_parent_and_a_circle_are_reported_by_name()
    {
        var assets = new ProjectAssets(Project().Assets);
        assets.WriteMaterial("A.material.json", new(), overwrite: false);
        assets.WriteMaterial("B.material.json", new() { Parent = "A.material.json" }, false);

        var circle = Assert.Throws<InvalidDataException>(() => assets.WriteMaterial("A.material.json", new() { Parent = "B.material.json" }, true));
        Assert.Contains("A.material.json -> B.material.json -> A.material.json", circle.Message);
        File.WriteAllText(assets.TextureFile("A.material.json"), """{"parent":"A.material.json"}""");
        Assert.Throws<InvalidDataException>(() => assets.ReadMaterial("B.material.json"));
        File.Delete(assets.TextureFile("A.material.json"));
        var missing = Assert.ThrowsAny<FileNotFoundException>(() => assets.ReadMaterial("B.material.json"));
        Assert.Contains("'A.material.json'", missing.Message);
    }

    [Fact]
    public void Materials_and_scenes_saved_before_instances_read_and_write_the_same()
    {
        var project = Project();
        var assets = new ProjectAssets(project.Assets);
        const string old = """{"albedo":null,"metallic":0.75,"roughness":0.2,"alphaMode":"Mask","baseColor":{"x":1,"y":0.5,"z":0,"w":1}}""";
        File.WriteAllText(assets.TextureFile("Old.material.json"), old);
        var settings = assets.ReadMaterial("Old.material.json");
        Assert.Equal(new SurfaceSettings { Metallic = 0.75f, Roughness = 0.2f, AlphaMode = AlphaMode.Mask, BaseColor = new(1, 0.5f, 0, 1) }, settings);
        assets.WriteMaterial("Old.material.json", settings, overwrite: true);
        var saved = File.ReadAllText(assets.TextureFile("Old.material.json"));
        Assert.DoesNotContain("parent", saved);
        Assert.DoesNotContain("overridden", saved);

        var scene = new Scene();
        scene.Root.Add(new Node("Plain")).Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" }, Surface = settings };
        var json = SceneSerializer.Save(scene);
        Assert.DoesNotContain("overrides", json);
        Assert.DoesNotContain("overridden", json);
        Assert.Equal(json, SceneSerializer.Save(Workspace.Decode(json)));
    }

    [Fact]
    public void Overrides_are_saved_with_the_node_and_edited_like_any_component()
    {
        var assets = new ProjectAssets(Project().Assets);
        var type = ComponentEditing.Find("meshRenderer");
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Ball"));
        node.Components = new() { MeshRenderer = new() { Mesh = "builtin:Sphere" } };

        type.Set(node, JsonNode.Parse("""{"overrides":{"roughness":0.25,"baseColor":{"x":1,"y":0,"z":0,"w":1}}}""")!.AsObject(), assets);
        type.Set(node, JsonNode.Parse("""{"overrides":{"metallic":1}}""")!.AsObject(), assets);
        var expected = new MaterialOverrides { Roughness = 0.25f, BaseColor = new(1, 0, 0, 1), Metallic = 1 };
        Assert.Equal(expected, node.MeshRenderer!.Overrides);
        Assert.Equal(expected, Workspace.Decode(SceneSerializer.Save(scene)).Root.Children[0].MeshRenderer!.Overrides);

        Assert.Throws<ArgumentException>(() => type.Set(node, JsonNode.Parse("""{"overrides":{"roughness":2}}""")!.AsObject(), assets));
        Assert.Throws<ArgumentException>(() => type.Set(node, JsonNode.Parse("""{"overrides":{"shine":1}}""")!.AsObject(), assets));
        type.Set(node, JsonNode.Parse("""{"overrides":{"roughness":null,"metallic":null,"baseColor":null}}""")!.AsObject(), assets);
        Assert.Null(node.MeshRenderer.Overrides);
    }

    [Fact]
    public async Task Commands_write_and_revert_an_instance()
    {
        var project = Project();
        await Call("material_asset_write", new { asset = "Base.material.json", settings = new { roughness = 0.4, metallic = 1 } });

        var written = await Call("material_asset_write", new { asset = "Child.material.json", settings = new { parent = "Base.material.json", roughness = 0.8 } });
        Assert.Equal("Roughness", written.GetProperty("settings").GetProperty("overridden").GetString());
        Assert.Equal(1, written.GetProperty("settings").GetProperty("metallic").GetSingle());

        // What a read gives can be written back.
        await Call("material_asset_write", new { asset = "Child.material.json", overwrite = true, settings = await Call("material_asset_read", new { asset = "Child.material.json" }) });
        var reverted = await Call("material_asset_revert", new { asset = "Child.material.json", properties = new[] { "roughness" } });
        Assert.Equal(("None", 0.4f), (reverted.GetProperty("overridden").GetString(), reverted.GetProperty("roughness").GetSingle()));
        await Call("material_asset_write", new { asset = "Child.material.json", overwrite = true, settings = reverted });
        Assert.Equal(MaterialProperties.None, new ProjectAssets(project.Assets).ReadMaterial("Child.material.json").Overridden);

        async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
            await new EditorTools(project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);
    }

    [Fact]
    public void Giving_a_material_a_parent_keeps_what_it_shows()
    {
        var assets = new ProjectAssets(Project().Assets);
        assets.WriteMaterial("Base.material.json", new() { Roughness = 0.4f, Metallic = 1 }, overwrite: false);
        var own = new SurfaceSettings { Roughness = 0.4f, Metallic = 0.2f };

        var child = assets.ChangeMaterialParent("Own.material.json", own, "Base.material.json");
        Assert.Equal(MaterialProperties.Metallic, child.Overridden);
        Assert.Equal(own, assets.ChangeMaterialParent("Own.material.json", child, null));
    }

    [Fact]
    public void Each_part_of_an_imported_model_is_a_slot_with_its_own_overrides()
    {
        var parent = Parent();
        var car = new Node("Car");
        var body = car.Add(new Node("Car part 0", Fake<Mesh>(), parent));
        car.Add(new Node("Wheel", Fake<Mesh>(), parent));
        var glass = car.Add(new Node("Car part 1", Fake<Mesh>(), parent));
        var app = Services();

        Assert.Equal([body, glass], app.GetMaterialSlots(car));
        Assert.Equal([glass], app.GetMaterialSlots(glass));
        app.SetMaterialOverrides(app.GetMaterialSlots(car)[1], new() { Roughness = 0 });
        Assert.Equal((0.5f, 0f), (app.GetMaterialValues(body)!.Value.Roughness, app.GetMaterialValues(glass)!.Value.Roughness));
    }

    [Fact]
    public void An_instance_of_a_custom_shader_keeps_its_own_toon_shading_and_outline()
    {
        var parent = Fake<CustomMaterial>();
        var mesh = Fake<Mesh>();
        var scene = new Scene();
        var instance = new Material(parent) { ShadingModel = ShadingModel.Toon, ToonBands = 4, OutlineWidth = 4, OutlineColor = Vector3.UnitX };
        scene.Root.Add(new Node("Parent", mesh, parent));
        scene.Root.Add(new Node("Instance", mesh, instance));

        var items = Items(scene);
        Assert.Same(parent, items[1].Material);
        Assert.Equal((-1f, 0f), (items[0].Toon.X, items[0].Outline.W));
        Assert.Equal((4f, new Vector4(1, 0, 0, 4)), (items[1].Toon.X, items[1].Outline));
        Assert.Equal(2, Draws(scene));
        instance.Revert();
        Assert.Equal(1, Draws(scene));
    }

    [Fact]
    public void Overrides_that_change_every_frame_resolve_their_textures_once()
    {
        var resolved = new List<string>();
        var scene = new Scene { ResolveSceneTexture = (key, _) => { resolved.Add(key); throw new InvalidDataException("Not an image."); } };
        var renderer = scene.Root.Add(new Node("Ball", Fake<Mesh>(), Parent())).MeshRenderer!;
        for (var frame = 0; frame < 5; frame++)
        {
            renderer.Overrides = (renderer.Overrides ?? new() { Albedo = "Broken.png" }) with { Roughness = frame / 5f };
            Items(scene);
        }
        Assert.Equal(["Broken.png"], resolved);

        renderer.Overrides = renderer.Overrides! with { Albedo = "Other.png" };
        Items(scene);
        Assert.Equal(["Broken.png", "Other.png"], resolved);
    }

    [Fact]
    public void An_instance_without_its_parent_still_opens_and_takes_another()
    {
        var assets = new ProjectAssets(Project().Assets);
        assets.WriteMaterial("Base.material.json", new() { Metallic = 1 }, overwrite: false);
        assets.WriteMaterial("Other.material.json", new() { Metallic = 0.5f }, overwrite: false);
        assets.WriteMaterial("Child.material.json", new() { Parent = "Base.material.json", Roughness = 0.9f, Overridden = MaterialProperties.Roughness }, false);
        File.Delete(assets.TextureFile("Base.material.json"));

        var settings = assets.ReadMaterial("Child.material.json", out var problem);
        Assert.Contains("'Base.material.json'", problem);
        Assert.Equal((0.9f, MaterialProperties.Roughness), (settings.Roughness, settings.Overridden));

        assets.WriteMaterial("Child.material.json", assets.ChangeMaterialParent("Child.material.json", settings, "Other.material.json"), overwrite: true);
        settings = assets.ReadMaterial("Child.material.json", out problem);
        Assert.Null(problem);
        Assert.Equal((0.9f, 0.5f), (settings.Roughness, settings.Metallic));
    }
}
