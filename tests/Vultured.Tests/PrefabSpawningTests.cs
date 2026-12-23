using System.Numerics;
using Vultured.Editor;
using Vultured.Physics;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>
/// Nodes and prefabs added to and removed from a running scene by its scripts, through the desktop's scene runtime without
/// a window: real bodies, joints, emitters and behaviours, and no GPU.
/// </summary>
public sealed class PrefabSpawningTests
{
    /// <summary>The example script: drops crates and takes the oldest one back when there are too many.</summary>
    private sealed class CrateSpawner : Behaviour
    {
        [Asset(AssetKind.Prefab)] public string Prefab = "crate";
        public int Limit = 3;
        private readonly Queue<Node> _crates = new();

        public Node Drop(Vector3 position)
        {
            if (_crates.Count == Limit) App.Prefabs.Despawn(_crates.Dequeue());
            var crate = App.Prefabs.Spawn(Prefab, position);
            _crates.Enqueue(crate);
            return crate;
        }
    }

    private sealed class Crate : Behaviour
    {
        public static readonly List<string> Calls = [];
        public int Health = 10;
        public Node? Lid = null;

        public override void Start() => Calls.Add($"start {Node.Name} {Health} {App.GetBody(Node) is { IsDestroyed: false }}");
        public override void Stop() => Calls.Add($"stop {Node.Name}");
        public void Hurt(int damage) => Health -= damage;
    }

    private sealed class Bomb : Behaviour
    {
        public override void Start() => throw new InvalidOperationException("dud");
    }

    private sealed class Fuse : Behaviour
    {
        public override void Update(Time time) => App.Destroy(Node);
        // A second removal while the first is under way does nothing.
        public override void Stop() => App.Destroy(Node);
    }

    /// <summary>Runs what a test hands it.</summary>
    private sealed class Hook : Behaviour
    {
        public static Action<Behaviour>? Started, Stopped;
        public static int Updates;
        public override void Start() => Started?.Invoke(this);
        public override void Update(Time time) => Updates++;
        public override void Stop() => Stopped?.Invoke(this);
    }

    private sealed class Game : IDisposable
    {
        private readonly ScriptAssembly _scripts = new([typeof(CrateSpawner), typeof(Crate), typeof(Bomb), typeof(Fuse), typeof(Hook)]);
        private readonly Time _time = new();

        public Game(Action<Scene>? build = null, SceneRuntimeResources? assets = null)
        {
            build?.Invoke(Scene);
            Crate.Calls.Clear();
            (Hook.Started, Hook.Stopped, Hook.Updates) = (null, null, 0);
            Runtime = new SceneRuntime(null!, Scene, null,
                (assets ?? new()) with { Saves = new(new SaveGames(new FileSaveStorage(Path.Combine(Path.GetTempPath(), "vultured-spawn-tests")))) },
                isolatedWidgets: true, sharedScripts: _scripts);
        }

        public Scene Scene { get; } = new();
        public SceneRuntime Runtime { get; }
        public AppServices App => Runtime.App;

        public void Frame(int count = 1)
        {
            for (var frame = 0; frame < count; frame++)
            {
                _time.Advance(1f / 60);
                Runtime.Update(_time);
            }
        }

        public void Dispose()
        {
            Runtime.Dispose();
            _scripts.Unload();
        }
    }

    /// <summary>A crate with a body and a script, a smoking lamp on it, and a lid hinged to it.</summary>
    private static Node CratePrefab()
    {
        var crate = new Node("Crate")
        {
            Tag = "crate",
            Components = new() { Body = new() { Motion = BodyMotion.Dynamic, BoxSize = Vector3.One, Mass = 4 }, Trail = new() },
        };
        crate.Behaviours.Add(typeof(Crate).FullName!);
        var lamp = crate.Add(new Node("Lamp") { Components = new() { PointLight = new(), Particles = new() { Rate = 20 }, Flame = new() } });
        lamp.Transform.Position = Vector3.UnitY;
        var lid = crate.Add(new Node("Lid")
        {
            Components = new()
            {
                Body = new() { Motion = BodyMotion.Dynamic, BoxSize = new(1, 0.1f, 1) },
                Ripple = new(),
            },
        });
        lid.Transform.Position = new(0, 0.6f, 0);
        lid.Components = lid.Components! with { Joint = new() { Kind = JointKind.Hinge, BodyA = crate.Id.ToString(), BodyB = lid.Id.ToString() } };
        crate.SetBehaviourField<Crate>(nameof(Crate.Health), 25);
        crate.SetBehaviourField<Crate>(nameof(Crate.Lid), lid);
        return crate;
    }

