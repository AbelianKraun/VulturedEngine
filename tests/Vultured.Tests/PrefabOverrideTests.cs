using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>What prefab instances change in their prefab, prefabs edited as documents, and what the running game sees of both.</summary>
[Collection("Physics")]
public sealed class PrefabOverrideTests : IDisposable
{
    private const string Crate = "Props/Crate.prefab.json";
    private const string Variant = "Props/GoldCrate.prefab.json";
    private const string Stack = "Props/Stack.prefab.json";

    /// <summary>The example script: counts what each prefab put into the level and tidies up the ones it does not know.</summary>
    private sealed class Inventory : Behaviour
    {
        public readonly Dictionary<string, int> Found = [];
        public string? Hit;

        public override void Start()
        {
            foreach (var node in Below(Scene.Root))
                if (node.PrefabSource is { } prefab) Found[prefab] = Found.GetValueOrDefault(prefab) + 1;
        }

        /// <summary>A bullet hits a part of something: the prefab it is an instance of says what.</summary>
        public void Shoot(Node part)
        {
            Hit = part.PrefabRoot?.PrefabSource;
            if (part.PrefabRoot is { } whole) App.Destroy(whole);
        }

        private static IEnumerable<Node> Below(Node node) => node.Children.SelectMany(child => Below(child).Prepend(child));
    }

    private sealed class Lock : Behaviour
    {
        public int Strength = 1;
    }

    private readonly string _directory = Directory.CreateTempSubdirectory("vultured-overrides-").FullName;
    private readonly Workspace _project;

    public PrefabOverrideTests()
    {
        _project = new Workspace(_directory);
        _project.Initialize("Overrides", demo: false);
        Directory.CreateDirectory(Path.Combine(_project.Assets, "Props"));
        var crate = new Node("Parent").Add(new Node("Crate") { Tag = "crate" });
        crate.Behaviours.Add(typeof(Lock).FullName!);
        crate.SetBehaviourField<Lock>(nameof(Lock.Strength), 3);
        crate.Add(new Node("Lamp") { Components = new() { PointLight = new() { Intensity = 5, Range = 10 } } });
        crate.Add(new Node("Lid"));
        _project.Prefabs.Create(Crate, crate);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);

    private async Task<Guid> Instantiate(string asset = Crate, string scene = "Main") =>
        Guid.Parse((await Call("prefab_instantiate", new { scene, asset })).GetProperty("changed").GetProperty("id").GetString()!);

    private Node Read(Guid id, string scene = "Main") => SceneEditing.Find(_project.Load(scene).Scene, id);

    private void Edit(string document, Action<Scene> edit) => _project.Edit(document, null, scene => { edit(scene); return 0; });

    private async Task<string[]> Overrides(Guid id) => [.. (await Call("prefab_overrides", new { scene = "Main", nodeId = id })).GetProperty("overrides")
        .EnumerateArray().Where(item => !item.GetProperty("placement").GetBoolean())
        .Select(item => $"{item.GetProperty("node").GetString()} {item.GetProperty("kind").GetString()} {item.GetProperty("path").GetString()}")];

    private static Node Child(Node node, string name) => node.Children.Single(child => child.Name == name);

