using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>
/// Where spawning, script callbacks, animation events and save games meet, through the desktop's scene runtime without a
/// window. Scenes change in the order the player changes them.
/// </summary>
[Collection("Physics")]
public sealed class GameplayIntegrationTests : IDisposable
{
    private static readonly Guid CoinId = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid MoonId = new("33333333-3333-3333-3333-333333333333");
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured gameplay ");

    public void Dispose() => _root.Delete(recursive: true);

    /// <summary>A prefab's script that uses every kind of callback: it goes off some time after it lands.</summary>
    private sealed class Grenade : Behaviour, ISaveable
    {
        public static readonly List<string> Calls = [];
        public float Fuse = 1;
        public int Bounces;
        public Node? Target;
        private string _owner = "";
        public int Steps;

        public override void Start() => Calls.Add(FormattableString.Invariant($"start {Fuse}"));
        public override void FixedUpdate(Time time) => Steps++;
        public override void OnCollisionEnter(Collision collision)
        {
            if (Bounces++ > 0) return;
            Calls.Add($"land on {collision.Other?.Name}");
            App.After(Fuse, () => App.Destroy(Node));
        }
        public override void Stop() => Calls.Add("stop");
        public void Throw(string owner) => _owner = owner;
        public string Owner => _owner;
        public void WriteState(SaveSection state) => state.Set("owner", _owner);
        public void ReadState(SaveSection state) => _owner = state.Get("owner", "");
    }

    /// <summary>Runs what a test hands it, by node name.</summary>
    private sealed class Hook : Behaviour
    {
        public static readonly Dictionary<string, Action<Hook>> Started = [], Stopped = [], Touched = [];
        public static readonly List<string> Markers = [];
        public static Action<Hook>? Marked;
        public override void Start() => Started.GetValueOrDefault(Node.Name)?.Invoke(this);
        public override void Stop() => Stopped.GetValueOrDefault(Node.Name)?.Invoke(this);
        public override void OnCollisionEnter(Collision collision) => Touched.GetValueOrDefault(Node.Name)?.Invoke(this);
        public override void OnAnimationEvent(AnimationEvent marker)
        {
            Markers.Add(marker.Name);
            Marked?.Invoke(this);
        }
    }

    private sealed class Game : IDisposable
    {
        private readonly ScriptAssembly _scripts = new([typeof(Grenade), typeof(Hook)]);
        private readonly Dictionary<string, (Scene Scene, SceneRuntime Runtime)> _running = [];
        private readonly Dictionary<string, Action<Scene>> _scenes;
        private readonly SceneRuntimeResources _assets;

        public Game(DirectoryInfo root, Dictionary<string, Action<Scene>> scenes, SceneRuntimeResources? assets = null)
        {
            Grenade.Calls.Clear();
            Hook.Started.Clear();
            Hook.Stopped.Clear();
            Hook.Touched.Clear();
            Hook.Markers.Clear();
            Hook.Marked = null;
            (_scenes, _assets) = (scenes, assets ?? new());
            Loading = new(scenes.Keys, name =>
            {
                var scene = new Scene();
                _scenes[name](scene);
                return scene;
            }, Activate, Remove);
            Saves = new(new FileSaveStorage(root.FullName), Loading);
        }

        public SceneLoading Loading { get; }
        public SaveGames Saves { get; }
        public string[] Running => [.. _running.Keys];
        public Scene Scene(string name) => _running[name].Scene;
        public AppServices App(string name) => _running[name].Runtime.App;
        public SceneRuntime Runtime(string name) => _running[name].Runtime;

        public Game Play(string scene)
        {
            _ = Loading.Load(scene);
            return Frame();
        }

        public Game Frame(int count = 1)
        {
            for (var frame = 0; frame < count; frame++)
            {
                Loading.Update();
                foreach (var (_, runtime) in _running.Values.ToArray())
                {
                    runtime.App.Time.Advance(1f / 60);
                    runtime.Update(runtime.App.Time);
                    runtime.App.Time.CountFrame();
                }
            }
            return this;
        }

