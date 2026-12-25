using System.Numerics;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>Dragging assets from the browser into the scene and the hierarchy: placement, the scene changes and their undo.</summary>
public sealed class EditorAssetDropTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("vultured-asset-drop-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public EditorAssetDropTests()
    {
        _project = new Workspace(_directory);
        _project.Initialize("Drops");
        _assets = new ProjectAssets(_project.Assets);
        File.WriteAllBytes(Path.Combine(_project.Assets, "Crate.glb"), MeshGlb.Write(MeshData.Cube(), "Crate"));
        PngEncoder.Save(Path.Combine(_project.Assets, "Brick.png"), 2, 2, new byte[16]);
        File.WriteAllBytes(Path.Combine(_project.Assets, "Hum.wav"), []);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("Props/Crate.glb", "Model")]
    [InlineData("Rock.prefab.json", "Prefab")]
    [InlineData("Stone.material.json", "Material")]
    [InlineData("Scripts/Spin.cs", "Script")]
    [InlineData("Sounds/Hum.wav", "Audio")]
    [InlineData("Brick.png", "Texture")]
    [InlineData("Sky.hdr", "None")]
    public void Each_asset_type_has_its_drop(string key, string kind) => Assert.Equal(kind, AssetDrop.Kind(key).ToString());

    [Fact]
    public void A_dropped_model_rests_on_the_surface_and_falls_back_to_the_ground_plane()
    {
        var bounds = new Aabb(new Vector3(-0.5f, -0.25f, -0.5f), new Vector3(0.5f, 1.75f, 0.5f));
        Near(new Vector3(2, 1.25f, 3), AssetDrop.OnSurface(new(2, 1, 3), Vector3.UnitY, bounds));
        Near(new Vector3(4.5f, 1, 0), AssetDrop.OnSurface(new(4, 1, 0), Vector3.UnitX, bounds));
        Near(new Vector3(1, 0, 0), AssetDrop.OnSurface(new(1, 0, 0), Vector3.UnitY, Aabb.Empty));

        var ground = AssetDrop.Ground(new Ray(new Vector3(0, 4, 0), Vector3.Normalize(new Vector3(0, -1, -1))));
        Near(new Vector3(0, 0, -4), ground!.Value);
        Assert.Null(AssetDrop.Ground(new Ray(new Vector3(0, 4, 0), Vector3.UnitY)));
    }

    [Fact]
    public void A_drop_lands_on_the_nearer_of_the_terrain_and_a_mesh()
    {
        var hill = new Heightfield([.. Enumerable.Repeat(5f, 17 * 17)], 17, 2, new(-16));
        var scene = new Scene();
        var crate = scene.Root.Add(new Node("Crate"));
        crate.AddMeshRenderer(new Mesh(null, MeshData.Cube(), MeshUsage.Static));
        crate.Transform.Position = new(3, 6, 0);
        (Vector3 Point, Vector3 Normal, Node? Node)? Under(float x, float limit = 1000, params Node[] without) =>
            SurfaceSnap.Find(scene, new Ray(new(x, 20, 0), -Vector3.UnitY), without.ToHashSet(), SceneQueries.MeshGeometry, hill, limit);

        var ground = Under(0)!.Value;
        Near(new Vector3(0, 5, 0), ground.Point);
        Near(Vector3.UnitY, ground.Normal);
        Assert.Null(ground.Node);
        Near(new Vector3(3, 6.5f, 0), Under(3)!.Value.Point);
        Assert.Same(crate, Under(3)!.Value.Node);
        Near(new Vector3(3, 5, 0), Under(3, without: crate)!.Value.Point);
        Assert.Null(Under(0, limit: 10));
        crate.Transform.Position = new(3, 2, 0);
        Assert.Null(Under(3)!.Value.Node);
    }

    [Fact]
    public void Hierarchy_rows_split_into_before_inside_and_after_and_the_root_only_takes_children()
    {
        Assert.Equal(HierarchyDropZone.Before, AssetDrop.Zone(101, 100, 120, canBeSibling: true));
        Assert.Equal(HierarchyDropZone.Inside, AssetDrop.Zone(110, 100, 120, canBeSibling: true));
        Assert.Equal(HierarchyDropZone.After, AssetDrop.Zone(119, 100, 120, canBeSibling: true));
        Assert.Equal(HierarchyDropZone.Inside, AssetDrop.Zone(101, 100, 120, canBeSibling: false));
    }

    [Fact]
    public void A_model_dropped_in_the_scene_is_one_undo_step_with_a_mesh_renderer()
    {
        var scene = _project.Load("Main").Scene;
        var history = new EditHistory(scene);
        var count = SceneEditing.Traverse(scene.Root).Count();

        var before = SceneEditState.Capture(scene);
        var node = AssetDrop.Instantiate(_project, _assets, scene, "Crate.glb");
        node.Transform.Position = AssetDrop.OnSurface(new(1, 0, 2), Vector3.UnitY, new Aabb(new(-0.5f), new(0.5f)));
        history.Record("Add Crate", before, SceneEditState.Capture(scene));

        Assert.Same(scene.Root, node.Parent);
        Assert.Contains(SceneEditing.Traverse(node), part => part.Components?.MeshRenderer?.Mesh == "glb:Crate.glb#0");
        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(count, SceneEditing.Traverse(scene.Root).Count());
        history.Jump(1, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(new Vector3(1, 0.5f, 2), SceneEditing.Find(scene, node.Id).Transform.Position);
    }

    [Fact]
    public void A_model_dropped_on_a_hierarchy_row_becomes_its_child_or_its_sibling()
    {
        var scene = _project.Load("Main").Scene;
        var first = scene.Root.Add(new Node("First"));
        var target = scene.Root.Add(new Node("Target"));
        var last = scene.Root.Add(new Node("Last"));

        var child = AssetDrop.Instantiate(_project, _assets, scene, "Crate.glb");
        AssetDrop.Insert(child, target, HierarchyDropZone.Inside);
        var before = AssetDrop.Instantiate(_project, _assets, scene, "Crate.glb");
        AssetDrop.Insert(before, target, HierarchyDropZone.Before);
        var after = AssetDrop.Instantiate(_project, _assets, scene, "Crate.glb");
        AssetDrop.Insert(after, target, HierarchyDropZone.After);

        Assert.Same(target, child.Parent);
        var order = scene.Root.Children.ToList();
        Assert.Equal(order.IndexOf(first) + 1, order.IndexOf(before));
        Assert.Equal(order.IndexOf(target) + 1, order.IndexOf(after));
        Assert.Equal(order.IndexOf(after) + 1, order.IndexOf(last));
    }

    [Fact]
    public void A_prefab_drop_makes_a_linked_instance()
    {
        var scene = _project.Load("Main").Scene;
        _project.Prefabs.Create("Box.prefab.json", SceneEditing.Add(scene, null, "Cube", "Box"));
        var instance = AssetDrop.Instantiate(_project, _assets, scene, "Box.prefab.json");
        Assert.Equal("Box.prefab.json", instance.Prefab!.Asset);
    }

    [Fact]
    public void A_texture_drop_makes_one_material_from_it_and_assigns_it_undoably()
    {
        var scene = _project.Load("Main").Scene;
        var cube = SceneEditing.Add(scene, null, "Cube", "Wall");
        var history = new EditHistory(scene);

        var before = SceneEditState.Capture(scene, [cube]);
        var material = AssetDrop.MaterialFor(_assets, "Brick.png");
        _assets.AssignMaterial(cube, material);
        history.Record("Assign Brick", before, SceneEditState.Capture(scene, [cube]));

        Assert.Equal("Materials/Brick.material.json", material);
        Assert.Equal("Brick.png", _assets.ReadMaterial(material).Albedo);
        Assert.EndsWith(material, cube.Components!.MeshRenderer!.Material);
        Assert.Equal(material, AssetDrop.MaterialFor(_assets, "Brick.png"));
        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        Assert.Equal("builtin:Default", SceneEditing.Find(scene, cube.Id).Components!.MeshRenderer!.Material);
    }

    [Fact]
    public void Textures_with_one_name_in_two_folders_get_a_material_each()
    {
        foreach (var folder in new[] { "Rock", "Wood" })
        {
            Directory.CreateDirectory(Path.Combine(_project.Assets, folder));
            PngEncoder.Save(Path.Combine(_project.Assets, folder, "albedo.png"), 2, 2, new byte[16]);
        }
        var rock = AssetDrop.MaterialFor(_assets, "Rock/albedo.png");
        var wood = AssetDrop.MaterialFor(_assets, "Wood/albedo.png");

        Assert.Equal(("Materials/albedo.material.json", "Materials/albedo-2.material.json"), (rock, wood));
        Assert.Equal("Wood/albedo.png", _assets.ReadMaterial(wood).Albedo);
        Assert.Equal((rock, wood), (AssetDrop.MaterialFor(_assets, "Rock/albedo.png"), AssetDrop.MaterialFor(_assets, "Wood/albedo.png")));

        // A material that cannot be read keeps its name too.
        File.WriteAllText(_assets.TextureFile("Materials/Brick.material.json"), "{");
        Assert.Equal("Materials/Brick-2.material.json", AssetDrop.MaterialFor(_assets, "Brick.png"));
    }

    [Fact]
    public void A_material_goes_to_the_objects_that_draw_a_mesh()
    {
        var mesh = new Node("Crate") { Components = new() { MeshRenderer = new() } };
        Assert.Equal([mesh], AssetDrop.TakingMaterial([new Node("Group"), mesh, new Node("Sound") { Components = new() { Audio = new() } }]));
    }

    [Theory]
    [InlineData(3, 0, "", "Imported 3 files")]
    [InlineData(5, 0, "b.psd: Unsupported", "Imported 4 files, 1 failed: b.psd: Unsupported")]
    [InlineData(0, 2, "", "2 files to import")]
    [InlineData(1, 1, "", "Imported or opened 2 files")]
    public void Several_dropped_files_end_in_one_message(int files, int models, string failure, string expected) =>
        Assert.Equal(expected, AssetDrop.ImportSummary(files, models, failure.Length == 0 ? [] : [failure]));

    [Fact]
    public void An_audio_drop_adds_a_source_to_the_node_or_makes_a_node_for_it()
    {
        var scene = _project.Load("Main").Scene;
        var speaker = scene.Root.Add(new Node("Speaker") { Components = new() { Audio = new() { Loop = true } } });
        AssetDrop.AddAudio(speaker, "Hum.wav");
        Assert.Equal("Hum.wav", speaker.Components!.Audio!.Clip);
        Assert.True(speaker.Components.Audio.Loop);

        var created = AssetDrop.CreateAudioSource(scene, "Sounds/Hum.wav", new Vector3(1, 2, 3));
        Assert.Equal("Hum", created.Name);
        Assert.Equal(new Vector3(1, 2, 3), created.Transform.Position);
        Assert.Equal("Sounds/Hum.wav", created.Components!.Audio!.Clip);
    }

    private static void Near(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 1e-3f, $"Expected {expected}, got {actual}");
}