    [Fact]
    public async Task Every_kind_of_change_is_listed_and_reverted_one_at_a_time()
    {
        var id = await Instantiate();
        Assert.Empty(await Overrides(id));
        Edit("Main", scene =>
        {
            var crate = SceneEditing.Find(scene, id);
            crate.Transform.Scale = new(2);
            crate.Tag = null;
            crate.SetBehaviourField<Lock>(nameof(Lock.Strength), 9);
            crate.Behaviours.Add("Game.Loot");
            crate.Components = new() { Trail = new() };
            var lamp = Child(crate, "Lamp");
            lamp.Components = new() { PointLight = lamp.Components!.PointLight! with { Intensity = 50 } };
            lamp.Add(new Node("Moth"));
            crate.Remove(Child(crate, "Lid"));
        });

        Assert.Equal(["Crate Added behaviours/Game.Loot", $"Crate Changed behaviourFields/{typeof(Lock).FullName}/Strength", "Crate Added components/trail",
            "Crate Changed tag", "Crate Changed scale", "Lamp Changed components/pointLight/intensity", "Moth Added node", "Lid Removed node"],
            (await Overrides(id)).OrderBy(line => line.StartsWith("Crate") ? 0 : line.StartsWith("Lamp") ? 1 : line.StartsWith("Moth") ? 2 : 3)
                .ThenBy(line => Array.FindIndex(["Game.Loot", "Strength", "trail", "tag"], line.Contains) is var at and >= 0 ? at : 9));

        var lampId = Child(Read(id), "Lamp").Id;
        await Call("prefab_revert", new { scene = "Main", nodeId = lampId, path = "components/pointLight/intensity" });
        await Call("prefab_revert", new { scene = "Main", nodeId = id, path = "scale" });
        await Call("prefab_revert", new { scene = "Main", nodeId = id, path = "behaviours/Game.Loot" });
        var crate = Read(id);
        Assert.Equal(5, Child(crate, "Lamp").Components!.PointLight!.Intensity);
        Assert.Equal(Vector3.One, crate.Transform.Scale);
        Assert.Equal([typeof(Lock).FullName!], crate.Behaviours);
        Assert.Equal(9, crate.GetBehaviourField<Lock>(nameof(Lock.Strength)));
        Assert.Equal("Moth", Assert.Single(Child(crate, "Lamp").Children).Name);

        // The removed node is no longer in the scene, but it still has a name in the list.
        var lid = (await Call("prefab_overrides", new { scene = "Main", nodeId = id })).GetProperty("overrides").EnumerateArray()
            .Single(item => item.GetProperty("node").GetString() == "Lid").GetProperty("nodeId").GetGuid();
        await Call("prefab_revert", new { scene = "Main", nodeId = lid, path = "node" });
        Assert.Equal(["Lamp", "Lid"], Read(id).Children.Select(node => node.Name));

        await Call("prefab_revert", new { scene = "Main", nodeId = id });
        Assert.Empty(await Overrides(id));
        Assert.Equal(id, Read(id).Id);
        Assert.Equal(lampId, Child(Read(id), "Lamp").Id);
    }

    [Fact]
    public async Task Applying_one_override_reaches_the_instances_that_do_not_override_it()
    {
        var (source, plain, own) = (await Instantiate(), await Instantiate(), await Instantiate());
        Edit("Main", scene =>
        {
            Light(scene, source, light => light with { Intensity = 50, Range = 70 });
            Light(scene, own, light => light with { Intensity = 7 });
            SceneEditing.Find(scene, source).Transform.Position = new(4, 0, 0);
        });

        await Call("prefab_apply", new { scene = "Main", nodeId = Child(Read(source), "Lamp").Id, path = "components/pointLight/intensity" });
        Assert.Equal((50, 10), Lamp(plain));
        Assert.Equal((7, 10), Lamp(own));
        Assert.Equal(["Lamp Changed components/pointLight/range"], await Overrides(source));

        // Where an instance stands is its own: everything else goes into the prefab.
        await Call("prefab_apply", new { scene = "Main", nodeId = source });
        Assert.Equal((50, 70), Lamp(plain));
        Assert.Equal((7, 70), Lamp(own));
        Assert.Equal(new(4, 0, 0), Read(source).Transform.Position);
        Assert.Equal(Vector3.Zero, Read(plain).Transform.Position);
        Assert.Equal(Vector3.Zero, Read(await Instantiate()).Transform.Position);
        await Call("prefab_revert", new { scene = "Main", nodeId = source });
        Assert.Equal(new(4, 0, 0), Read(source).Transform.Position);
        await Call("prefab_revert", new { scene = "Main", nodeId = source, path = "position" });
        Assert.Equal(Vector3.Zero, Read(source).Transform.Position);

        var error = await Assert.ThrowsAsync<ArgumentException>(() => Call("prefab_apply", new { scene = "Main", nodeId = plain, path = "tag" }));
        Assert.Contains("not overridden", error.Message);

        (float, float) Lamp(Guid id) => Child(Read(id), "Lamp").Components!.PointLight is { } light ? (light.Intensity, light.Range) : default;
    }