        public async Task Load(string slot)
        {
            var load = Saves.Load(slot);
            Frame(3);
            await load.WaitAsync(TimeSpan.FromSeconds(10));
        }

        private void Activate(string name, Scene scene, SceneLoadMode mode)
        {
            var runtime = new SceneRuntime(null!, scene, null,
                _assets with { Scenes = Loading, Saves = new(Saves, name, mode == SceneLoadMode.Additive) }, isolatedWidgets: true, sharedScripts: _scripts);
            if (mode == SceneLoadMode.Replace) Saves!.Replace(() => { foreach (var old in _running.Keys.ToArray()) Remove(old); });
            _running.Add(name, (scene, runtime));
        }

        private void Remove(string name)
        {
            if (_running.Remove(name, out var item)) item.Runtime.Dispose();
        }

        public void Dispose()
        {
            foreach (var name in _running.Keys.ToArray()) Remove(name);
            Loading.Dispose();
            Saves.Close();
            _scripts.Unload();
        }
    }

    private static Node Scripted(string name, NodeComponents? components = null) =>
        new(name) { Components = components, Behaviours = { typeof(Hook).FullName! } };

    private static void Floor(Scene scene)
    {
        var floor = scene.Root.Add(new Node("Floor") { Components = new() { Body = new() { BoxSize = new(20, 1, 20) } } });
        floor.Transform.Position = new(0, -0.5f, 0);
    }