    [Fact]
    public void Spawned_components_are_live_and_Start_runs_once_after_them()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        using var game = new Game();
        var template = CratePrefab();
        game.App.Prefabs.Register("crate", template);
        Assert.Empty(Crate.Calls);

        var crate = game.App.Prefabs.Spawn("crate", new(2, 5, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1));

        Assert.Equal(["start Crate 25 True"], Crate.Calls);
        Assert.Same(game.Scene.Root, crate.Parent);
        Assert.NotEqual(template.Id, crate.Id);
        Assert.Equal(new Vector3(2, 5, 0), game.App.GetBody(crate)!.Position);
        Assert.Equal(1, game.App.Prefabs.Count("crate"));
        // References inside the prefab point at this instance's nodes.
        var lid = crate.Find("Lid")!;
        Assert.Equal((crate.Id.ToString(), lid.Id.ToString()), (lid.Components!.Joint!.BodyA, lid.Components.Joint.BodyB));
        Assert.Same(lid, game.App.GetBehaviour<Crate>(crate)!.Lid);
        Assert.NotNull(game.App.GetLight(crate.Find("Lamp")!));
        Assert.Single(game.Scene.Emitters);
        Assert.Single(game.Scene.Trails);
        Assert.Single(game.Scene.Flames);

        game.Frame(30);