    [Fact]
    public async Task Applied_and_reverted_nodes_and_components_keep_their_place_and_references()
    {
        var (source, plain) = (await Instantiate(), await Instantiate());
        Guid moth = default;
        Edit("Main", scene =>
        {
            var crate = SceneEditing.Find(scene, source);
            var lamp = Child(crate, "Lamp");
            var added = new Node("Moth") { Components = new() { Follower = new() { PathNode = lamp.Id.ToString() } } };
            crate.Insert(1, added);
            moth = added.Id;
            lamp.Components = null;
        });
        await Call("prefab_apply", new { scene = "Main", nodeId = source });

        var (here, there) = (Read(source), Read(plain));
        Assert.Equal(["Lamp", "Moth", "Lid"], here.Children.Select(node => node.Name));
        Assert.Equal(["Lamp", "Moth", "Lid"], there.Children.Select(node => node.Name));
        Assert.Equal(moth, here.Children[1].Id);
        Assert.Equal(there.Children[0].Id.ToString(), there.Children[1].Components!.Follower!.PathNode);
        Assert.Null(there.Children[0].Components?.PointLight);
        Assert.Empty(await Overrides(source));

        // Taken out of the instance but kept in the scene, the node leaves its ID to the scene's copy.
        Edit("Main", scene => scene.Root.Add(SceneEditing.Find(scene, moth)));
        Assert.Equal(["Moth Removed node"], await Overrides(source));
        await Call("prefab_revert", new { scene = "Main", nodeId = source });
        Assert.Equal(["Lamp", "Moth", "Lid"], Read(source).Children.Select(node => node.Name));
        Assert.NotEqual(moth, Read(source).Children[1].Id);
        Assert.Equal("Moth", Read(moth).Name);
    }

    [Fact]
    public async Task Prefab_changes_merge_with_what_an_instance_adds_and_removes()
    {
        var id = await Instantiate();
        Edit("Main", scene =>
        {
            var crate = SceneEditing.Find(scene, id);
            crate.Insert(0, new Node("Mine"));
            crate.Behaviours.Add("Game.Mine");
            crate.Remove(Child(crate, "Lid"));
        });
        Edit(Crate, scene =>
        {
            var crate = scene.Root.Children[0];
            crate.Behaviours.Add("Game.Theirs");
            Child(crate, "Lid").Add(new Node("Hinge"));
            crate.Remove(Child(crate, "Lamp"));
            crate.Add(new Node("Handle"));
        });

        var merged = Read(id);
        // A lid that is gone takes its new hinge along, and an untouched lamp follows the prefab though its place in the list moved.
        Assert.Equal(["Mine", "Handle"], merged.Children.Select(node => node.Name));
        Assert.Equal([typeof(Lock).FullName!, "Game.Mine", "Game.Theirs"], merged.Behaviours);
        Assert.Equal(["Crate Added behaviours/Game.Mine", "Mine Added node", "Lid Removed node"], (await Overrides(id)).Order(StringComparer.Ordinal).Order(
            Comparer<string>.Create((left, right) => Array.IndexOf(["C", "M", "L"], left[..1]) - Array.IndexOf(["C", "M", "L"], right[..1]))));
    }

