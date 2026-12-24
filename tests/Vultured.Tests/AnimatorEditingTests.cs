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
        // A model without settings would get levels of detail when it is reimported.
        _assets.SetImportSettings("ribbon.glb", _assets.ImportSettings("ribbon.glb") with { Model = new() });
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

    [Fact]
    public void The_component_takes_constraints_and_refuses_what_the_running_animator_would_leave_out()
    {
        var scene = new Scene();
        var root = _assets.Instantiate(scene, "ribbon.glb", null);
        var target = scene.Root.Add(new Node("Bird"));
        var model = _assets.Read("ribbon.glb");
        var bone = model.Nodes[model.Skins[0].Joints[^1]].Name;
        Set($$"""{ "constraints": [{ "name": "Look", "kind": "LookAt", "bone": "{{bone}}", "targetNode": "{{target.Id}}", "maxYaw": 60 }] }""");
        var before = root.Components!.Animator!;
        Assert.Equal(("Look", 60f, target.Id.ToString()), (before.Constraints![0].Name, before.Constraints[0].MaxYaw, before.Constraints[0].TargetNode));

        foreach (var constraint in new[]
        {
            $$"""{ "name": "", "kind": "LookAt", "bone": "{{bone}}" }""",
            """{ "name": "Look", "kind": "LookAt", "bone": "Tail" }""",
            """{ "name": "Look", "kind": "LookAt" }""",
            $$"""{ "name": "Look", "kind": "LookAt", "bone": "{{bone}}", "bones": 40 }""",
            $$"""{ "name": "Look", "kind": "LookAt", "bone": "{{bone}}", "weight": 2 }""",
            $$"""{ "name": "Look", "kind": "LookAt", "bone": "{{bone}}", "targetNode": "Bird" }""",
            """{ "name": "Feet", "kind": "FootPlacement" }""",
        }) Assert.Throws<ArgumentException>(() => Set($$"""{ "constraints": [{{constraint}}] }"""));
        Assert.Equal(before, root.Components!.Animator);

        // A preset is used on other models and in other scenes, so it keeps the settings and not the target.
        var preset = ComponentPresets.Save(_assets, "Gaze", ComponentEditing.Find("animator"), before, overwrite: false);
        Assert.Null(preset.Values["constraints"]![0]!["targetNode"]);
        Assert.Equal(60, preset.Values["constraints"]![0]!["maxYaw"]!.GetValue<float>());

        // The target may be deleted later; the Animator can still be edited.
        scene.Root.Remove(target);
        Set("""{ "speed": 0.5 }""");
        Assert.Equal(before.Constraints, root.Components!.Animator!.Constraints);

        void Set(string patch) => ComponentEditing.Find("animator").Set(root, System.Text.Json.Nodes.JsonNode.Parse(patch)!.AsObject(), _assets);
    }

    [Fact]
    public void A_duplicate_aims_at_its_own_target()
    {
        var scene = new Scene();
        var root = scene.Root.Add(new Node("Figure"));
        var (cup, outside) = (root.Add(new Node("Cup")), scene.Root.Add(new Node("Pole")));
        root.Components = new() { Animator = new() { Constraints = [new() { Name = "Hand", Bone = "Hand", TargetNode = cup.Id.ToString(), PoleNode = outside.Id.ToString() }] } };
        var copy = Vultured.Player.NodeClipboard.Duplicate(scene, root.Id);
        // Duplicated in the editor, and spawned while the game runs.
        foreach (var made in new[] { copy, new NodeCopy(root).Root })
        {
            var constraint = made.Components!.Animator!.Constraints![0];
            Assert.Equal((made.Find("Cup")!.Id.ToString(), outside.Id.ToString()), (constraint.TargetNode, constraint.PoleNode));
        }
    }

    [Theory]
    [InlineData(AnimatorConstraintKind.LookAt, "Head", null)]
    [InlineData(AnimatorConstraintKind.TwoBoneIk, "Hand", null)]
    [InlineData(AnimatorConstraintKind.FootPlacement, null, "Foot")]
    public void An_added_constraint_starts_on_bones_that_work(AnimatorConstraintKind kind, string? bone, string? foot)
    {
        string[] names = ["Hips", "Head", "HeadEnd", "UpperArm", "LowerArm", "Hand", "UpperLeg", "LowerLeg", "Foot"];
        int[] parents = [-1, 0, 1, 0, 3, 4, 0, 6, 7];
        var model = new ImportedModel("Figure", [.. names.Select((name, index) => new ImportedNode(name, System.Numerics.Vector3.UnitY, System.Numerics.Quaternion.Identity,
            System.Numerics.Vector3.One, parents[index], [.. Enumerable.Range(0, names.Length).Where(child => parents[child] == index)], -1, -1))], [0], [], [], [],
            [new("Skin", [.. Enumerable.Range(0, names.Length)], [.. names.Select(_ => System.Numerics.Matrix4x4.Identity)])], []);
        var added = AnimatorConstraintEditing.Suggest(kind, "New", new AnimationRig(model))!;
        Assert.Equal((bone, foot), (added.Bone, added.Feet?.Single()));
        AnimatorConstraintEditing.Check(new() { Constraints = [added] }, model);
    }

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);
}
