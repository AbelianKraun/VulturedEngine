using System.Numerics;
using System.Runtime.CompilerServices;
using Vultured.Editor;

namespace Vultured.Tests;

public sealed class EditorAssetTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("vultured-assets-").FullName;

    [Fact]
    public void TerrainGestureCommitsOnceAndPreservesCurrentPaintingAndScatter()
    {
        var assets = new ProjectAssets(Project().Assets);
        var scene = new Scene { Landscape = new() };
        var edit = new TerrainEdit(scene);
        edit.Update(edit.Value with { Height = 12 });
        edit.Update(edit.Value with { Height = 14 });
        LandscapeBrush[] strokes = [new(0, new(1, 2), 3, .7f, .5f)];
        var scatter = new ScatterBrush(Seed: 93);
        scene.Landscape = scene.Landscape with { Brushes = strokes, Scatter = scatter };
        var commits = 0;
        edit.Commit(assets, Apply);
        edit.Commit(assets, Apply);
        Assert.Equal(1, commits);
        Assert.Null(edit.Error);
        Assert.False(edit.Changed);
        Assert.Equal(14, scene.Landscape.Height);
        Assert.Same(strokes, scene.Landscape.Brushes);
        Assert.Same(scatter, scene.Landscape.Scatter);

        void Apply(LandscapeSettings settings)
        {
            commits++;
            scene.Landscape = settings;
        }
    }

    [Fact]
    public void InvalidTerrainStaysEditableWithoutReplacingTheSavedHeightfield()
    {
        var assets = new ProjectAssets(Project().Assets);
        var scene = new Scene { Landscape = new() };
        var edit = new TerrainEdit(scene);
        var before = SceneSerializer.Save(scene);
        edit.Update(edit.Value with { Samples = 128 });
        edit.Commit(assets, _ => Assert.Fail("Invalid dimensions should not reach the renderer."));
        Assert.Contains("heightfield", edit.Error);
        Assert.Equal(before, SceneSerializer.Save(scene));
        Assert.Equal(128, edit.Value.Samples);
        edit.Update(edit.Value with { Samples = 257 });
        edit.Commit(assets, settings => scene.Landscape = settings);
        Assert.Equal(257, scene.Landscape.Samples);
        Assert.Null(edit.Error);
        edit.Update(edit.Value with { Size = -1 });
        edit.Revert();
        Assert.Same(scene.Landscape, edit.Value);
        Assert.False(edit.Changed);
    }

    [Fact]
    public void Prefab_overrides_survive_asset_updates_moves_and_copy()
    {
        var workspace = Project();
        var scene = workspace.Load("Main").Scene;
        var source = scene.Root.Add(new Node("Source"));
        var moved = source.Add(new Node("Follower")
        {
            Components = new() { Follower = new() { PathNode = source.Id.ToString() } },
        });
        source.Add(new Node("Target"));
        var prefabs = workspace.Prefabs;
        prefabs.Create("Base.prefab.json", source);
        var first = prefabs.Instantiate(scene, "Base.prefab.json");
        var second = prefabs.Instantiate(scene, "Base.prefab.json");
        first.Children[0].Transform.Position = Vector3.UnitX;
        var target = second.Children[1];
        target.Add(second.Children[0]).Name = "Renamed";
        prefabs.Apply(second);
        prefabs.Resolve(scene);

        var updated = SceneEditing.Find(scene, first.Id);
        var follower = Assert.Single(Assert.Single(updated.Children).Children);
        Assert.Equal("Renamed", follower.Name);
        Assert.Equal(Vector3.UnitX, follower.Transform.Position);
        Assert.Equal(updated.Id.ToString(), follower.Components!.Follower!.PathNode);
        Assert.Equal(first.Children[0].Id, follower.Id);
        var copy = NodeClipboard.Duplicate(scene, updated.Id);
        prefabs.Resolve(scene);
        copy = SceneEditing.Find(scene, copy.Id);
        var copyFollower = copy.Children[0].Children[0];
        Assert.NotEqual(follower.Id, copyFollower.Id);
        Assert.Equal(copy.Id.ToString(), copyFollower.Components!.Follower!.PathNode);
        Assert.Equal(Vector3.Zero, prefabs.Revert(SceneEditing.Find(scene, updated.Id)).Children[0].Children[0].Transform.Position);
        Assert.Equal("Follower", moved.Name);
    }

    [Fact]
    public void Nested_variant_inherits_base_updates_and_retains_property_overrides()
    {
        var workspace = Project();
        var scene = workspace.Load("Main").Scene;
        var mesh = SceneEditing.Add(scene, null, "Cube", "Cube");
        var prefabs = workspace.Prefabs;
        prefabs.Create("Shape.prefab.json", mesh);
        var variant = prefabs.Instantiate(scene, "Shape.prefab.json");
        variant.Transform.Scale = new Vector3(2);
        prefabs.Create("Variant.prefab.json", variant);
        var holder = scene.Root.Add(new Node("Holder"));
        var nested = prefabs.Instantiate(scene, "Variant.prefab.json", holder.Id);
        prefabs.Create("Group.prefab.json", holder);
        var group = prefabs.Instantiate(scene, "Group.prefab.json");

        variant.Transform.Position = Vector3.UnitZ;
        variant.Add(new Node("New child"));
        prefabs.Apply(variant, _ => true);
        var snapshot = Workspace.Decode(SceneSerializer.Save(scene));
        prefabs.Resolve(snapshot);
        var updated = Assert.Single(SceneEditing.Find(snapshot, group.Id).Children);
        Assert.Equal(group.Children[0].Id, updated.Id);
        Assert.Equal(new Vector3(2), updated.Transform.Scale);
        Assert.Equal(Vector3.UnitZ, updated.Transform.Position);
        Assert.Equal("New child", Assert.Single(updated.Children).Name);
        var firstRefresh = SceneSerializer.Save(snapshot);
        prefabs.Resolve(snapshot);
        Assert.Equal(firstRefresh, SceneSerializer.Save(snapshot));
        Assert.Equal("Variant.prefab.json", nested.Prefab!.Asset);
    }

    [Fact]
    public void Applying_a_cycle_leaves_the_original_prefab_on_disk()
    {
        var workspace = Project();
        var scene = workspace.Load("Main").Scene;
        var source = scene.Root.Add(new Node("Source"));
        var prefabs = workspace.Prefabs;
        const string key = "Base.prefab.json";
        prefabs.Create(key, source);
        var instance = prefabs.Instantiate(scene, key);
        prefabs.Instantiate(scene, key, instance.Id);
        var assetPath = Path.Combine(workspace.Assets, key);
        var original = File.ReadAllText(assetPath);

        var error = Assert.Throws<InvalidDataException>(() => prefabs.Apply(instance));
        Assert.Contains("Cyclic prefab reference", error.Message);
        Assert.Equal(original, File.ReadAllText(assetPath));
        Assert.Single(instance.Children);
    }

    [Fact]
    public void Additive_loading_preserves_primary_settings_and_remaps_references()
    {
        var workspace = Project();
        var primary = workspace.Load("Main");
        var secondary = workspace.CreateScene("Props", demo: false);
        var prop = SceneEditing.Add(secondary.Scene, null, "Sphere", "Prop");
        prop.Id = primary.Scene.Root.Children[0].Id;
        prop.Add(new Node("Child")
        {
            Components = new() { Follower = new() { PathNode = prop.Id.ToString() } },
        });
        secondary.Scene.CreatePointLight("Lamp", Vector3.Zero, new PointLightSettings());
        secondary.Scene.Rendering.Exposure = 0.1f;
        workspace.Save(secondary.Name, secondary.Scene, secondary.Revision);

        var composed = workspace.Load("Main", ["Main", "Props", "Props"]).Scene;
        var layer = Assert.Single(composed.Root.Children, node => node.Name == "Props");
        var copy = Assert.Single(layer.Children, node => node.Name == "Prop");
        Assert.NotEqual(prop.Id, copy.Id);
        Assert.Equal(copy.Id.ToString(), copy.Children[0].Components!.Follower!.PathNode);
        Assert.Single(SceneEditing.Traverse(composed.Root), node => node.Components?.PointLight is not null);
        Assert.Equal(primary.Scene.MainCameraNode!.Id, composed.MainCameraNode!.Id);
        Assert.Equal(primary.Scene.Rendering.Exposure, composed.Rendering.Exposure);
        Assert.DoesNotContain(workspace.Load("Main").Scene.Root.Children, node => node.Name == "Props");
    }

    [Fact]
    public void Reimport_preserves_the_key_and_leaves_valid_bytes_after_validation_failure()
    {
        var workspace = Project();
        var assets = new ProjectAssets(workspace.Assets);
        var folder = assets.NewFolder("", "Terrain");
        var source = Path.Combine(_directory, "height.raw");
        File.WriteAllBytes(source, new byte[8]);
        var key = assets.ImportFile(source, folder);
        Assert.Equal("Terrain/height.raw", key);
        Assert.Single(assets.ListFiles());
        Assert.Equal(source, assets.ImportSettings(key).Source);

        File.WriteAllBytes(source, [255, 255, 0, 0, 0, 0, 0, 0]);
        assets.Reimport(key);
        Assert.Equal(1, assets.ReadHeightmap(key, out _)[0]);
        var saved = File.ReadAllBytes(assets.TextureFile(key));
        File.WriteAllBytes(source, [1]);
        Assert.ThrowsAny<Exception>(() => assets.Reimport(key));
        Assert.Equal(saved, File.ReadAllBytes(assets.TextureFile(key)));
    }

    [Fact]
    public void Shared_material_settings_and_assignments_round_trip()
    {
        var workspace = Project();
        var assets = new ProjectAssets(workspace.Assets);
        const string key = "Steel.material.json";
        var settings = new SurfaceSettings { Metallic = 0.75f };
        assets.WriteMaterial(key, settings, overwrite: false);
        var file = workspace.Load("Main");
        var cube = file.Scene.Root.Children.Single(node => node.Components?.MeshRenderer?.Mesh == "builtin:Cube");
        assets.AssignMaterial(cube, key);
        workspace.Save(file.Name, file.Scene, file.Revision);
        Assert.Equal(settings, assets.ReadMaterial(key));
        Assert.Equal(MaterialAssets.Prefix + key, SceneEditing.Find(workspace.Load("Main").Scene, cube.Id).Components!.MeshRenderer!.Material);
    }

    [Fact]
    public void Behaviour_can_create_bind_change_and_remove_a_shared_material_name()
    {
        var shared = (Material)RuntimeHelpers.GetUninitializedObject(typeof(Material));
        var project = (Material)RuntimeHelpers.GetUninitializedObject(typeof(Material));
        var services = new AppServices(null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!,
            resolveMaterialAsset: name => name == "Project.material.json" ? project : null);
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Script"));
        var script = new MaterialScript(shared) { App = services, Node = node };
        script.Start();
        Assert.Same(shared, node.MeshRenderer!.Material);
        Assert.Same(shared, node.Children[0].MeshRenderer!.Material);
        Assert.Equal(new Vector4(0, 1, 0, 1), node.MeshRenderer!.Material!.BaseColor);
        script.Update(new Time());
        Assert.Same(project, node.MeshRenderer!.Material);
        Assert.Null(services.Materials.Get("Runtime"));
        Assert.Null(node.Children[0].MeshRenderer!.Material);
    }

    private sealed class MaterialScript(Material shared) : Behaviour
    {
        public override void Start()
        {
            App.Materials.Register("Runtime", shared);
            App.Materials.Assign(Node, "Runtime");
            App.Materials.Assign(Node.Add(new Node("Shared")), "Runtime");
            App.Materials.Get("Runtime")!.BaseColor = new(0, 1, 0, 1);
        }

        public override void Update(Time time)
        {
            App.Materials.Assign(Node, "Project.material.json");
            App.Materials.Assign(Node.Children[0], null);
            App.Materials.Remove("Runtime");
        }
    }

    [Fact]
    public void Bake_sidecars_are_content_addressed_and_loaded_with_the_scene()
    {
        var workspace = Project();
        var original = workspace.Load("Main");
        using var buffer = new MemoryStream();
        BakeAssets.Write(buffer, new NavMesh([]));
        var key = workspace.SaveBake("Main", "navmesh", buffer.ToArray());
        Assert.Equal(key, workspace.SaveBake("Main", "navmesh", buffer.ToArray()));
        Assert.True(File.Exists(Path.Combine(workspace.PathOnDisk, "Scenes", key)));

        original.Scene.Baking = original.Scene.Baking with { NavigationAsset = key, ShowNavigation = true };
        workspace.Save("Main", original.Scene, original.Revision);
        var loaded = workspace.Load("Main").Scene;
        Assert.Equal(original.Scene.Baking, loaded.Baking);
        Assert.NotNull(loaded.Navigation.Mesh);
        Assert.Throws<ArgumentException>(() => workspace.BakePath("../outside.navmesh"));
    }

    private Workspace Project()
    {
        var workspace = new Workspace(_directory);
        workspace.Initialize("Assets");
        return workspace;
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