    [Fact]
    public async Task Variants_and_nested_prefabs_take_overrides_at_the_level_asked_for()
    {
        var gold = await Instantiate();
        Edit("Main", scene =>
        {
            Light(scene, gold, light => light with { Range = 99 });
            SceneEditing.Find(scene, gold).Name = "Gold crate";
        });
        await Call("prefab_create", new { scene = "Main", nodeId = gold, asset = Variant });
        var holder = (await Call("node_add", new { scene = "Main", name = "Holder" })).GetProperty("changed").GetProperty("id").GetGuid();
        await Call("prefab_instantiate", new { scene = "Main", asset = Variant, parentId = holder });
        await Call("prefab_create", new { scene = "Main", nodeId = holder, asset = Stack });
        var (stack, crate) = (await Instantiate(Stack), await Instantiate());

        // The variant follows its base except for the range.
        Edit(Crate, scene => Light(scene, scene.Root.Children[0].Id, light => light with { Intensity = 6, Range = 11 }));
        var nested = Assert.Single(Read(stack).Children);
        Assert.Equal((6, 99), Lamp(nested));

        Edit("Main", scene =>
        {
            Light(scene, nested.Id, light => light with { Intensity = 60 });
            var lamp = Child(SceneEditing.Find(scene, nested.Id), "Lamp");
            lamp.Name = "Lantern";
            lamp.Add(new Node("Moth"));
        });
        var listed = (await Call("prefab_overrides", new { scene = "Main", nodeId = stack })).GetProperty("overrides").EnumerateArray()
            .Where(item => !item.GetProperty("placement").GetBoolean()).ToArray();
        Assert.Equal(3, listed.Length);
        Assert.All(listed, item => Assert.Equal([Stack, Variant, Crate], item.GetProperty("applyTo").EnumerateArray().Select(asset => asset.GetString()!)));

        var lampId = Child(nested, "Lamp").Id;
        await Call("prefab_apply", new { scene = "Main", nodeId = lampId, path = "components/pointLight/intensity", asset = Crate });
        var moth = listed.Single(item => item.GetProperty("node").GetString() == "Moth").GetProperty("nodeId").GetGuid();
        await Call("prefab_apply", new { scene = "Main", nodeId = moth, path = "node", asset = Variant });
        Assert.Equal((60, 11), Lamp(Read(crate)));
        Assert.Equal("Lamp", Read(crate).Children[0].Name);
        Assert.Empty(Read(crate).Children[0].Children);
        var fresh = Read(await Instantiate(Variant));
        Assert.Equal((60, 99), Lamp(fresh));
        Assert.Equal("Moth", Assert.Single(fresh.Children[0].Children).Name);
        Assert.Equal(moth, Assert.Single(SceneEditing.Traverse(Read(stack)), node => node.Name == "Moth").Id);
        Assert.Equal(["Lantern Changed name"], await Overrides(stack));

        var error = await Assert.ThrowsAsync<ArgumentException>(() => Call("prefab_apply", new { scene = "Main", nodeId = lampId, path = "name", asset = "Props/Other.prefab.json" }));
        Assert.Contains("does not come from", error.Message);

        static (float, float) Lamp(Node crate) => crate.Children[0].Components!.PointLight is { } light ? (light.Intensity, light.Range) : default;
    }

    [Fact]
    public async Task Documents_saved_before_and_not_edited_keep_every_byte()
    {
        // An older version of the engine wrote neither of these defaults.
        var path = Path.Combine(_project.Assets, "Props/Old.prefab.json");
        const string old = """{ "name": "Old", "id": "11111111-1111-1111-1111-111111111111", "position": {"x":0,"y":0,"z":0}, "components": { "pointLight": { "intensity": 4 } } }""";
        File.WriteAllText(path, old);
        var id = await Instantiate("Props/Old.prefab.json");
        Assert.Empty(await Overrides(id));

        var scene = _project.Load("Main");
        var before = File.ReadAllBytes(_project.ScenePath("Main"));
        Assert.Equal(scene.Revision, _project.Save("Main", scene.Scene, scene.Revision));
        Assert.Equal(before, File.ReadAllBytes(_project.ScenePath("Main")));
        var prefab = _project.Load("Props/Old.prefab.json");
        Assert.Equal(prefab.Revision, _project.Save(prefab.Name, prefab.Scene, prefab.Revision));
        Assert.Equal(old, File.ReadAllText(path));

        // What the file leaves out is no override either, once the prefab does change.
        Edit("Props/Old.prefab.json", document => Light(document, null, light => light with { Range = 30 }));
        Assert.Equal(30, Read(id).Components!.PointLight!.Range);
        Assert.Empty(await Overrides(id));
    }