    private static readonly BodySettings Ball = new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Radius = 0.25f, Restitution = 0 };

    private static Node GrenadePrefab()
    {
        var grenade = new Node("Grenade") { Components = new() { Body = Ball, Saveable = new() }, Behaviours = { typeof(Grenade).FullName! } };
        grenade.SetBehaviourField<Grenade>(nameof(Grenade.Fuse), 0.5f);
        var pin = grenade.Add(new Node("Pin") { Components = new() { Saveable = new() } });
        grenade.SetBehaviourField<Grenade>(nameof(Grenade.Target), pin);
        return grenade;
    }

    private static SceneRuntimeResources Prefabs => new()
    {
        ReadPrefab = key => key == "Grenade.prefab.json" ? GrenadePrefab() : throw new FileNotFoundException("no such prefab", key),
    };

    [PhysXFact]
    public void A_spawned_prefab_gets_its_fields_callbacks_and_timers_which_follow_the_time_scale()
    {
        using var game = new Game(_root, new() { ["Yard"] = Floor }, Prefabs).Play("Yard");
        var app = game.App("Yard");
        app.Time.Scale = 0.5f;
        var grenade = app.Prefabs.Spawn("Grenade", new(0, 0.26f, 0));
        var script = app.GetBehaviour<Grenade>(grenade)!;

        game.Frame(20);
        Assert.Equal(["start 0.5", "land on Floor"], Grenade.Calls);
        Assert.InRange(script.Steps, 9, 11);
        // Half a second of game time lasts a second.
        game.Frame(35);
        Assert.Same(game.Scene("Yard").Root, grenade.Parent);
        game.Frame(20);

        Assert.Null(grenade.Parent);
        Assert.Equal(["start 0.5", "land on Floor", "stop"], Grenade.Calls);
        Assert.Single(app.Physics.Bodies);
        Assert.Equal(1, game.Runtime("Yard").TrackedNodes);
    }

    [PhysXTheory]
    [InlineData("self")]
    [InlineData("other")]
    [InlineData("respawn")]
    public void Nodes_can_be_destroyed_and_spawned_inside_a_collision_callback(string what)
    {
        using var game = new Game(_root, new() { ["Yard"] = scene => { } }).Play("Yard");
        var app = game.App("Yard");
        var ground = app.Spawn(Scripted("Ground", new() { Body = new() { BoxSize = new(20, 1, 20) } }));
        app.Prefabs.Register("ball", Scripted("Ball", new() { Body = Ball }));
        var hits = 0;
        Hook.Touched["Ball"] = script =>
        {
            hits++;
            if (what == "other") app.Destroy(ground);
            else app.Prefabs.Despawn(script.Node);
            if (what == "respawn") app.Prefabs.Spawn("ball", new(0, 3, 0));
        };
        var groundHits = 0;
        Hook.Touched["Ground"] = _ => groundHits++;
        for (var ball = 0; ball < 3; ball++) app.Prefabs.Spawn("ball", new(ball * 2, 0.8f, 0));

        game.Frame(120);

        var live = app.Prefabs.Count("ball");
        Assert.Equal(what == "self" ? 0 : 3, live);
        Assert.True(hits >= (what == "other" ? 1 : 3) && groundHits <= hits);
        Assert.Equal(live + (what == "other" ? 0 : 1), app.Physics.Bodies.Count);
        Assert.Equal(app.Physics.Bodies.Count, game.Runtime("Yard").TrackedNodes);
    }

    /// <summary>One moving node and a clip of one second with a marker at half of it.</summary>
    private static ImportedModel Dancer() => new("Dancer", [new("Body", Vector3.Zero, Quaternion.Identity, Vector3.One, -1, [], -1, -1)], [0], [], [], [], [],
        [new("Step", [new VectorChannel(0, AnimationPath.Translation, AnimationInterpolation.Linear, [0, 1], [Vector3.Zero, Vector3.UnitX])]) { Events = [new("foot", 0.5f)] }]);

    private static Game Stage(DirectoryInfo root)
    {
        var game = new Game(root, new() { ["Yard"] = scene => { } }, new() { ReadModel = _ => Dancer() }).Play("Yard");
        var dancer = ModelHierarchy.CreateHierarchy(Dancer(), "dancer.glb");
        dancer.Components = new() { Animator = new() { Asset = "dancer.glb", ClipIndex = 0 } };
        dancer.Behaviours.Add(typeof(Hook).FullName!);
        game.App("Yard").Prefabs.Register("dancer", dancer);
        return game;
    }

    [PhysXFact]
    public void Animation_events_of_a_spawned_model_follow_the_time_scale()
    {
        using var game = Stage(_root);
        var app = game.App("Yard");
        app.Prefabs.Spawn("dancer");
        game.Frame(120);
        Assert.Equal(2, Hook.Markers.Count);
        app.Time.Scale = 0;
        game.Frame(120);
        Assert.Equal(2, Hook.Markers.Count);
        app.Time.Scale = 0.5f;
        game.Frame(240);
        Assert.Equal(4, Hook.Markers.Count);
    }

    [PhysXFact]
    public void An_animation_event_can_destroy_its_node_and_spawn_another()
    {
        using var game = Stage(_root);
        var app = game.App("Yard");
        var spawned = 0;
        Hook.Marked = script =>
        {
            app.Prefabs.Despawn(script.Node);
            if (spawned++ < 2) app.Prefabs.Spawn("dancer");
        };
        app.Prefabs.Spawn("dancer");
        app.Prefabs.Spawn("dancer");

        game.Frame(200);

        Assert.Equal(4, Hook.Markers.Count);
        Assert.Equal((0, 0), (app.Prefabs.Count("dancer"), game.Runtime("Yard").TrackedNodes));
    }

    [PhysXFact]
    public async Task A_save_brings_spawned_prefabs_back_where_they_were()
    {
        using var game = new Game(_root, new() { ["Yard"] = scene =>
        {
            var shelf = scene.Root.Add(Scripted("Shelf"));
            shelf.Id = CoinId;
        } }, Prefabs);
        // The level spawns one by itself, which must not come on top of the saved ones.
        Hook.Started["Shelf"] = hook => hook.App.Prefabs.Spawn("Grenade", new(0, 90, 0));
        game.Play("Yard");
        var app = game.App("Yard");
        var own = Assert.Single(app.Prefabs.Instances("Grenade"));
        var shelved = app.Prefabs.Spawn("Grenade", new(3, 50, 0), parent: game.Scene("Yard").Root.Find("Shelf"));
        app.GetBody(shelved)!.LinearVelocity = new(0, 7, 0);
        app.GetBehaviour<Grenade>(shelved)!.Throw("Ann");
        app.GetBehaviour<Grenade>(shelved)!.Bounces = 4;
        app.GetBehaviour<Grenade>(own)!.Target = shelved;
        shelved.Find("Pin")!.Visible = false;
        var ids = (own.Id, shelved.Id);
        await game.Saves.Save("slot");
        app.Prefabs.Spawn("Grenade", new(9, 50, 0));

        await game.Load("slot");

        app = game.App("Yard");
        var loaded = app.Prefabs.Instances("Grenade");
        Assert.Equal(2, loaded.Length);
        Assert.Equal(2, app.Physics.Bodies.Count);
        var (first, second) = (loaded.Single(node => node.Id == ids.Item1), loaded.Single(node => node.Id == ids.Item2));
        Assert.NotSame(shelved, second);
        Assert.Equal("Shelf", second.Parent!.Name);
        Assert.False(second.Find("Pin")!.Visible);
        Assert.InRange(second.WorldMatrix.Translation.Y, 50, 50.5f);
        Assert.Equal(3, second.WorldMatrix.Translation.X, 3);
        Assert.InRange(app.GetBody(second)!.LinearVelocity.Y, 6, 7);
        var script = app.GetBehaviour<Grenade>(second)!;
        Assert.Equal(("Ann", 4), (script.Owner, script.Bounces));
        // References survive, inside an instance and between two of them.
        Assert.Same(second.Find("Pin"), script.Target);
        Assert.Same(second, app.GetBehaviour<Grenade>(first)!.Target);
        // They are ordinary instances afterwards.
        Assert.True(app.Prefabs.Despawn(second));
        await game.Saves.Save("slot");
        await game.Load("slot");
        Assert.Equal(ids.Item1, Assert.Single(game.App("Yard").Prefabs.Instances("Grenade")).Id);
    }

    [PhysXFact]
    public async Task A_saved_prefab_the_game_no_longer_has_is_left_out()
    {
        using (var old = new Game(_root, new() { ["Yard"] = Floor }).Play("Yard"))
        {
            old.App("Yard").Prefabs.Register("Relic", GrenadePrefab());
            old.App("Yard").Prefabs.Spawn("Relic");
            old.Saves.Data.Set("coins", 2);
            await old.Saves.Save("slot");
        }
        using var game = new Game(_root, new() { ["Yard"] = Floor }).Play("Yard");

        await game.Load("slot");

        Assert.Equal(2, game.Saves.Data.Get("coins", 0));
        Assert.Equal("Floor", Assert.Single(game.Scene("Yard").Root.Children).Name);
    }

    [PhysXFact]
    public async Task Without_a_scene_catalog_a_load_puts_the_spawned_prefabs_back_in_place()
    {
        var saves = new SaveGames(new FileSaveStorage(_root.FullName));
        var scripts = new ScriptAssembly([typeof(Grenade)]);
        using var runtime = new SceneRuntime(null!, new Scene(), null, Prefabs with { Saves = new(saves) }, isolatedWidgets: true, sharedScripts: scripts);
        var app = runtime.App;
        var kept = app.Prefabs.Spawn("Grenade", new(0, 50, 0));
        var id = kept.Id;
        await saves.Save("slot");
        app.Prefabs.Despawn(kept);
        app.Prefabs.Spawn("Grenade", new(5, 50, 0));

        for (var round = 0; round < 2; round++)
        {
            _ = saves.Load("slot");
            app.Time.Advance(1f / 60);
            runtime.Update(app.Time);
            var loaded = Assert.Single(app.Prefabs.Instances("Grenade"));
            Assert.Equal((id, 0f), (loaded.Id, loaded.Transform.Position.X));
        }
        app.Prefabs.Spawn("Grenade");
        Assert.Equal(4, app.Prefabs.Instances("Grenade").SelectMany(Scene.AuthoredNodes).Select(node => node.Id).Distinct().Count());
        saves.Close();
    }

    private static Dictionary<string, Action<Scene>> TwoScenes => new()
    {
        ["Yard"] = scene =>
        {
            scene.Root.Add(Scripted("Purse"));
            scene.Root.Add(new Node("Coin") { Id = CoinId, Components = new() { Saveable = new() } });
        },
        ["Sky"] = scene => scene.Root.Add(new Node("Moon") { Id = MoonId, Components = new() { Saveable = new() } }),
        ["Cave"] = scene => { },
    };

    private static Node Moon(Game game) => game.Scene("Sky").Root.Find("Moon")!;

    [PhysXFact]
    public async Task An_additive_scene_that_a_script_loads_in_Start_gets_its_saved_state()
    {
        using var game = new Game(_root, TwoScenes);
        Hook.Started["Purse"] = hook => hook.App.Scenes.Load("Sky", SceneLoadMode.Additive);
        game.Play("Yard").Frame(2);
        Moon(game).Transform.Position = new(0, 9, 0);
        await game.Saves.Save("night");
        Moon(game).Transform.Position = Vector3.Zero;

        await game.Load("night");

        Assert.Equal(new Vector3(0, 9, 0), Moon(game).Transform.Position);
        // Only the load restores it: a scene brought in again later starts fresh.
        _ = game.Loading.Unload("Sky");
        _ = game.Loading.Load("Sky", SceneLoadMode.Additive);
        game.Frame(2);
        Assert.Equal(Vector3.Zero, Moon(game).Transform.Position);
    }

    [PhysXFact]
    public async Task The_later_of_two_quick_loads_wins_in_every_scene()
    {
        using var game = new Game(_root, TwoScenes).Play("Yard");
        _ = game.Loading.Load("Sky", SceneLoadMode.Additive);
        game.Frame(2);
        foreach (var height in new[] { 1, 2 })
        {
            Moon(game).Transform.Position = new(0, height, 0);
            await game.Saves.Save($"slot {height}");
        }

        var first = game.Saves.Load("slot 1");
        await game.Load("slot 2");

        Assert.Equal(new Vector3(0, 2, 0), Moon(game).Transform.Position);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(10)));
        // Nor does a load go on in a scene that replaced it.
        first = game.Saves.Load("slot 1");
        _ = game.Loading.Load("Cave");
        game.Frame(4);
        Assert.Equal(["Cave"], game.Running);
    }

    [PhysXFact]
    public async Task What_the_old_scene_writes_as_it_stops_stays_out_of_the_loaded_save()
    {
        using var game = new Game(_root, TwoScenes);
        var coins = 0;
        Hook.Started["Purse"] = hook => coins = hook.App.Saves.Data.Get("coins", 0);
        Hook.Stopped["Purse"] = hook => hook.App.Saves.Data.Set("coins", coins);
        game.Play("Yard");
        game.Saves.Data.Set("coins", 5);
        await game.Saves.Save("poor");
        coins = 50;
        game.Play("Cave").Play("Yard");
        // Across an ordinary change of scene the values carry over.
        Assert.Equal(50, coins);

        Hook.Started["Purse"] = hook => Assert.Equal(5, hook.App.Saves.Data.Get("coins", 0));
        await game.Load("poor");

        Assert.Equal((5, "poor"), (game.Saves.Data.Get("coins", 0), game.Saves.Current));
    }

    [PhysXFact]
    public async Task A_load_that_fails_in_Start_leaves_the_running_game_untouched()
    {
        using var game = new Game(_root, new() { ["Yard"] = scene => { scene.Root.Add(Scripted("Purse")); scene.Root.Add(Scripted("Trap")); } }).Play("Yard");
        await game.Saves.Save("slot");
        game.Saves.Data.Set("coins", 50);
        Hook.Stopped["Purse"] = hook => hook.App.Saves.Data.Set("coins", 1);
        Hook.Started["Trap"] = _ => throw new InvalidOperationException("sprung");

        await Assert.ThrowsAsync<InvalidOperationException>(() => game.Load("slot"));

        Assert.Equal(50, game.Saves.Data.Get("coins", 0));
        Hook.Stopped.Clear();
    }

    [PhysXFact]
    public async Task A_save_from_Stop_holds_the_scene_that_is_ending()
    {
        using var game = new Game(_root, TwoScenes).Play("Yard");
        _ = game.Loading.Load("Sky", SceneLoadMode.Additive);
        game.Frame(2);
        game.Scene("Yard").Root.Find("Coin")!.Transform.Position = Vector3.UnitX;
        game.Saves.Data.Set("coins", 7);
        Task<SaveInfo>? saved = null;
        Hook.Stopped["Purse"] = hook => saved = hook.App.Saves.Save("auto");

        game.Play("Cave");

        Assert.Equal("Yard", (await saved!).Scene);
        Hook.Stopped.Clear();
        await game.Load("auto");
        Assert.Equal(7, game.Saves.Data.Get("coins", 0));
        Assert.Equal(["Sky", "Yard"], game.Running.Order());
        Assert.Equal(Vector3.UnitX, game.Scene("Yard").Root.Find("Coin")!.Transform.Position);
    }

    [PhysXFact]
    public async Task A_destroyed_node_stays_away_after_a_load()
    {
        using var game = new Game(_root, TwoScenes).Play("Yard");
        game.App("Yard").Destroy(game.Scene("Yard").Root.Find("Coin")!);
        await game.Saves.Save("slot");

        for (var round = 0; round < 2; round++)
        {
            await game.Load("slot");
            Assert.Null(game.Scene("Yard").Root.Find("Coin"));
            // Saved again after the load, it is still remembered.
            await game.Saves.Save("slot");
        }
    }

    [PhysXFact]
    public async Task A_load_a_script_asked_for_completes_although_the_script_is_gone()
    {
        using var game = new Game(_root, TwoScenes).Play("Yard");
        await game.Saves.Save("slot");
        Task<SaveInfo>? load = null;
        Hook.Started["Menu"] = hook => load = hook.App.Saves.Load("slot");
        game.App("Yard").Spawn(Scripted("Menu"));

        game.Frame(2);

        Assert.Equal("slot", (await load!.WaitAsync(TimeSpan.FromSeconds(10))).Slot);
    }

    [Fact]
    public async Task A_saved_2D_body_flies_on_and_a_character_returns()
    {
        using var game = new Game(_root, new()
        {
            ["Level"] = scene =>
            {
                scene.Root.Add(new Node("Coin") { Id = CoinId, Components = new() { RigidBody2D = new() { GravityScale = 0, LinearDamping = 0, AngularDamping = 0 }, Saveable = new() } });
                scene.Root.Add(new Node("Hero") { Id = MoonId, Components = new() { Character2D = new() { GravityScale = 0 }, Saveable = new() } });
            },
        });
        game.Play("Level");
        var app = game.App("Level");
        var body = app.GetBody2D(game.Scene("Level").Root.Find("Coin")!)!;
        (body.LinearVelocity, body.AngularVelocity) = (new(3, 2), 1.5f);
        app.GetCharacter2D(game.Scene("Level").Root.Find("Hero")!)!.Position = new(-8, 4);
        game.Frame(30);
        var saved = body.Position;
        await game.Saves.Save("slot");
        game.Frame(60);

        await game.Load("slot");

        var root = game.Scene("Level").Root;
        body = game.App("Level").GetBody2D(root.Find("Coin")!)!;
        Assert.Equal((new Vector2(3, 2), 1.5f), (body.LinearVelocity, body.AngularVelocity));
        Assert.InRange(Vector2.Distance(body.Position, saved), 0, 0.5f);
        var from = body.Position;
        game.Frame(60);
        Assert.Equal(3, body.Position.X - from.X, 0.1f);
        Assert.Equal(-8, game.App("Level").GetCharacter2D(root.Find("Hero")!)!.Position.X, 0.01f);
    }
}