        Assert.True(crate.Transform.Position.Y < 4.5f, "The body falls and the node follows it.");
        Assert.True(Vector3.Distance(lid.WorldMatrix.Translation, crate.WorldMatrix.Translation) < 1, "The hinge holds the lid.");
        Assert.Equal(crate.Find("Lamp")!.WorldMatrix.Translation, game.Scene.Emitters[0].Position);
        Assert.Single(Crate.Calls);
    }

    [Fact]
    public void Destroy_stops_the_scripts_and_frees_the_body()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        using var game = new Game(scene => scene.Root.Add(CratePrefab()));
        var crate = game.Scene.Root.Children[0];
        var body = game.App.GetBody(crate)!;
        var bodies = game.App.Physics.Bodies.Count;

        Assert.True(game.App.Destroy(crate));

        Assert.Equal(["start Crate 25 True", "stop Crate"], Crate.Calls);
        Assert.True(body.IsDestroyed);
        Assert.Null(game.App.GetBody(crate));
        Assert.Equal(bodies - 2, game.App.Physics.Bodies.Count);
        Assert.Empty(game.Scene.Root.Children);
        Assert.Empty(game.Scene.Emitters);
        Assert.Equal(0, game.Runtime.TrackedNodes);
        Assert.False(game.App.Destroy(crate));
        Assert.Throws<ArgumentException>(() => game.App.Destroy(game.Scene.Root));
        game.Frame(3);
    }

    [Fact]
    public void A_pooled_instance_comes_back_as_the_prefab_describes_it()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        using var game = new Game();
        var prefabs = game.App.Prefabs;
        prefabs.Register("crate", CratePrefab());
        prefabs.Prewarm("crate", 2);
        Assert.Equal((0, 2), (prefabs.Count("crate"), prefabs.Pooled("crate")));
        Assert.Empty(Crate.Calls);

        var first = prefabs.Spawn("crate", new(0, 5, 0), configure: node => node.SetBehaviourField<Crate>("Health", 99));
        var script = game.App.GetBehaviour<Crate>(first)!;
        Assert.Equal(99, script.Health);
        game.Frame(20);
        script.Hurt(5);
        var lid = first.Find("Lid")!;
        first.Name = "Broken crate";
        first.Tag = null;
        first.Transform.Scale = new(3);
        first.Visible = false;
        first.Add(new Node("Arrow"));
        first.Components = first.Components! with { Trail = null };
        game.Scene.Root.Add(lid);
        game.App.Destroy(first.Find("Lamp")!);

        Assert.True(prefabs.Despawn(first));
        Assert.False(prefabs.Despawn(first));

        Assert.Equal((0, 2), (prefabs.Count("crate"), prefabs.Pooled("crate")));
        Assert.Empty(game.Scene.Root.Children);
        Assert.Equal(0, game.Runtime.TrackedNodes);
        Assert.Equal("stop Broken crate", Crate.Calls[^1]);

        var second = prefabs.Spawn("crate", new(1, 2, 3));

        Assert.Same(first, second);
        Assert.Equal("start Crate 25 True", Crate.Calls[^1]);
        Assert.NotSame(script, game.App.GetBehaviour<Crate>(second));
        Assert.Equal(["Lamp", "Lid"], second.Children.Select(child => child.Name));
        Assert.Equal(("crate", true, Vector3.One, new Vector3(1, 2, 3)),
            (second.Tag, second.Visible, second.Transform.Scale, second.Transform.Position));
        Assert.Equal(new Vector3(0, 0.6f, 0), lid.Transform.Position);
        Assert.Single(game.Scene.Trails);
        Assert.Equal(Vector3.Zero, game.App.GetBody(second)!.LinearVelocity);
    }

    [Fact]
    public void Two_hundred_instances_leave_nothing_behind()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        using var game = new Game();
        game.App.Prefabs.Register("crate", CratePrefab());
        // The first instance brings up the physics world itself.
        game.App.Destroy(game.App.Prefabs.Spawn("crate"));
        var tracked = game.Runtime.TrackedNodes;

        for (var round = 0; round < 2; round++)
        {
            var crates = Enumerable.Range(0, 200).Select(index => game.App.Prefabs.Spawn("crate", new(index % 20 * 3, 2 + index / 20 * 3, 0))).ToArray();
            Assert.Equal(200, game.App.Prefabs.Count("crate"));
            Assert.Equal(400, game.App.Physics.Bodies.Count);
            game.Frame(2);
            foreach (var crate in crates)
                if (round == 0) game.App.Destroy(crate);
                else game.App.Prefabs.Despawn(crate);
            game.Frame(2);

            Assert.Equal(tracked, game.Runtime.TrackedNodes);
            Assert.Empty(game.App.Physics.Bodies);
            Assert.Empty(game.Scene.Root.Children);
            Assert.Empty(game.Scene.Emitters);
            Assert.Empty(game.Scene.Trails);
            Assert.Empty(game.Scene.Flames);
            Assert.Equal(0, game.App.Prefabs.Count("crate"));
        }
        Assert.Equal(1, game.App.Physics.MaterialCount);
        Assert.Equal(200, game.App.Prefabs.Pooled("crate"));
    }

    [Fact]
    public void A_destroyed_kinematic_body_is_forgotten()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        using var game = new Game();
        var lift = game.App.Spawn(new Node("Lift") { Components = new() { Body = new() { Motion = BodyMotion.Kinematic } } });
        lift.Transform.Position = Vector3.UnitY;
        game.Frame(5);

        game.App.Destroy(lift);

        Assert.Equal(0, game.Runtime.TrackedNodes);
        Assert.Empty(game.App.Physics.Bodies);
    }

    [Fact]
    public void Instantiate_copies_a_live_subtree_with_its_own_ids()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        using var game = new Game(scene =>
        {
            var shelf = scene.Root.Add(new Node("Shelf"));
            shelf.Transform.Position = new(10, 0, 0);
            shelf.Transform.Scale = new(2);
            shelf.Add(CratePrefab());
        });
        var shelf = game.Scene.Root.Children[0];
        var source = shelf.Children[0];
        var mesh = new Mesh(null, new MeshData(), MeshUsage.Static);
        source.Find("Lamp")!.AddMeshRenderer(mesh);

        var copy = game.App.Instantiate(source, new Vector3(14, 4, 0));

        Assert.Same(shelf, copy.Parent);
        Assert.Equal(new Vector3(2, 2, 0), copy.Transform.Position);
        Assert.Equal(new Vector3(14, 4, 0), game.App.GetBody(copy)!.Position);
        Assert.Same(mesh, copy.Find("Lamp")!.MeshRenderer!.Mesh);
        Assert.Empty(Scene.AuthoredNodes(copy).Select(node => node.Id).Intersect(Scene.AuthoredNodes(source).Select(node => node.Id)));
        Assert.Same(copy.Find("Lid"), game.App.GetBehaviour<Crate>(copy)!.Lid);
        // The copy has its own field values.
        copy.SetBehaviourField<Crate>("Health", 1);
        Assert.Equal(25, source.GetBehaviourField<Crate>("Health"));
    }

    [Fact]
    public void A_node_built_in_code_goes_live_with_its_children()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        using var game = new Game();
        var group = new Node("Group");
        var crate = group.Add(CratePrefab());

        Assert.Same(group, game.App.Spawn(group));

        Assert.NotNull(game.App.GetBody(crate));
        Assert.NotNull(game.App.GetBehaviour<Crate>(crate));
        Assert.Throws<ArgumentException>(() => game.App.Spawn(crate));
        Assert.Throws<ArgumentException>(() => game.App.Spawn(new Node(), parent: new Node("Loose")));
        Assert.Throws<FileNotFoundException>(() => game.App.Prefabs.Spawn("ghost"));
    }

    [Fact]
    public void A_failing_Start_takes_the_instance_out_again()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        using var game = new Game();
        var bomb = CratePrefab();
        bomb.Children[1].Behaviours.Add(typeof(Bomb).FullName!);
        game.App.Prefabs.Register("bomb", bomb);

        Assert.Throws<InvalidOperationException>(() => game.App.Prefabs.Spawn("bomb"));

        Assert.Equal(["start Crate 25 True", "stop Crate"], Crate.Calls);
        Assert.Equal((0, 0), (game.App.Prefabs.Count("bomb"), game.Runtime.TrackedNodes));
        Assert.Empty(game.Scene.Root.Children);
    }

    [Fact]
    public void Nothing_joins_a_node_that_is_leaving_the_scene()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        using var game = new Game();
        game.App.Prefabs.Register("crate", CratePrefab());
        var parent = new Node("Barrel");
        parent.Add(new Node("Core") { Behaviours = { typeof(Hook).FullName! } });
        game.App.Spawn(parent);
        var refused = 0;
        Hook.Stopped = script =>
        {
            Assert.Throws<ArgumentException>(() => script.App.Prefabs.Spawn("crate", parent: script.Node.Parent));
            Assert.Throws<ArgumentException>(() => script.App.AddBehaviour<Hook>(script.Node));
            refused++;
            // Debris belongs beside the barrel.
            script.App.Prefabs.Spawn("crate");
        };

        game.App.Destroy(parent);

        Assert.Equal((1, 1), (refused, game.App.Prefabs.Count("crate")));
        game.App.Destroy(Assert.Single(game.Scene.Root.Children));
        Hook.Updates = 0;
        game.Frame(2);
        Assert.Empty(game.App.Physics.Bodies);
        Assert.Equal((0, 0), (game.Runtime.TrackedNodes, Hook.Updates));
    }

    [Fact]
    public void A_failing_Start_also_removes_what_an_earlier_Start_spawned()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        using var game = new Game();
        game.App.Prefabs.Register("crate", CratePrefab());
        Hook.Started = script => script.App.Prefabs.Spawn("crate", parent: script.Node);

        Assert.Throws<InvalidOperationException>(() => game.App.Spawn(new Node("Nest") { Behaviours = { typeof(Hook).FullName!, typeof(Bomb).FullName! } }));

        Assert.Empty(game.Scene.Root.Children);
        Assert.Empty(game.App.Physics.Bodies);
        Assert.Equal((0, 0), (game.App.Prefabs.Count("crate"), game.Runtime.TrackedNodes));
        Assert.Equal("stop Crate", Crate.Calls[^1]);
    }

    [Fact]
    public void A_body_with_a_setting_PhysX_refuses_leaves_nothing_in_the_world()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        using var game = new Game();
        var body = new BodySettings { Motion = BodyMotion.Dynamic, InertiaTensor = new(0, 1, 1) };

        Assert.Throws<ArgumentOutOfRangeException>(() => game.App.Spawn(new Node("Top") { Components = new() { Body = body } }));
        // Fails one step earlier, once the material is there and the body is not.
        Assert.ThrowsAny<Exception>(() => game.App.Spawn(new Node("Flat") { Components = new() { Body = body with { InertiaTensor = null, BoxSize = Vector3.Zero } } }));

        Assert.Empty(game.App.Physics.Bodies);
        Assert.Equal(1, game.App.Physics.MaterialCount);
    }

    [Fact]
    public void Scripts_spawn_and_remove_nodes_from_their_own_update()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        using var game = new Game();
        var fused = CratePrefab();
        fused.Behaviours.Add(typeof(Fuse).FullName!);
        game.App.Prefabs.Register("crate", CratePrefab());
        var host = game.App.Spawn(new Node("Spawner") { Behaviours = { typeof(CrateSpawner).FullName! } });
        var spawner = game.App.GetBehaviour<CrateSpawner>(host)!;

        var dropped = Enumerable.Range(0, 5).Select(index => spawner.Drop(new(index * 3, 1, 0))).ToArray();

        Assert.Equal(3, game.App.Prefabs.Count("crate"));
        Assert.Same(dropped[1], dropped[4]);
        Assert.Equal(game.App.Prefabs.Instances("crate").ToHashSet(), dropped[2..].ToHashSet());
        game.App.Spawn(fused);
        game.Frame();
        Assert.Null(fused.Parent);
        game.Frame();
    }

    [Fact]
    public void A_registered_prefab_can_be_replaced_and_unloaded_while_instances_live()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        var reads = 0;
        using var game = new Game(assets: new()
        {
            ReadPrefab = key =>
            {
                reads++;
                return key == "Props/crate.prefab.json" ? CratePrefab() : throw new FileNotFoundException(null, key);
            },
        });
        var prefabs = game.App.Prefabs;

        var read = prefabs.Spawn("Props/crate");
        prefabs.Spawn("Props\\crate.prefab.json");
        Assert.Equal((1, 2), (reads, prefabs.Count("Props/crate")));

        prefabs.Register("Props/crate", new Node("Barrel"));
        Assert.Equal("Barrel", prefabs.Spawn("Props/crate").Name);
        Assert.True(prefabs.Despawn(read));
        Assert.Equal((1, 0), (prefabs.Count("Props/crate"), prefabs.Pooled("Props/crate")));

        Assert.True(prefabs.Unload("Props/crate"));
        Assert.Equal("Crate", prefabs.Spawn("Props/crate").Name);
        Assert.Equal(2, reads);
    }

    [Fact]
    public void Exports_ship_the_prefabs_scripts_can_spawn_and_nothing_else()
    {
        var directory = Directory.CreateTempSubdirectory("vultured-spawn-");
        try
        {
            var project = new Workspace(directory.FullName);
            project.Initialize("Spawning", demo: false);
            var assets = new ProjectAssets(project.Assets);
            Save("Props/Shard", new Node("Shard"));
            var enemy = CratePrefab();
            enemy.SetBehaviourField<CrateSpawner>(nameof(CrateSpawner.Prefab), "Props/Shard.prefab.json");
            Save("enemy", enemy);
            Save("Props/Coin", new Node("Coin"));
            Save("Props/Barrel", new Node("Barrel"));
            Save("Props/Extra", new Node("Extra"));
            Save("Props/Unused", new Node("Unused"));
            // A prefab made of another one: the export resolves the link, so the inner asset does not ship.
            var scene = new Scene();
            var chest = scene.Root.Add(new Node("Chest"));
            new PrefabAssets(assets).Instantiate(scene, "Props/Unused.prefab.json", chest.Id);
            Save("Chest", chest);
            File.WriteAllText(Path.Combine(project.Assets, "Scripts", "Waves.cs"), """
                public sealed class Waves : Vultured.Behaviour
                {
                    public override void Start() { App.Prefabs.Spawn("enemy"); App.Prefabs.Spawn("Props\\Barrel"); App.Prefabs.Spawn("Chest.prefab.json"); Vultured.Log.Info("no such thing"); }
                }
                """);
            var level = new Scene();
            level.Root.SetBehaviourField<CrateSpawner>(nameof(CrateSpawner.Prefab), "Props/Coin.prefab.json");

            var shipped = BuildExport.SpawnablePrefabs(project, assets, [new("Level", level, "")], ["Props/Extra.prefab.json", "music.wav"]);

            Assert.Equal(["Chest.prefab.json", "Props/Barrel.prefab.json", "Props/Coin.prefab.json", "Props/Extra.prefab.json", "Props/Shard.prefab.json", "enemy.prefab.json"],
                shipped.Select(file => file.Name).Order(StringComparer.Ordinal));
            using var cooked = new MemoryStream();
            CookedDocument.WriteScene(cooked, shipped.Single(file => file.Name == "Chest.prefab.json").Scene);
            cooked.Position = 0;
            var read = SceneDocument.ReadPrefab(cooked);
            Assert.Null(read.Parent);
            Assert.Equal(["Chest", "Unused"], Scene.AuthoredNodes(read).Select(node => node.Name));
            Assert.All(Scene.AuthoredNodes(read), node => Assert.Null(node.Prefab));
            Assert.Throws<FileNotFoundException>(() => assets.ReadPrefab("ghost.prefab.json"));

            void Save(string name, Node node)
            {
                if (node.Parent is null) new Node("Parent").Add(node);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(project.Assets, name))!);
                new PrefabAssets(assets).Create(name + ".prefab.json", node);
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
