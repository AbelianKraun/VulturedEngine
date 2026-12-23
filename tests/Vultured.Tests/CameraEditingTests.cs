using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Animation;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>Virtual cameras, shake sources and the scene's camera settings through the editor's components and commands.</summary>
public sealed class CameraEditingTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private readonly Workspace _project;

    public CameraEditingTests()
    {
        _project = new(_root.FullName);
        _project.Initialize("Cameras", demo: false);
    }

    public void Dispose() => _root.Delete(true);

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);

    [Fact]
    public async Task Commands_add_cameras_and_set_blends_that_the_saved_scene_keeps()
    {
        var scene = _project.CreateScene("Stage", demo: false);
        var hero = scene.Scene.Root.Add(new Node("Hero"));
        var shot = scene.Scene.Root.Add(new Node("Shot"));
        _project.Save(scene.Name, scene.Scene, scene.Revision);

        await Call("component_set", new
        {
            scene = "Stage", nodeId = shot.Id, component = "virtualCamera",
            settings = new { body = "ThirdPerson", followNode = hero.Id, priority = 30, distance = 6 },
        });
        await Call("component_set", new { scene = "Stage", nodeId = hero.Id, component = "cameraShakeSource", settings = new { strength = 0.8 } });
        await Call("cameras_set", new { scene = "Stage", settings = new { blendSeconds = 0.4, blends = new[] { new { toNode = shot.Id, seconds = 0, ease = "Linear" } } } });

        var saved = _project.Load("Stage").Scene;
        var camera = Scene.AuthoredNodes(saved.Root).Single(node => node.Name == "Shot").Components!.VirtualCamera!;
        Assert.Equal((VirtualCameraBody.ThirdPerson, hero.Id.ToString(), 30, 6f), (camera.Body, camera.FollowNode, camera.Priority, camera.Distance));
        Assert.Equal(0.4f, saved.Cameras.Settings.BlendSeconds);
        Assert.Equal(new CameraBlend { ToNode = shot.Id.ToString(), Seconds = 0, Ease = EaseType.Linear }, Assert.Single(saved.Cameras.Settings.Blends));
        Assert.Equal(0.4, (await Call("scene_inspect", new { scene = "Stage" })).GetProperty("cameras").GetProperty("blendSeconds").GetDouble(), 3);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("cameras_set", new { scene = "Stage", settings = new { blends = new[] { new { toNode = hero.Id } } } }));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("cameras_set", new { scene = "Stage", settings = new { blendTime = 1 } }));
    }

    [Fact]
    public void A_camera_refuses_targets_that_would_chase_it_and_a_node_with_a_Camera()
    {
        var assets = new ProjectAssets(_project.Assets);
        var type = ComponentEditing.Find("virtualCamera");
        var root = new Scene().Root;
        var shot = root.Add(new Node("Shot"));
        var child = shot.Add(new Node("Child"));
        ComponentEditing.AddDefault(shot, type, assets);
        Assert.Equal(new VirtualCameraSettings(), shot.Components!.VirtualCamera);
        Assert.Throws<ArgumentException>(() => type.Set(shot, new() { ["followNode"] = child.Id.ToString() }, assets));
        Assert.Throws<ArgumentException>(() => type.Set(shot, new() { ["lookAtNode"] = Guid.NewGuid().ToString() }, assets));
        Assert.Throws<ArgumentException>(() => type.Set(shot, new() { ["pathNode"] = root.Add(new Node("No path")).Id.ToString() }, assets));
        Assert.NotNull(ComponentEditing.Unavailable(shot, ComponentEditing.Find("camera"), assets));
        var main = root.Add(new Node("Main") { Components = new() { Camera = new() { Main = true } } });
        Assert.NotNull(ComponentEditing.Unavailable(main, type, assets));
    }

    [Fact]
    public void A_deleted_node_does_not_block_the_other_settings()
    {
        var assets = new ProjectAssets(_project.Assets);
        var type = ComponentEditing.Find("virtualCamera");
        var scene = new Scene();
        var hero = scene.Root.Add(new Node("Hero"));
        var gone = scene.CreateVirtualCamera("Gone", default, new());
        var shot = scene.CreateVirtualCamera("Shot", default, new() { FollowNode = hero.Id.ToString(), LookAtNode = hero.Id.ToString() });
        CameraEditing.Set(scene, new() { Blends = [new() { ToNode = gone.Id.ToString(), Seconds = 2 }] });
        scene.Root.Remove(hero);
        scene.Root.Remove(gone);

        type.Set(shot, new() { ["priority"] = 40 }, assets);
        Assert.Equal((40, hero.Id.ToString()), (shot.Components!.VirtualCamera!.Priority, shot.Components.VirtualCamera.FollowNode));
        Assert.Equal(0.3f, CameraEditing.Patch(scene, new() { ["blendSeconds"] = 0.3f }).BlendSeconds);
        Assert.Single(scene.Cameras.Settings.Blends);
        Assert.Empty(CameraEditing.Patch(scene, new() { ["blends"] = null }).Blends);
    }

    [Fact]
    public void The_card_shows_what_the_body_uses_and_the_editor_previews_the_ideal_shot()
    {
        var type = ComponentEditing.Find("virtualCamera");
        Assert.Equal("Field of view (°)", ComponentEditing.FieldLabel(type, "fieldOfView"));
        var root = new Scene().Root;
        var hero = root.Add(new Node("Hero"));
        var shot = root.Add(new Node("Shot")
        {
            Components = new() { VirtualCamera = new() { Body = VirtualCameraBody.ThirdPerson, FollowNode = hero.Id.ToString(), FollowOffset = new(0, 1, 0), Distance = 4, Shoulder = 0, Pitch = 0 } },
        });
        Assert.True(Shows("distance"));
        Assert.False(Shows("dollyStart"));
        Assert.False(Shows("deadZone"));

        hero.Transform.Position = new(2, 0, 0);
        var pose = shot.Runtime.VirtualCamera!.Preview(1.5f)!.Value;
        Assert.Equal(new Vector3(2, 1, 4), pose.Position);
        Assert.Equal(Vector3.Zero, shot.Transform.Position);

        bool Shows(string field) => CameraEditing.Shows(field, type.Serialize(shot.Components!.VirtualCamera!));
    }

    [Fact]
    public void Several_cameras_take_one_edit()
    {
        var assets = new ProjectAssets(_project.Assets);
        var root = new Scene().Root;
        Node[] shots = [.. new[] { 1f, 2f }.Select(x => root.Add(new Node("Shot") { Components = new() { VirtualCamera = new() { FollowOffset = new(x, 1, 1) } } }))];
        ComponentEditing.Apply(shots, ComponentEditing.Find("virtualCamera"), new() { ["followOffset"] = new JsonObject { ["y"] = 5 }, ["priority"] = 3 }, assets);
        Assert.Equal([new(1, 5, 1), new(2, 5, 1)], shots.Select(node => node.Components!.VirtualCamera!.FollowOffset));
        Assert.All(shots, node => Assert.Equal(3, node.Components!.VirtualCamera!.Priority));
    }

    [Fact]
    public void Cameras_in_prefabs_follow_the_nodes_of_their_own_instance()
    {
        var prefabs = new Vultured.Player.PrefabAssets(new ProjectAssets(_project.Assets));
        var scene = SceneEditing.NewScene(demo: false);
        var rig = scene.Root.Add(new Node("Rig"));
        var hero = rig.Add(new Node("Hero") { Components = new() { Path = new() } });
        var id = hero.Id.ToString();
        rig.Add(new Node("Shot") { Components = new() { VirtualCamera = new() { FollowNode = id, LookAtNode = id, PathNode = id } } });
        prefabs.Create("Rig.prefab.json", rig);
        var made = prefabs.Instantiate(scene, "Rig.prefab.json");
        var own = made.Children.Single(node => node.Name == "Hero").Id.ToString();
        Assert.NotEqual(id, own);
        var camera = made.Children.Single(node => node.Name == "Shot").Components!.VirtualCamera!;
        Assert.Equal((own, own, own), (camera.FollowNode, camera.LookAtNode, camera.PathNode));
    }
}