    [Fact]
    public async Task A_prefab_opens_as_a_document_of_its_own()
    {
        var plain = await Instantiate();
        var opened = await Call("prefab_open", new { asset = Crate });
        Assert.Equal(Crate, opened.GetProperty("open").GetString());
        Assert.Equal(Crate, (await Call("prefab_open", new { })).GetProperty("open").GetString());
        var root = opened.GetProperty("prefab").GetProperty("nodes")[1].GetProperty("id").GetGuid();

        // Every operation on a scene takes the prefab. What is added beside its root belongs to it.
        await Call("node_update", new { scene = Crate, nodeId = root, position = new[] { 0, 1, 0 } });
        await Call("node_add", new { scene = Crate, primitive = "Cube", name = "Wheel" });
        var wheel = Child(_project.Load(Crate).Scene.Root.Children.Single(), "Wheel");
        Assert.Equal(new(0, -1, 0), wheel.Transform.Position);
        Assert.Equal("Wheel", Read(plain).Children[^1].Name);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Call("node_remove", new { scene = Crate, nodeId = root }));
        await Assert.ThrowsAsync<InvalidDataException>(() => Call("prefab_instantiate", new { scene = Crate, asset = Crate }));
        await Assert.ThrowsAsync<ArgumentException>(() => Call("scene_set_startup", new { scene = Crate }));
        await Assert.ThrowsAsync<ArgumentException>(() => Call("scene_create", new { scene = "Props/New.prefab.json" }));
        Assert.Equal(["Lamp", "Lid", "Wheel"], _project.Load(Crate).Scene.Root.Children.Single().Children.Select(node => node.Name));

