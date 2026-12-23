using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Sprites in the editor: picking in the scene view, the project tools and what a build carries.</summary>
public sealed class SpriteEditingTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-sprite-editing-").FullName;
    private readonly Workspace _project;

    public SpriteEditingTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Sprites", demo: false);
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    [Fact]
    public void A_click_selects_the_sprite_drawn_on_top()
    {
        var scene = new Scene();
        var near = scene.CreateSprite("Near", new(0, 0, 1), new());
        var far = scene.CreateSprite("Far", Vector3.Zero, new() { OrderInLayer = 1 });
        var camera = new Camera { Position = new(0, 0, 5) };
        camera.LookAt(Vector3.Zero);

        Node? Click(float x) => SpriteEditing.Pick(scene, camera, new Ray(new(x, 0, 5), -Vector3.UnitZ), 100);

        Assert.Same(far, Click(0));
        far.Components = far.Components! with { Sprite = far.Components.Sprite! with { OrderInLayer = 0 } };
        Assert.Same(near, Click(0));
        Assert.Null(Click(0.6f));
    }

    [Fact]
    public async Task Setting_the_layers_keeps_the_sorting_layers_that_are_not_named()
    {
        await Call("project_layers_set", new { settings = new { names = Array.Empty<string>(), tags = Array.Empty<string>(), sortingLayers = new[] { "Back", "Default", "Front" } } });
        await Call("project_layers_set", new { settings = new { names = Array.Empty<string>(), tags = new[] { "Enemy" } } });

        Assert.Equal(["Back", "Default", "Front"], new Workspace(_path).Settings.Layers!.SortingLayers!);
        Assert.Contains("Enemy", new Workspace(_path).Settings.Layers!.Tags);
    }

    [Fact]
    public async Task An_atlas_made_with_the_tools_lists_its_regions_and_follows_the_scene_into_a_build()
    {
        Directory.CreateDirectory(Path.Combine(_project.Assets, "Units"));
        PngEncoder.Save(Path.Combine(_project.Assets, "Units", "knight.png"), 4, 4, Enumerable.Repeat((byte)255, 64).ToArray());

        await Call("sprite_atlas_set", new { asset = "Units.atlas", settings = new { folder = "Units" } });
        var regions = (await Call("sprite_regions", new { asset = "Units.atlas" })).GetProperty("regions");

        Assert.Equal("knight", regions[0].GetProperty("name").GetString());
        var scene = new Scene();
        scene.CreateSprite("Knight", Vector3.Zero, new() { Texture = "Units.atlas", Region = "knight" });
        Assert.Contains(BuildDependencies.ForScene(scene), asset => asset.Key == "Units.atlas");
    }

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);
}
