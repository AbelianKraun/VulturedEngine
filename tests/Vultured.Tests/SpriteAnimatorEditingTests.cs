using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>The Sprite animator and Camera 2D components in the editor: tools, cards and undo, on a project on disk.</summary>
public sealed class SpriteAnimatorEditingTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-sprite-clips-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public SpriteAnimatorEditingTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Clips", demo: false);
        _assets = new ProjectAssets(_project.Assets);
        PngEncoder.Save(Path.Combine(_project.Assets, "hero.png"), 64, 16, Enumerable.Repeat((byte)255, 64 * 16 * 4).ToArray());
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    [Fact]
    public async Task The_tools_cut_an_image_give_it_clips_and_put_a_strip_on_a_node()
    {
        await Call("asset_import_configure", new
        {
            asset = "hero.png",
            sprites = new { cellWidth = 16, cellHeight = 16, prefix = "walk_", clips = new[] { new { name = "Idle", loop = "Once", frames = new[] { new { region = "walk_0", duration = 0.4, @event = "blink" } } } } },
        });
        var sheet = await Call("sprite_regions", new { asset = "hero.png" });
        Assert.Equal(4, sheet.GetProperty("regions").GetArrayLength());
        Assert.Equal("blink", sheet.GetProperty("clips")[0].GetProperty("frames")[0].GetProperty("event").GetString());

        const string scene = "Main";
        var node = (await Call("node_add", new { scene, primitive = "Sprite", name = "Hero" })).GetProperty("changed").GetProperty("id").GetString();
        await Call("sprite_clip_strip", new { scene, nodeId = node, name = "Walk", prefix = "walk_", count = 2 });
        await Call("sprite_clip_strip", new { scene, nodeId = node, name = "Run", prefix = "walk_", first = 1, count = 3, framesPerSecond = 20, loop = "PingPong" });
        await Call("sprite_clip_strip", new { scene, nodeId = node, name = "Walk", prefix = "walk_", count = 4 });

        var clips = SceneEditing.Find(_project.Load(scene).Scene, Guid.Parse(node!)).Components!.SpriteAnimator!.Clips;
        Assert.Equal([("Walk", 4), ("Run", 3)], clips.Select(clip => (clip.Name, clip.Frames.Length)));
        Assert.Equal((SpriteLoop.PingPong, 0.05f, "walk_1"), (clips[1].Loop, clips[1].Frames[0].Duration, clips[1].Frames[0].Region));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("sprite_clip_strip", new { scene, nodeId = node, name = "None", count = 0 }));
    }

    [Fact]
    public void The_cards_need_what_they_drive_and_hide_what_the_settings_ignore()
    {
        var (animator, camera) = (ComponentEditing.Find("spriteAnimator"), ComponentEditing.Find("camera2D"));
        var node = new Node("Hero");
        Assert.Equal("Needs a Sprite on this node.", ComponentEditing.Unavailable(node, animator, _assets));
        Assert.Equal("Needs a Camera on this node.", ComponentEditing.Unavailable(node, camera, _assets));
        node.Components = new() { Sprite = new(), Camera = new() };
        Assert.Null(ComponentEditing.Unavailable(node, animator, _assets));
        ComponentEditing.AddDefault(node, camera, _assets);

        string[] Shown() => [.. camera.Fields.Select(field => field.Name).Where(name => EditorApp.ShowsField(node, camera, name, camera.Serialize(camera.Get(node)!)))];
        Assert.Equal(["enabled", "pixelPerfect", "targetNode", "confine"], Shown());
        camera.Set(node, new() { ["pixelPerfect"] = true, ["confine"] = true, ["targetNode"] = Guid.NewGuid().ToString() }, _assets);
        Assert.Equal(camera.Fields.Length, Shown().Length);
        Assert.Equal("Reference width (px)", ComponentEditing.FieldLabel(camera, "referenceWidth"));
        Assert.Throws<ArgumentException>(() => camera.Set(node, new() { ["smoothing"] = -1 }, _assets));
        Assert.Throws<ArgumentException>(() => animator.Set(node, new() { ["clips"] = new JsonArray(new JsonObject { ["name"] = "" }) }, _assets));
    }

    [Fact]
    public void Clips_and_camera_settings_are_edited_on_several_nodes_with_undo()
    {
        var scene = SceneEditing.NewScene(demo: false);
        var nodes = Enumerable.Range(0, 2).Select(index => scene.Root.Add(new Node($"Hero {index}")
        {
            Components = new() { Sprite = new(), SpriteAnimator = new() { Speed = index + 1 }, Camera = new(), Camera2D = new() { DeadZone = new(index, 5) } },
        })).ToArray();
        var history = new EditHistory(scene);
        var clips = JsonSerializer.SerializeToNode(new[] { SpriteClip.FromStrip("Walk", "walk_", 0, 4) }, Workspace.Json);
        Assert.True(new ComponentCard([.. nodes.Select(node => node.Id)], ComponentEditing.Find("spriteAnimator")).Edit(nodes, "clips", clips, _assets, history));
        Assert.True(new ComponentCard([.. nodes.Select(node => node.Id)], ComponentEditing.Find("camera2D"))
            .Edit(nodes, "deadZone", JsonSerializer.SerializeToNode(new Vector2(0, 2), Workspace.Json), _assets, history));

        Assert.All(nodes, node => Assert.Equal(4, Assert.Single(node.Components!.SpriteAnimator!.Clips).Frames.Length));
        Assert.Equal([1f, 2f], nodes.Select(node => node.Components!.SpriteAnimator!.Speed));
        // Only the axis that changed.
        Assert.Equal([new(0, 2), new(1, 2)], nodes.Select(node => node.Components!.Camera2D!.DeadZone));
        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        Assert.Empty(SceneEditing.Find(scene, nodes[0].Id).Components!.SpriteAnimator!.Clips);
    }

    [Fact]
    public void The_start_clip_follows_its_clip_when_that_is_renamed_or_removed()
    {
        _assets.SetImportSettings("hero.png", _assets.ImportSettings("hero.png") with { Sprites = new() { CellWidth = 16, CellHeight = 16, Clips = [SpriteClip.Create("Idle", ["0"], 10)] } });
        var scene = new Scene();
        SpriteClip[] clips = [SpriteClip.Create("Walk", ["0"], 10), SpriteClip.Create("Idle", ["1"], 10)];
        Node[] nodes = [.. new[] { "Walk", "Idle", null }.Select(start => scene.Root.Add(new Node("Hero") { Components = new() { Sprite = new() { Texture = "hero.png" }, SpriteAnimator = new() { Clips = clips, Clip = start } } }))];
        var history = new EditHistory(scene);
        var card = new ComponentCard([.. nodes.Select(node => node.Id)], ComponentEditing.Find("spriteAnimator"));

        Edit([clips[0] with { Name = "Run" }, clips[1]]);
        Assert.Equal(["Run", "Idle", null], Starts());
        Assert.Equal(1, history.Position);

        // The texture has an Idle of its own, which plays once the component's is gone.
        Edit([clips[0] with { Name = "Run" }]);
        Assert.Equal(["Run", "Idle", null], Starts());
        Edit([]);
        Assert.Equal([null, "Idle", null], Starts());

        void Edit(SpriteClip[] next) => Assert.True(card.Edit(nodes, "clips", JsonSerializer.SerializeToNode(next, Workspace.Json), _assets, history));
        IEnumerable<string?> Starts() => nodes.Select(node => node.Components!.SpriteAnimator!.Clip);
    }

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);
}