        Assert.Equal(Crate, (await Call("prefab_close", new { save = true })).GetProperty("closed").GetString());
        Assert.Equal(new PrefabModeState(Save: true), PrefabModeState.Read(_project));
    }

    [Fact]
    public async Task Prefab_documents_have_undo_and_recovery_copies()
    {
        var file = _project.Load(Crate);
        var history = new EditHistory(file.Scene);
        var before = SceneEditState.Capture(file.Scene);
        Light(file.Scene, null, light => light with { Intensity = 77 });
        history.Record("Brighten", before, SceneEditState.Capture(file.Scene));
        Assert.True(history.IsDirty);

        var folder = SceneRecovery.ResolveFolder(_project, "");
        using (var crashed = new SceneRecovery(_project, folder)) await crashed.Write(Crate, SceneSerializer.Save(file.Scene), file.Revision);
        var copy = Assert.Single((await Call("scene_recovery_list", new { scene = Crate, compare = true })).GetProperty("copies").EnumerateArray());
        Assert.True(copy.GetProperty("offered").GetBoolean());
        Assert.Equal("Lamp", copy.GetProperty("changes").GetProperty("changed")[0].GetString());
        Assert.Equal(5, Bulb(_project.Load(Crate).Scene).Intensity);
        await Call("scene_recovery_restore", new { scene = Crate });
        Assert.Equal(77, Bulb(_project.Load(Crate).Scene).Intensity);

        var scene = file.Scene;
        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(5, Bulb(scene).Intensity);

        static PointLightSettings Bulb(Scene scene) =>
            SceneEditing.Traverse(scene.Root).Single(node => node.Components?.PointLight is not null).Components!.PointLight!;
    }

    [Fact]
    public async Task Problems_point_at_the_node_of_the_prefab_that_causes_them()
    {
        var gold = await Instantiate();
        await Call("prefab_create", new { scene = "Main", nodeId = gold, asset = Variant });
        Edit(Crate, scene =>
        {
            Light(scene, null, light => light with { Range = -1 });
            Child(scene.Root.Children[0], "Lid").Behaviours.Add("Game.Missing");
        });
        var problems = ProjectScan.Run(_project, [typeof(Lock).FullName!]);
        var document = _project.Load(Crate).Scene;

        // The variant does not repeat what its base prefab already lists.
        var range = Assert.Single(problems, problem => problem.Asset is not null && problem.Message.Contains("light", StringComparison.OrdinalIgnoreCase));
        Assert.Equal((Crate, "Lamp"), (range.Asset, SceneEditing.Find(document, range.NodeId).Name));
        var script = Assert.Single(problems, problem => problem.Asset == Crate && problem.Message.Contains("Game.Missing"));
        Assert.Equal("Lid", SceneEditing.Find(document, script.NodeId).Name);
    }

    [Fact]
    public async Task Scripts_see_which_prefab_a_node_comes_from_and_spawns_follow_the_overrides()
    {
        var gold = await Instantiate();
        Edit("Main", scene =>
        {
            var crate = SceneEditing.Find(scene, gold);
            crate.SetBehaviourField<Lock>(nameof(Lock.Strength), 8);
            crate.Remove(Child(crate, "Lid"));
        });
        await Call("prefab_create", new { scene = "Main", nodeId = gold, asset = Variant });
        await Call("prefab_revert", new { scene = "Main", nodeId = gold });
        // A change of the base reaches the variant where it does not override it.
        Edit(Crate, scene => Light(scene, null, light => light with { Intensity = 21 }));
        Edit("Main", scene =>
        {
            Light(scene, gold, light => light with { Range = 44 });
            scene.Root.Behaviours.Add(typeof(Inventory).FullName!);
        });

        var assets = new ProjectAssets(_project.Assets);
        var saves = new SaveHost(new SaveGames(new FileSaveStorage(Path.Combine(_directory, "Saves"))));
        var scripts = new ScriptAssembly([typeof(Inventory), typeof(Lock)]);
        // Read the way an export stores it, so the package and the browser see the same.
        var level = Workspace.Decode(SceneSerializer.Save(_project.Load("Main").Scene));
        using (var runtime = new SceneRuntime(null!, level, null, new SceneRuntimeResources { ReadPrefab = Shipped, Saves = saves }, isolatedWidgets: true, sharedScripts: scripts))
        {
            var app = runtime.App;
            var inventory = app.GetBehaviour<Inventory>(level.Root)!;
            Assert.Equal(new Dictionary<string, int> { [Crate] = 1 }, inventory.Found);

            var spawned = app.Prefabs.Spawn("Props/GoldCrate", new(1, 2, 3));
            Assert.True(spawned.IsPrefabInstance);
            Assert.Equal(Variant, spawned.PrefabSource);
            Assert.Equal("Lamp", Assert.Single(spawned.Children).Name);
            Assert.Equal(21, spawned.Children[0].Components!.PointLight!.Intensity);
            Assert.Equal(8, app.GetBehaviour<Lock>(spawned)!.Strength);

            var lamp = spawned.Children[0];
            Assert.False(lamp.IsPrefabInstance);
            Assert.Null(lamp.PrefabSource);
            Assert.Same(spawned, lamp.PrefabRoot);
            Assert.Null(level.Root.PrefabRoot);

            var placed = SceneEditing.Find(level, gold);
            var copy = app.Instantiate(placed);
            Assert.Equal(Crate, copy.PrefabSource);
            Assert.Equal((21, 44), (Child(copy, "Lamp").Components!.PointLight!.Intensity, Child(copy, "Lamp").Components!.PointLight!.Range));

            inventory.Shoot(lamp);
            Assert.Equal(Variant, inventory.Hit);
            Assert.Equal(0, app.Prefabs.Count(Variant));

            app.Prefabs.Register("built", new Node("Built"));
            Assert.Equal("built.prefab.json", app.Prefabs.Spawn("built").PrefabSource);
        }
        scripts.Unload();

        Node Shipped(string key)
        {
            var file = new Scene();
            file.Root.Add(new PrefabAssets(assets).ReadSpawnable(key));
            using var stream = new MemoryStream();
            CookedDocument.WriteScene(stream, file);
            stream.Position = 0;
            return SceneDocument.ReadPrefab(stream);
        }
    }

    /// <summary>Changes the only point light at or below a node, or in the scene.</summary>
    private static void Light(Scene scene, Guid? id, Func<PointLightSettings, PointLightSettings> change)
    {
        var node = SceneEditing.Traverse(SceneEditing.Find(scene, id)).Single(node => node.Components?.PointLight is not null);
        node.Components = node.Components! with { PointLight = change(node.Components.PointLight!) };
    }

    [Fact]
    public async Task A_variant_saved_by_an_older_version_follows_what_its_file_leaves_out()
    {
        // Neither file has the light's range, which the base gets now. The variant's own colour stays.
        const string node = "\"name\": \"Old\", \"id\": \"11111111-1111-1111-1111-111111111111\", \"position\": {\"x\":0,\"y\":0,\"z\":0}";
        const string source = $$"""{ {{node}}, "components": { "pointLight": { "intensity": 4 } } }""";
        File.WriteAllText(Path.Combine(_project.Assets, "Props/Old.prefab.json"), source);
        var instance = Guid.NewGuid();
        var link = new PrefabLink("Props/Old.prefab.json", System.Text.Json.Nodes.JsonNode.Parse(source)!.AsObject(),
            new() { [Guid.Parse("11111111-1111-1111-1111-111111111111")] = instance });
        var variant = System.Text.Json.Nodes.JsonNode.Parse(source.Replace("\"intensity\": 4", "\"intensity\": 9"))!.AsObject();
        variant["id"] = instance.ToString();
        variant["prefab"] = SceneSerializer.SavePrefabLink(link);
        File.WriteAllText(Path.Combine(_project.Assets, "Props/OldVariant.prefab.json"), variant.ToJsonString());

        Edit("Props/Old.prefab.json", document => Light(document, null, light => light with { Range = 30 }));
        var light = Read(await Instantiate("Props/OldVariant.prefab.json")).Components!.PointLight!;
        Assert.Equal((9, 30), (light.Intensity, light.Range));
    }

    [Fact]
    public async Task A_node_moved_below_an_added_one_is_applied_with_its_new_parent()
    {
        var (source, plain) = (await Instantiate(), await Instantiate());
        Guid group = default;
        Edit("Main", scene =>
        {
            var crate = SceneEditing.Find(scene, source);
            var added = crate.Add(new Node("Group"));
            group = added.Id;
            added.Add(Child(crate, "Lid"));
        });
        await Call("prefab_apply", new { scene = "Main", nodeId = Child(Child(Read(source), "Group"), "Lid").Id, path = "parent" });

        Assert.Empty(await Overrides(source));
        Assert.Equal(group, Child(Read(source), "Group").Id);
        Assert.Equal("Lid", Assert.Single(Child(Read(plain), "Group").Children).Name);
        Assert.Equal(["Lamp", "Group"], Read(plain).Children.Select(node => node.Name));
    }

    [Fact]
    public async Task A_new_parent_goes_only_into_the_prefabs_that_have_it()
    {
        var holder = (await Call("node_add", new { scene = "Main", name = "Holder" })).GetProperty("changed").GetProperty("id").GetGuid();
        await Call("prefab_instantiate", new { scene = "Main", asset = Crate, parentId = holder });
        await Call("prefab_create", new { scene = "Main", nodeId = holder, asset = Stack });
        var (stack, other) = (await Instantiate(Stack), await Instantiate(Stack));
        Guid lamp = default;
        Edit("Main", scene =>
        {
            var root = SceneEditing.Find(scene, stack);
            var moved = Child(root.Children[0], "Lamp");
            lamp = moved.Id;
            root.Add(moved);
        });
        var listed = (await Call("prefab_overrides", new { scene = "Main", nodeId = stack })).GetProperty("overrides").EnumerateArray()
            .Single(item => item.GetProperty("path").GetString() == "parent");
        Assert.Equal([Stack], listed.GetProperty("applyTo").EnumerateArray().Select(asset => asset.GetString()!));

        var error = await Assert.ThrowsAsync<ArgumentException>(() => Call("prefab_apply", new { scene = "Main", nodeId = lamp, path = "parent", asset = Crate }));
        Assert.Contains("The new parent of 'Lamp' is not in", error.Message);
        await Call("prefab_apply", new { scene = "Main", nodeId = lamp, path = "parent" });
        Assert.Equal(["Crate", "Lamp"], Read(other).Children.Select(node => node.Name));
        Assert.Empty(await Overrides(stack));
    }

    [Fact]
    public async Task Scene_settings_of_a_prefab_are_refused_and_not_dropped()
    {
        var before = _project.GetRevision(Crate);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Call("presentation_set", new { scene = Crate, reflectionProbeFaces = 2 }));
        Assert.Contains("belong to a scene", error.Message);
        Assert.Equal(before, _project.GetRevision(Crate));
    }
}
