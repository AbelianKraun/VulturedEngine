using System.Numerics;
using System.Text.Json.Nodes;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>Script fields saved per node: they reach the instance before Start, survive edits of the script and follow copies.</summary>
public sealed class ScriptFieldsTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured script fields ");

    public enum Mood { Calm, Angry }

    public abstract class Creature : Behaviour
    {
        public string Title = "creature";
    }

    public sealed class Guard : Creature
    {
        [Header("Movement"), Range(0, 10), Tooltip("Metres per second.")] public float Speed = 1.5f;
        public int Lives = 3;
        public double Mass = 70.25;
        public bool Awake;
        public Mood Mood;
        public Vector2 Patrol = new(1, 2);
        public Vector3 Offset;
        public Vector4 Weights;
        public Quaternion Facing = Quaternion.Identity;
        [Color] public Vector3 Tint = Vector3.One;
        [Asset(AssetKind.Texture)] public string? Badge;
        public Node? Target { get; set; }
        [SerializeField] private int _secret = 7;
        [HideInInspector] public int Seed = 11;
        public float Reach = float.PositiveInfinity;
        public readonly int Fixed = 1;
        public List<int> Unsupported = [];
        public int Computed => _secret;

        public (float Speed, int Secret, Node? Target)? AtStart;
        public int Read() => _secret;
        public override void Start() => AtStart = (Speed, _secret, Target);
        public override void Update(Time time) => Node.Transform.Position += Vector3.UnitX * Speed * time.Delta;
    }

    /// <summary>The example of a script that sets up another: it saves values on a node, attaches the behaviour and changes it while it runs.</summary>
    public sealed class Commander : Behaviour
    {
        public Guard Recruit = null!;

        public override void Start()
        {
            var post = Scene.Root.Add(new Node("Recruit"));
            post.SetBehaviourField<Guard>("Speed", 4f);
            post.SetBehaviourField<Guard>("Target", Node);
            Recruit = App.AddBehaviour<Guard>(post, guard => guard.Lives = 9);
        }

        public override void Update(Time time) => Recruit.Speed = 0;
    }

    private static string Type<T>() => typeof(T).FullName!;

    private static ScriptSession Session(Scene scene)
    {
        ScriptSession session = null!;
        var services = new AppServices(null!, scene, null!, () => null!, _ => null, _ => null, _ => null, _ => null, _ => null,
            _ => { }, key => key, () => session, null!, _ => null);
        // The browser's path: a compiled factory instead of a script assembly.
        return session = ScriptSession.FromCompiled(scene, null!, services, name => name == Type<Guard>() ? new Guard() : new Commander());
    }

    private static Scene Load(string fields) => SceneSerializer.Load($$"""
        {"version": 4, "root": {"name": "Root", "children": [
          {"name": "Gate", "id": "11111111-1111-1111-1111-111111111111"},
          {"name": "Guard", "behaviours": ["{{Type<Guard>()}}"], "behaviourFields": {"{{Type<Guard>()}}": {{fields}} } } ] } }
        """, _ => null, _ => null);

    private static Guard Started(Scene scene, out ScriptSession session)
    {
        session = Session(scene);
        session.Start();
        return session.Find<Guard>(scene.Root.Children[1])!;
    }

    [Fact]
    public void Values_in_the_scene_reach_the_instance_before_Start()
    {
        var scene = Load("""
            {"Title": "captain", "Speed": 2.5, "Lives": 5, "Mass": 80.125, "Awake": true, "Mood": "Angry", "Patrol": {"x": 3, "y": 4},
             "Offset": {"x": 1, "y": 2, "z": 3}, "Weights": {"x": 1, "y": 2, "z": 3, "w": 4}, "Facing": {"x": 0, "y": 2, "z": 0, "w": 0},
             "Tint": {"x": 1, "y": 0.5, "z": 0}, "Badge": {"asset": "badge.png"}, "Target": {"node": "11111111-1111-1111-1111-111111111111"},
             "_secret": 42, "Seed": 12}
            """);

        var guard = Started(scene, out var session);
        using var _ = session;

        Assert.Equal((2.5f, 42, scene.Root.Children[0]), guard.AtStart);
        Assert.Equal(("captain", 5, 80.125, true, Mood.Angry), (guard.Title, guard.Lives, guard.Mass, guard.Awake, guard.Mood));
        Assert.Equal((new Vector2(3, 4), new Vector3(1, 2, 3), new Vector4(1, 2, 3, 4)), (guard.Patrol, guard.Offset, guard.Weights));
        Assert.Equal(new Quaternion(0, 1, 0, 0), guard.Facing);
        Assert.Equal((new Vector3(1, 0.5f, 0), "badge.png", 12), (guard.Tint, guard.Badge, guard.Seed));
        Assert.Equal(float.PositiveInfinity, guard.Reach);
    }

    [Fact]
    public void Values_of_renamed_or_retyped_fields_are_kept_in_the_scene_and_the_rest_still_applies()
    {
        const string fields = """
            {"OldSpeed": 9, "Speed": "fast", "Mood": "Hungry", "Offset": {"x": 1, "y": 2}, "Lives": 2.5, "Mass": null,
             "Target": {"node": "22222222-2222-2222-2222-222222222222"}, "Facing": {"x": 0, "y": 0, "z": 0, "w": 0}, "Fixed": 4, "Awake": true}
            """;
        var scene = Load(fields);

        var guard = Started(scene, out var session);
        using var _ = session;

        Assert.Equal((1.5f, 7, null), guard.AtStart);
        Assert.Equal((Mood.Calm, Vector3.Zero, 3, 70.25, 1, true), (guard.Mood, guard.Offset, guard.Lives, guard.Mass, guard.Fixed, guard.Awake));
        var saved = JsonNode.Parse(SceneSerializer.Save(scene))!["root"]!["children"]![1]!["behaviourFields"]![Type<Guard>()];
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(fields), saved));

        var unused = ScriptFieldEditing.Unused(scene.Root.Children[1], Type<Guard>(), ScriptField.Describe(typeof(Guard), out var _));
        Assert.Equal(["Facing", "Fixed", "Lives", "Mass", "Mood", "Offset", "OldSpeed", "Speed"], unused.Select(entry => entry.Field).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_script_saves_values_attaches_the_behaviour_and_changes_it_while_it_runs()
    {
        var scene = new Scene();
        var post = scene.Root.Add(new Node("Commander"));
        post.Behaviours.Add(Type<Commander>());
        using var session = Session(scene);
        session.Start();
        var recruit = scene.Root.Children[1];
        var guard = session.Find<Guard>(recruit)!;

        Assert.Equal((4, 7, post), guard.AtStart);
        Assert.Equal(9, guard.Lives);
        Assert.Equal(4f, recruit.GetBehaviourField<Guard>("Speed"));
        Assert.Same(post, recruit.GetBehaviourField<Guard>("Target"));

        var time = new Time();
        time.Advance(0.5);
        session.Update(time);
        Assert.Equal(0, guard.Speed);
        var stopped = recruit.Transform.Position;
        session.Update(time);
        Assert.Equal(stopped, recruit.Transform.Position);

        recruit.SetBehaviourField<Guard>("Speed", null);
        Assert.Null(recruit.GetBehaviourField<Guard>("Speed"));
        Assert.Throws<ArgumentException>(() => recruit.SetBehaviourField<Guard>("Speed", "fast"));
        Assert.Throws<ArgumentException>(() => recruit.SetBehaviourField<Guard>("Velocity", 1f));
    }

    [Fact]
    public void Saved_values_round_trip_and_a_node_without_any_writes_nothing()
    {
        var scene = new Scene();
        var target = scene.Root.Add(new Node("Target"));
        var node = scene.Root.Add(new Node("Guard"));
        node.Behaviours.Add(Type<Guard>());
        Assert.DoesNotContain("behaviourFields", SceneSerializer.Save(scene));
        node.SetBehaviourField<Guard>("Speed", 0.1f);
        node.SetBehaviourField<Guard>("Mood", Mood.Angry);
        node.SetBehaviourField<Guard>("Tint", new Vector3(0.25f, 0.5f, 4));
        node.SetBehaviourField<Guard>("Badge", "Icons\\star.png");
        node.SetBehaviourField<Guard>("Target", target);

        var json = SceneSerializer.Save(scene);
        var loaded = SceneSerializer.Load(json, _ => null, _ => null);

        Assert.Equal(json, SceneSerializer.Save(loaded));
        var copy = loaded.Root.Children[1];
        Assert.Equal((0.1f, Mood.Angry, new Vector3(0.25f, 0.5f, 4)), ((float)copy.GetBehaviourField<Guard>("Speed")!,
            (Mood)copy.GetBehaviourField<Guard>("Mood")!, (Vector3)copy.GetBehaviourField<Guard>("Tint")!));
        Assert.Equal("Icons/star.png", copy.GetBehaviourField<Guard>("Badge"));
        Assert.Same(loaded.Root.Children[0], copy.GetBehaviourField<Guard>("Target"));
    }

    [Fact]
    public void The_editor_describes_fields_in_source_order_with_their_defaults_and_attributes()
    {
        var fields = ScriptField.Describe(typeof(Guard), out var problem);

        Assert.Null(problem);
        Assert.Equal(["Title", "Speed", "Lives", "Mass", "Awake", "Mood", "Patrol", "Offset", "Weights", "Facing", "Tint", "Badge", "Target", "_secret",
            "Seed", "Reach"], fields.Select(field => field.Name));
        var speed = fields[1];
        Assert.Equal(("1.5", 0d, 10d, "Movement", "Metres per second."), (speed.Default!.ToJsonString(), speed.Min, speed.Max, speed.Header, speed.Tooltip));
        Assert.Equal(["Calm", "Angry"], fields[5].Values!);
        Assert.Equal((ScriptFieldKind.Color, AssetKind.Texture), (fields[10].Kind, fields[11].Asset));
        Assert.True(fields[14].Hidden);
        Assert.Null(fields[15].Default);
    }

    [Fact]
    public void Editing_saves_only_values_that_differ_from_the_script_and_refuses_bad_ones()
    {
        var assets = new ProjectAssets(Directory.CreateDirectory(Path.Combine(_root.FullName, "Assets")).FullName);
        File.WriteAllBytes(Path.Combine(_root.FullName, "Assets", "star.png"), [1]);
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Guard"));
        node.Behaviours.Add(Type<Guard>());
        var fields = ScriptField.Describe(typeof(Guard), out _).ToDictionary(field => field.Name);

        Set("Speed", 3);
        Set("Tint", JsonNode.Parse("""{"x": 1, "y": 0, "z": 0}"""));
        Set("Badge", "star.png");
        Set("Target", node.Id.ToString());
        Set("Reach", 0);
        Assert.Equal(["Badge", "Reach", "Speed", "Target", "Tint"], Saved());

        Set("Speed", 1.5);
        Set("Tint", JsonNode.Parse("""{"x": 1.0, "y": 1, "z": 1}"""));
        Set("Badge", "");
        Set("Target", null);
        Assert.Equal(["Reach"], Saved());

        Assert.Contains("outside", Assert.Throws<ArgumentException>(() => Set("Speed", 11)).Message);
        Assert.Contains("Calm, Angry", Assert.Throws<ArgumentException>(() => Set("Mood", "Hungry")).Message);
        Assert.Throws<ArgumentException>(() => Set("Lives", 1.5));
        Assert.Throws<ArgumentException>(() => Set("Badge", "missing.png"));
        Assert.Throws<ArgumentException>(() => Set("Target", Guid.NewGuid().ToString()));
        Assert.Equal(["Reach"], Saved());

        SceneEditing.Bind(scene, node.Id, Type<Guard>(), attached: false);
        Assert.Null(node.BehaviourFields);

        void Set(string name, JsonNode? value) => ScriptFieldEditing.Set(scene, node, Type<Guard>(), fields[name], value, assets);
        string[] Saved() => [.. node.BehaviourFields![Type<Guard>()].Select(entry => entry.Key).Order(StringComparer.Ordinal)];
    }

    /// <summary>Fields left at the values C# gives them, and at the edges of what their types hold.</summary>
    public sealed class Bare : Behaviour
    {
        public bool Flag;
        public int Whole = int.MinValue;
        public float Single = float.MaxValue;
        public double Double = double.MinValue;
        public string Text = null!;
        public Mood Mood = (Mood)7;
        public Vector2 Vector2 = new(float.MaxValue);
        public Vector3 Vector3 = new(float.NaN);
        public Vector4 Vector4;
        public Quaternion Aim;
        public Quaternion Tiny = new(1e-6f, 0, 0, 0);
        public Quaternion Huge = new(float.MaxValue, 0, 0, 0);
        [Color] public Vector4 Tint;
        [Asset(AssetKind.Audio)] public string Clip = "";
        public Node? Target;
    }

    [Fact]
    public void Every_default_the_editor_shows_can_be_read_back()
    {
        var node = new Node("Bare");
        var values = ScriptField.Describe(typeof(Bare), out _).ToDictionary(field => field.Name, field =>
            ScriptFieldEditing.Value(node, Type<Bare>(), field) is { } shown ? ScriptValue.Read(field.Kind, shown) : null);

        Assert.Equal(15, values.Count);
        Assert.Equal((Quaternion.Identity, Quaternion.Identity, Quaternion.Identity), (values["Aim"], values["Tiny"], values["Huge"]));
        Assert.Equal((float.MaxValue, double.MinValue, "7"), (values["Single"], values["Double"], values["Mood"]));
        Assert.Throws<ArgumentException>(() => node.SetBehaviourField<Bare>("Aim", default(Quaternion)));
    }

    [Fact]
    public void A_saved_value_outside_the_range_is_shown_and_used_until_it_is_edited()
    {
        var scene = Load("""{"Speed": 50}""");
        var node = scene.Root.Children[1];
        var fields = ScriptField.Describe(typeof(Guard), out var _);
        var speed = fields.Single(field => field.Name == "Speed");

        Assert.Equal("50", ScriptFieldEditing.Value(node, Type<Guard>(), speed)!.ToJsonString());
        Assert.Empty(ScriptFieldEditing.Unused(node, Type<Guard>(), fields));
        Assert.Throws<ArgumentException>(() =>
            ScriptFieldEditing.Set(scene, node, Type<Guard>(), speed, 50, new ProjectAssets(_root.FullName)));

        var guard = Started(scene, out var session);
        using var _ = session;
        Assert.Equal(50, guard.Speed);
    }

    [Fact]
    public void A_drag_is_one_undo_step()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Guard"));
        node.SetBehaviourField<Guard>("Speed", 2f);
        var history = new EditHistory(scene);
        foreach (var speed in new[] { 3f, 4f, 5f })
        {
            var before = SceneEditState.Capture([node]);
            node.SetBehaviourField<Guard>("Speed", speed);
            history.Record("Change speed of Guard", before, SceneEditState.Capture([node]), "Change speed of Guard");
        }

        Assert.Single(history.Steps);
        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(2f, scene.Root.Children[0].GetBehaviourField<Guard>("Speed"));
        history.Jump(1, scene, json => scene = Workspace.Decode(json));
        Assert.Equal(5f, scene.Root.Children[0].GetBehaviourField<Guard>("Speed"));
    }

    [Fact]
    public void Prefab_instances_override_single_fields_and_copies_point_at_their_own_nodes()
    {
        var project = new Workspace(Path.Combine(_root.FullName, "Prefabs"));
        project.Initialize("Prefabs", demo: false);
        var prefabs = new PrefabAssets(new ProjectAssets(project.Assets));
        var scene = SceneEditing.NewScene(demo: false);
        var patrol = scene.Root.Add(new Node("Patrol"));
        var goal = patrol.Add(new Node("Goal"));
        patrol.Behaviours.Add(Type<Guard>());
        patrol.SetBehaviourField<Guard>("Target", goal);
        patrol.SetBehaviourField<Guard>("Speed", 2f);
        patrol.SetBehaviourField<Guard>("Lives", 4);
        prefabs.Create("Patrol.prefab.json", patrol);

        var copy = NodeClipboard.Duplicate(scene, patrol.Id);
        Assert.Same(copy.Children[0], copy.GetBehaviourField<Guard>("Target"));

        var plain = prefabs.Instantiate(scene, "Patrol.prefab.json").Id;
        var changed = prefabs.Instantiate(scene, "Patrol.prefab.json");
        Assert.Same(changed.Children[0], changed.GetBehaviourField<Guard>("Target"));
        changed.SetBehaviourField<Guard>("Speed", 6f);
        var source = prefabs.Instantiate(scene, "Patrol.prefab.json");
        source.SetBehaviourField<Guard>("Speed", 3f);
        source.SetBehaviourField<Guard>("Lives", 5);
        prefabs.Apply(source);
        prefabs.Resolve(scene);

        Assert.Equal((3f, 5), Values(plain));
        Assert.Equal((6f, 5), Values(changed.Id));

        (float, int) Values(Guid id)
        {
            var node = SceneEditing.Find(scene, id);
            return ((float)node.GetBehaviourField<Guard>("Speed")!, (int)node.GetBehaviourField<Guard>("Lives")!);
        }
    }

    [Fact]
    public void Prefab_instances_receive_new_fields_when_either_side_saved_none()
    {
        var project = new Workspace(Path.Combine(_root.FullName, "Sparse"));
        project.Initialize("Sparse", demo: false);
        var prefabs = new PrefabAssets(new ProjectAssets(project.Assets));
        var scene = SceneEditing.NewScene(demo: false);
        Node Create(string key, float? speed)
        {
            var node = scene.Root.Add(new Node("Guard"));
            node.Behaviours.Add(Type<Guard>());
            node.SetBehaviourField<Guard>("Speed", speed);
            prefabs.Create(key, node);
            return prefabs.Instantiate(scene, key);
        }
        void Edit(string key, Action<Node> edit)
        {
            var source = prefabs.Instantiate(scene, key);
            edit(source);
            prefabs.Apply(source);
            prefabs.Resolve(scene);
        }
        (object? Speed, object? Lives, object? Facing) Values(Node instance)
        {
            var node = SceneEditing.Find(scene, instance.Id);
            return (node.GetBehaviourField<Guard>("Speed"), node.GetBehaviourField<Guard>("Lives"), node.GetBehaviourField<Guard>("Facing"));
        }

        var overriding = Create("Defaults.prefab.json", null);
        overriding.SetBehaviourField<Guard>("Speed", 6f);
        Edit("Defaults.prefab.json", node => node.SetBehaviourField<Guard>("Lives", 9));
        Assert.Equal((6f, 9, null), Values(overriding));

        var reset = Create("Speed.prefab.json", 2f);
        reset.SetBehaviourField<Guard>("Speed", null);
        Edit("Speed.prefab.json", node => node.SetBehaviourField<Guard>("Lives", 9));
        Assert.Equal((null, 9, null), Values(reset));
        Edit("Speed.prefab.json", node => node.SetBehaviourField<Guard>("Lives", null));
        Assert.Null(SceneEditing.Find(scene, reset.Id).BehaviourFields);

        // A value is overridden whole: half of one rotation and half of another is neither.
        var turned = Create("Turned.prefab.json", null);
        Edit("Turned.prefab.json", node => node.SetBehaviourField<Guard>("Facing", new Quaternion(0, 0.6f, 0, 0.8f)));
        turned = SceneEditing.Find(scene, turned.Id);
        turned.SetBehaviourField<Guard>("Facing", new Quaternion(0.6f, 0.6f, 0, 0.52915f));
        Edit("Turned.prefab.json", node => node.SetBehaviourField<Guard>("Facing", new Quaternion(0, 0, 0.6f, 0.8f)));
        Assert.Equal(new Quaternion(0.6f, 0.6f, 0, 0.52915f), Values(turned).Facing);
    }

    [Fact]
    public void An_asset_field_follows_a_rename_and_ships_with_the_export()
    {
        var project = new Workspace(Path.Combine(_root.FullName, "Badges"));
        project.Initialize("Badges", demo: false);
        File.WriteAllBytes(Path.Combine(project.Assets, "star.png"), Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
        var assets = new ProjectAssets(project.Assets);
        var file = project.Load("Main");
        var node = file.Scene.Root.Add(new Node("Guard"));
        node.SetBehaviourField<Guard>("Badge", "star.png");
        project.Save("Main", file.Scene, file.Revision);
        Assert.Contains(BuildDependencies.ForScene(project.Load("Main").Scene, assets), asset => asset.Key == "star.png");

        assets.MoveAsset("star.png", "medal.png");

        var moved = SceneEditing.Find(project.Load("Main").Scene, node.Id);
        Assert.Equal("medal.png", moved.GetBehaviourField<Guard>("Badge"));
        Assert.Equal(["Scenes/Main.scene.json"], assets.ReferencesTo("medal.png"));
    }

    [Fact]
    public async Task Values_survive_a_recompile_that_changes_the_script()
    {
        var project = new Workspace(Path.Combine(_root.FullName, "Recompile"));
        project.Initialize("Recompile", demo: false);
        var sources = new ScriptSources(project);
        sources.Create("Spin");
        var before = await Fields(sources);
        Assert.Equal("60", Assert.Single(before["Scripts.Spin"]).Default!.ToJsonString());
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Fan"));
        SceneEditing.Bind(scene, node.Id, "Scripts.Spin", true);
        ScriptFieldEditing.Set(scene, node, "Scripts.Spin", before["Scripts.Spin"][0], 90, new ProjectAssets(project.Assets));

        sources.Write("Assets/Scripts/Spin.cs", """
            using Vultured;
            namespace Scripts;
            public sealed class Spin : Behaviour
            {
                [Range(0, 100)] public double Speed = 10;
                private bool Broken = Bad();
                private static bool Bad() => throw new InvalidOperationException("no scene yet");
            }
            """, overwrite: true);
        var after = Assert.Single((await Fields(sources))["Scripts.Spin"]);

        Assert.Equal((ScriptFieldKind.Double, null), (after.Kind, after.Default));
        Assert.Empty(ScriptFieldEditing.Unused(node, "Scripts.Spin", [after]));
        Assert.Equal("90", ScriptFieldEditing.Value(node, "Scripts.Spin", after)!.ToJsonString());
    }

    private static async Task<Dictionary<string, ScriptField[]>> Fields(ScriptSources sources)
    {
        using var timeout = new CancellationTokenSource(System.TimeSpan.FromMinutes(2));
        var assembly = new ScriptAssembly((await sources.Compile(timeout.Token)).Assembly);
        try { return assembly.DescribeFields(); }
        finally { assembly.Unload(); }
    }

    public void Dispose() => _root.Delete(recursive: true);
}
