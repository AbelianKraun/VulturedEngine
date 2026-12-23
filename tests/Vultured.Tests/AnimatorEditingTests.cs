using System.Text.Json;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>Animation events in import settings and the Animator's authored blending, through the editor's own operations.</summary>
public sealed class AnimatorEditingTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-animator-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public AnimatorEditingTests()
    {
        _project = new Workspace(_path);
        Directory.CreateDirectory(_project.Assets);
        _assets = new ProjectAssets(_project.Assets);
        File.WriteAllBytes(_assets.TextureFile("ribbon.glb"), SkinnedGltfFixture.Glb());
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    [Fact]
    public async Task Events_saved_with_the_model_reach_every_animator_that_plays_it()
    {
        var before = _assets.Cook("ribbon.glb");
        await Call("asset_animation_events", new { asset = "ribbon.glb", clip = "Bend", events = new object[] { new { name = "back", time = 0.75f }, new { name = "peak", time = 0.5f } } });
        Assert.NotEqual(before, _assets.Cook("ribbon.glb"));

        var model = _assets.Read("ribbon.glb");
        Assert.Equal([new("peak", 0.5f), new("back", 0.75f)], model.Animations[0].Events);
        var animator = new AnimatorSettings { ClipIndex = 0 }.Create(ModelInstance.Bind(model, ModelHierarchy.CreateHierarchy(model, "ribbon.glb")));
        animator.Advance(0.6f);
        Assert.Equal(["peak"], animator.RaisedEvents.Select(marker => marker.Name));

        var inspected = await Call("asset_model_inspect", new { asset = "ribbon.glb" });
        Assert.Equal(2, inspected.GetProperty("clips")[0].GetProperty("events").GetArrayLength());

        // Reimporting the file keeps them, and removing them gives the first import back.
        _assets.Reimport("ribbon.glb", _assets.TextureFile("ribbon.glb"));
        Assert.Equal(2, _assets.Read("ribbon.glb").Animations[0].Events.Count);
        await Call("asset_animation_events", new { asset = "ribbon.glb", clip = "Bend", events = Array.Empty<object>() });
        Assert.Equal(before, _assets.Cook("ribbon.glb"));
    }

    [Theory]
    [InlineData("Missing", "step", 0.1f)]
    [InlineData("Bend", "", 0.1f)]
    [InlineData("Bend", "step", 99f)]
    [InlineData("Bend", "step", -1f)]
    public void Events_that_could_never_fire_are_refused(string clip, string name, float time)
    {
        Assert.Throws<ArgumentException>(() => _assets.SetAnimationEvents("ribbon.glb", clip, [new(name, time)]));
        Assert.Empty(_assets.Read("ribbon.glb").Animations[0].Events);
    }

    [Fact]
    public void The_component_takes_a_blend_and_refuses_names_the_model_lacks()
    {
        var scene = new Scene();
        var root = _assets.Instantiate(scene, "ribbon.glb", null);
        var bone = _assets.Read("ribbon.glb").Nodes[_assets.Read("ribbon.glb").Skins[0].Joints[0]].Name;
        Set($$"""{ "blendSpaces": [{ "name": "Move", "parameterX": "speed", "points": [{ "clip": "Bend", "x": 1 }] }] }""");
        Set($$"""{ "blendSpace": "Move", "parameters": [{ "name": "speed", "value": 0.5 }], "rootMotion": "Script", "rootBone": "{{bone}}" }""");
        Set($$"""{ "layers": [{ "name": "Top", "motion": "Bend", "weight": 0.5, "additive": true, "mask": ["{{bone}}"] }] }""");
        var before = root.Components!.Animator!;
        Assert.Equal(("Move", 0.5f, "Top"), (before.BlendSpace, before.Parameters![0].Value, before.Layers![0].Name));
        Assert.True(before.Layers[0].Loop);

        foreach (var patch in new[]
        {
            """{ "blendSpace": "Gone" }""",
            """{ "blendSpaces": null }""",
            """{ "blendSpaces": [{ "name": "Move", "points": [] }] }""",
            """{ "blendSpaces": [{ "name": "Move", "points": [{ "clip": "Gone" }] }] }""",
            """{ "layers": [{ "name": "Top", "motion": "Gone" }] }""",
            """{ "layers": [{ "name": "Top", "mask": ["Tail"] }] }""",
            """{ "layers": [{ "name": "Top" }, { "name": "Top" }] }""",
            """{ "layers": [{ "name": "Top", "weight": 2 }] }""",
            """{ "rootBone": "Tail" }""",
        }) Assert.Throws<ArgumentException>(() => Set(patch));
        Assert.Equal(before, root.Components!.Animator);

        void Set(string patch) => ComponentEditing.Find("animator").Set(root, System.Text.Json.Nodes.JsonNode.Parse(patch)!.AsObject(), _assets);
    }

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);
}
