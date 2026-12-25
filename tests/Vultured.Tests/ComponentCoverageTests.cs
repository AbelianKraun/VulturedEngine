using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Silk.NET.Input;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>
/// What works on every component, tried on cables, wind zones, spring bones, surfaces and force zones: overrides of a
/// prefab, editing several nodes, presets and the assets of an export.
/// </summary>
public sealed class ComponentCoverageTests : IDisposable
{
    private const string Prefab = "Thing.prefab.json";
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-coverage-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public ComponentCoverageTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Coverage", demo: false);
        _assets = new ProjectAssets(_project.Assets);
        File.WriteAllText(Path.Combine(_project.Assets, "Wood.surfacetype"), """{ "tag": "Hard" }""");
        File.WriteAllText(Path.Combine(_project.Assets, "Ice.surfacetype"), """{ "tag": "Slippery" }""");
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);

    /// <summary>A component, one of its fields, and two values for it.</summary>
    public static TheoryData<string, string, string, string> Fields => new()
    {
        { "cable", "length", "3", "5" },
        { "cable", "mode", "\"Static\"", "\"Simulated\"" },
        { "worldCanvas", "pixelWidth", "640", "800" },
        { "worldCanvas", "surface", "\"Mesh\"", "\"Quad\"" },
        { "windZone", "strength", "4", "9" },
        { "windZone", "mode", "\"Vortex\"", "\"Radial\"" },
        { "weatherRegion", "profile", "\"Snow\"", "\"Storm\"" },
        { "weatherRegion", "size", """{"x":1,"y":2,"z":3}""", """{"x":4,"y":5,"z":6}""" },
        { "springBones", "weight", "0.25", "0.75" },
        { "springBones", "globalWind", "true", "false" },
        { "morphTargets", "weights", """[{"target":"smile","weight":0.5}]""", """[{"target":"smile","weight":1},{"target":"blink","weight":0.25}]""" },
        { "morphTargets", "expressions", """[]""", """[{"name":"Happy","blend":0.4,"weights":[{"target":"smile","weight":1}]}]""" },
        { "hitboxes", "shapes", """[{"name":"Head","bone":"Head","shape":"Sphere"}]""", """[{"name":"Head","bone":"Head","group":"Weak spot","shape":"Box"}]""" },
        { "hitboxes", "layer", "2", "5" },
        { "animator", "updateRates", """[{"distance":10,"rate":15}]""", """[{"distance":30,"rate":5}]""" },
        { "animator", "culling", "\"Pose\"", "\"Always\"" },
        { "characterRagdoll", "faceUpClip", "\"Moves.glb#Rise\"", "\"Rise\"" },
        { "spriteRig", "orderInLayer", "3", "7" },
        { "spriteRig", "parts", """[{"part":"Hat","sprite":"cap"}]""", """[{"part":"Hat","sprite":"crown","order":3}]""" },
        { "path", "level", "false", "true" },
        { "path", "points", """[{"position":{"x":0,"y":0,"z":0},"scale":1},{"position":{"x":0,"y":0,"z":4},"scale":1}]""", """[{"position":{"x":0,"y":0,"z":0},"scale":1},{"position":{"x":3,"y":1,"z":4},"roll":0.5,"scale":2}]""" },
        { "water", "flowAlong", "false", "true" },
        { "photoMode", "maxDistance", "4", "25" },
        { "photoMode", "allowClips", "false", "true" },
        { "stateMachine", "autoStart", "false", "true" },
        { "stateMachine", "values", """{"speed":2,"open":true}""", """{"speed":3,"open":false}""" },
        { "behaviourTree", "loop", "false", "true" },
        { "dialogue", "distance", "4", "1" },
        { "dialogue", "key", "\"F\"", "\"T\"" },
        { "subtitles", "speaker", "\"Radio\"", "\"Ann\"" },
        { "cutscene", "steps", """[{"action":"Wait","seconds":2}]""", """[{"action":"Line","text":"Hello"},{"action":"Fade","cover":0}]""" },
        { "forceZone", "followWind", "true", "false" },
        { "breakable", "strength", "20", "90" },
        { "breakable", "anchors", "[1,2]", "[5]" },
        { "characterRagdoll", "profile", "\"fighter\"", "\"guard\"" },
        { "characterRagdoll", "getUpAfter", "0.5", "2" },
        { "body", "surface", "\"Wood.surfacetype\"", "\"Ice.surfacetype\"" },
        { "character2D", "moveSpeed", "3", "7" },
        { "body", "density", "500", "900" },
        { "colliders", "shapes", """[{"shape":"Sphere","radius":2}]""", """[{"shape":"Capsule","surface":"Wood.surfacetype"},{"name":"Lid","isTrigger":true}]""" },
        { "pointLight", "profile", "\"builtin:NarrowSpot\"", "\"builtin:WallWasher\"" },
        { "pointLight", "channels", "3", "256" },
        { "spotLight", "useProfileIntensity", "true", "false" },
        { "directionalLight", "shadowChannels", "1", "6" },
        { "meshRenderer", "lightChannels", "2", "4" },
        { "water", "underwater", """{"caustics":0.5}""", """{"caustics":1.5,"density":3,"muffleSound":false}""" },
    };

    [Theory, MemberData(nameof(Fields))]
    public async Task Prefabs_take_and_give_back_a_changed_field(string component, string field, string first, string second)
    {
        var type = ComponentEditing.Find(component);
        var thing = new Node("Parent").Add(new Node("Thing"));
        type.Set(thing, Settings(type, field, first), _assets);
        _project.Prefabs.Create(Prefab, thing);
        var (changed, plain) = (await Instantiate(), await Instantiate());

        _project.Edit("Main", null, scene =>
        {
            var node = SceneEditing.Find(scene, changed);
            Assert.True(new ComponentCard([node.Id], type).Edit([node], field, JsonNode.Parse(second), _assets, new EditHistory(scene)));
            return 0;
        });
        var overridden = Assert.Single((await Call("prefab_overrides", new { scene = "Main", nodeId = changed })).GetProperty("overrides").EnumerateArray(),
            item => !item.GetProperty("placement").GetBoolean());
        Assert.Equal($"components/{component}/{field}", overridden.GetProperty("path").GetString());

        await Call("prefab_apply", new { scene = "Main", nodeId = changed, path = $"components/{component}/{field}" });
        Same(second, Value(plain));

        async Task<Guid> Instantiate() => Guid.Parse((await Call("prefab_instantiate", new { scene = "Main", asset = Prefab })).GetProperty("changed").GetProperty("id").GetString()!);
        JsonNode? Value(Guid id) => Read(type, SceneEditing.Find(_project.Load("Main").Scene, id), field);
    }

    [Theory, MemberData(nameof(Fields))]
    public void Several_nodes_are_edited_together_and_a_preset_keeps_the_field(string component, string field, string first, string second)
    {
        var type = ComponentEditing.Find(component);
        var scene = SceneEditing.NewScene(demo: false);
        var nodes = new[] { first, second }.Select(value =>
        {
            var node = scene.Root.Add(new Node("Thing"));
            type.Set(node, Settings(type, field, value), _assets);
            return node;
        }).ToArray();
        var card = new ComponentCard([.. nodes.Select(node => node.Id)], type);
        Assert.Contains(field, card.Mixed(nodes));
        Assert.True(card.Edit(nodes, field, JsonNode.Parse(second), _assets, new EditHistory(scene)));
        Assert.All(nodes, node => Same(second, Read(type, node, field)));

        ComponentPresets.Save(_assets, "Mine", type, type.Get(nodes[0])!, overwrite: false);
        var fresh = new Node("Fresh");
        type.Set(fresh, ComponentPresets.Find(new ProjectAssets(_project.Assets), "Mine").Values, _assets);
        Same(second, Read(type, fresh, field));
    }

    [Fact]
    public void An_export_carries_the_material_of_a_cable()
    {
        File.WriteAllText(Path.Combine(_project.Assets, "Rope.material.json"), """{ "name": "Rope" }""");
        _project.Edit("Main", null, scene =>
        {
            scene.Root.Add(new Node("Rope") { Components = new() { Cable = new(), MeshRenderer = new() { Material = "Rope.material.json" } } });
            scene.Root.Add(new Node("Wire") { Components = new() { Cable = new() } });
            return 0;
        });
        var shipped = BuildExport.Requested(_project, _assets, [_project.Load("Main")], [], []).ToArray();
        Assert.Contains(shipped, asset => asset.Key == "Rope.material.json");
    }

    [Fact]
    public void A_pad_that_the_browser_reports_rebinds_an_action()
    {
        using var devices = new ScriptedInput("");
        using var input = new InputActions(devices, new([new("Game", true, [new("Jump", InputActionType.Button, [new("Key/Space"), new("Pad/A")])])]));
        // As the page does: it names the pad when it appears and sends its state every frame.
        devices.ConnectGamepad(0, "Wireless Controller (STANDARD GAMEPAD)");
        input.Update(0.02f);
        input.Rebind("Jump", 1, device: InputDeviceKind.Gamepad);
        Hold(ButtonName.X, true);
        input.Update(0.02f);
        Hold(ButtonName.X, false);
        input.Update(0.02f);
        Assert.Equal("Pad/X", input.Action("Jump").Bindings[1].Path);
        Hold(ButtonName.X, true);
        input.Update(0.02f);
        Assert.True(input.Action("Jump").Held);

        void Hold(ButtonName button, bool down) => devices.SetGamepad(0, [(button, down)], Vector2.Zero, Vector2.Zero, 0, 0);
    }

    private static JsonObject Settings(ComponentType type, string field, string value) => new() { [field] = JsonNode.Parse(value) };
    private static JsonNode? Read(ComponentType type, Node node, string field) => JsonSerializer.SerializeToNode(type.Get(node), type.Get(node)!.GetType(), Workspace.Json)![field];

    /// <summary>An object may hold more than expected: the settings left at their defaults.</summary>
    private static void Same(string expected, JsonNode? actual) => Same(JsonNode.Parse(expected), actual);

    private static void Same(JsonNode? expected, JsonNode? actual)
    {
        if (expected is JsonObject fields) foreach (var (name, value) in fields) Same(value, actual![name]);
        else if (expected is JsonArray items)
        {
            Assert.Equal(items.Count, actual!.AsArray().Count);
            for (var index = 0; index < items.Count; index++) Same(items[index], actual[index]);
        }
        else Assert.Equal(expected?.ToJsonString(), actual?.ToJsonString(), ignoreCase: true);
    }
}
