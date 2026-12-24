using System.Numerics;
using Vultured.Physics;
using Vultured.Physics2D;

namespace Vultured.Tests;

/// <summary>Surface types in a running scene: what colliders are made of, and the sounds, prefabs and decals of steps and impacts, driven from scripts.</summary>
[Collection("Physics")]
public sealed class SurfaceTests : IDisposable
{
    private const float Frame = 1f / 60;

    private static readonly SurfaceType Wood = new()
    {
        Tag = "Flammable", Friction = 0.7f, Impacts = new() { Clips = ["wood-1.wav", "wood-2.wav"] }, Footsteps = new() { Clips = ["wood-step.wav"], Bus = "Steps" },
        ImpactPrefab = "Splinters", ImpactDecal = new() { AlbedoTexture = "dent.png", Lifetime = 5 },
    };
    private static readonly SurfaceType Metal = new()
    {
        Impacts = new() { Clips = ["clang.wav"] }, Slides = new() { Clips = ["scrape.wav"] }, Footsteps = new() { Clips = ["metal-step.wav"] }, FootstepPrefab = "Sparks",
    };

    private readonly ScriptAssembly _scripts = new(Type.EmptyTypes);
    private readonly Time _time = new();
    private readonly Scene _scene = new();
    private readonly List<SurfaceEffect> _played = [];
    private readonly SceneRuntime _runtime;

    public SurfaceTests()
    {
        // A tenth of a second of sound, so that voices end during a test.
        _runtime = new(null!, _scene, null, new()
        {
            ReadPcm = key => key == "missing.wav" ? throw new FileNotFoundException(key) : new([.. Enumerable.Repeat((short)16384, 4800)], 1, 48000),
            ReadPrefab = key => new Node(key),
            OpenAsset = key => key == "Grass.surfacetype"
                ? new MemoryStream("""{ "tag": "Soft", "footsteps": { "clips": ["grass.wav"] } }"""u8.ToArray()) : throw new FileNotFoundException(key),
            Saves = new(new SaveGames(new FileSaveStorage(Path.Combine(Path.GetTempPath(), "vultured-surface-tests")))),
        }, isolatedWidgets: true, sharedScripts: _scripts);
        App.Surfaces.Types.Register("Wood", Wood);
        App.Surfaces.Types.Register("Metal", Metal);
        App.Surfaces.Played += _played.Add;
    }

    private AppServices App => _runtime.App;

    public void Dispose()
    {
        _runtime.Dispose();
        _scripts.Unload();
    }

    private void Run(float seconds, Action? each = null)
    {
        for (var frame = 0; frame < MathF.Round(seconds / Frame); frame++)
        {
            _time.Advance(Frame);
            _runtime.Update(_time);
            App.Audio.Render(Frame);
            each?.Invoke();
        }
    }

    private Node Add(string name, NodeComponents components, Vector3 position = default)
    {
        var node = new Node(name) { Components = components };
        node.Transform.Position = position;
        return App.Spawn(node);
    }

    private Node Floor(string? surface, float x = 0) =>
        Add("Floor", new() { Body = new() { BoxSize = new(10, 1, 10), Offset = new(0, -0.5f, 0), Surface = surface } }, new(x, 0, 0));

    private Node Crate(string? surface, Vector3 position, float bounce = 0) =>
        Add("Crate", new() { Body = new() { Motion = BodyMotion.Dynamic, BoxSize = Vector3.One, Surface = surface, Restitution = bounce } }, position);

    /// <summary>The example script: a crate that notes what it lands on and answers a hit.</summary>
    private sealed class Landing : Behaviour
    {
        public string? On { get; private set; }
        public string? Own { get; private set; }

        public override void OnCollisionEnter(Collision collision)
        {
            On = collision.Surface?.Key;
            Own = collision.Contacts[0].OwnSurface?.Key;
        }
    }

    [PhysXFact]
    public void A_crate_that_lands_plays_its_own_sound_and_the_dust_and_the_mark_of_the_floor()
    {
        Floor("Wood");
        var crate = Crate("Metal", new(0, 3, 0));
        var script = App.AddBehaviour<Landing>(crate);
        Run(2);

        var hit = Assert.Single(_played, effect => effect.Kind == SurfaceEffectKind.Impact);
        Assert.Equal(("Wood", "Metal", "clang.wav"), (hit.Surface!.Key, hit.Other!.Key, hit.Clip));
        Assert.Same(crate, hit.OtherNode);
        Assert.InRange(hit.Speed, 6, 7.5f); // It fell 2.5 m.
        Assert.Equal("Splinters.prefab.json", hit.Prefab!.Name);
        Assert.True(Vector3.Distance(Vector3.UnitY, hit.Normal) < 0.01f);
        Assert.Equal(1, _scene.Decals.Count);
        Assert.Equal(("Wood", "Metal"), (script.On, script.Own));
    }

    [PhysXFact]
    public void The_type_replaces_friction_and_bounce_until_the_collider_lets_go_of_it()
    {
        App.Surfaces.Types.Register("Rubber", new() { Friction = 1.2f, Bounce = 0.9f });
        var material = App.Physics.CreateMaterial(0.2f, 0.1f, 0);
        material.Surface = "Rubber";
        Floor(null);
        var ball = App.Physics.CreateDynamic(new ColliderShape.Sphere(0.5f), new(0, 3, 0), Quaternion.Identity, material);
        var top = 0f;
        var fell = false;
        Run(2, () =>
        {
            fell |= ball.Position.Y < 0.7f;
            if (fell) top = MathF.Max(top, ball.Position.Y);
        });
        Assert.InRange(top, 1, 2.9f);
        Assert.Equal((0.2f, 0f), (material.StaticFriction, material.Restitution)); // What it was given stays readable.

        material.Surface = null;
        ball.SetPose(new(0, 3, 0), Quaternion.Identity);
        ball.LinearVelocity = default;
        (top, fell) = (0, false);
        Run(2, () =>
        {
            fell |= ball.Position.Y < 0.55f;
            if (fell) top = MathF.Max(top, ball.Position.Y);
        });
        Assert.InRange(top, 0.4f, 0.6f);
    }

    [PhysXFact]
    public void Queries_in_both_worlds_name_the_surface_they_hit()
    {
        Floor("Wood");
        Floor(null, x: 20);
        Assert.True(App.Physics.Raycast(new Ray(new(0, 2, 0), -Vector3.UnitY), 5, out var ray));
        Assert.True(App.Physics.SphereCast(new(0, 2, 0), 0.2f, -Vector3.UnitY, 5, out var sweep));
        Assert.Equal(("Wood", "Flammable", "Wood"), (ray.Surface!.Key, ray.Surface.Tag, sweep.Surface!.Key));
        Assert.True(App.Physics.Raycast(new Ray(new(20, 2, 0), -Vector3.UnitY), 5, out var plain));
        Assert.Null(plain.Surface);

        Add("Ledge", new() { RigidBody2D = new() { Motion = BodyMotion.Static, Colliders = [new() { Size = new(2, 1), Surface = "Metal" }] } });
        Run(Frame);
        Assert.True(App.Physics2D.Raycast(new(0, 3), -Vector2.UnitY, 5, out var flat));
        Assert.True(App.Physics2D.BoxCast(new(0, 3), Vector2.One, 0, -Vector2.UnitY, 5, out var box));
        Assert.Equal(("Metal", "Metal"), (flat.Surface!.Key, box.Surface!.Key));
    }

    [Fact]
    public void An_asset_answers_by_its_key_until_a_script_replaces_it()
    {
        Assert.Equal(("Grass.surfacetype", "Soft"), (App.Surfaces.Types.Get("Grass.surfacetype")!.Key, App.Surfaces.Types.Get("Grass.surfacetype")!.Tag));
        Assert.Null(App.Surfaces.Types.Get("Nowhere.surfacetype"));
        App.Surfaces.Types.Register("Grass.surfacetype", new() { Tag = "Frozen" });
        Assert.Equal("Frozen", App.Surfaces.Types.Get("Grass.surfacetype")!.Tag);
        Assert.True(App.Surfaces.Types.Remove("Grass.surfacetype"));
        Assert.Equal("Soft", App.Surfaces.Types.Get("Grass.surfacetype")!.Tag);
        Assert.Throws<ArgumentException>(() => App.Surfaces.Types.Register("Ice", new() { Bounce = 2 }));
    }

    [Fact]
    public void The_most_specific_response_wins_and_what_it_leaves_out_falls_back()
    {
        var (wood, metal) = (App.Surfaces.Types.Get("Wood"), App.Surfaces.Types.Get("Metal"));
        Assert.Equal(("clang.wav", "Splinters"), Pair(App.Surfaces.Resolve(metal, wood, 3)));
        Assert.Equal("wood-1.wav", Pair(App.Surfaces.Resolve(null, wood, 3)).Item1);
        Assert.Equal((null, null), Pair(App.Surfaces.Resolve(null, null, 3)));

        _scene.SurfaceEffects = _scene.SurfaceEffects with
        {
            Responses =
            [
                new() { A = "Wood", Prefab = "Dust" },
                new() { A = "Wood", B = "Metal", Sounds = new() { Clips = ["knock.wav"] } },
                new() { A = "Metal", B = "Wood", MinSpeed = 6, Sounds = new() { Clips = ["crash.wav"] }, Prefab = "" },
            ],
        };
        // Either order of the pair, and the fastest of the equal ones.
        Assert.Equal(("knock.wav", "Splinters"), Pair(App.Surfaces.Resolve(metal, wood, 3)));
        Assert.Equal(("knock.wav", null), Pair(App.Surfaces.Resolve(wood, metal, 3)) with { Item2 = null });
        Assert.Equal(("crash.wav", null), Pair(App.Surfaces.Resolve(metal, wood, 9)));
        Assert.Equal(("wood-1.wav", "Dust"), Pair(App.Surfaces.Resolve(null, wood, 9)));

        static (string?, string?) Pair(SurfaceReaction reaction) => (reaction.Sounds?.Clips[0], reaction.Prefab);
    }

    [PhysXFact]
    public void A_pile_of_crates_stays_within_the_limits()
    {
        _scene.SurfaceEffects = _scene.SurfaceEffects with { MaxImpactsPerSecond = 5, MaxVoices = 3 };
        Floor("Wood");
        for (var index = 0; index < 24; index++) Crate("Wood", new(index % 5 * 1.4f - 3, 2 + index * 0.6f, index % 3 * 1.4f - 1.4f));
        var times = new List<double>();
        App.Surfaces.Played += effect => { if (effect.Kind == SurfaceEffectKind.Impact) times.Add(_time.Total); };
        var most = 0;
        Run(4, () => most = Math.Max(most, App.Surfaces.PlayingVoices));

        Assert.True(times.Count >= 5, $"{times.Count} impacts");
        Assert.All(times, start => Assert.InRange(times.Count(time => time >= start && time < start + 0.98), 1, 5));
        Assert.InRange(most, 1, 3);
    }

    [PhysXFact]
    public void A_light_touch_is_silent_and_scripts_can_turn_impacts_off()
    {
        Floor("Wood");
        Crate("Wood", new(0, 0.52f, 0));
        Run(1);
        Assert.Empty(_played);

        _scene.SurfaceEffects = _scene.SurfaceEffects with { Impacts = false };
        Crate("Wood", new(3, 3, 0));
        Run(2);
        Assert.Empty(_played);
    }

    [PhysXFact]
    public void A_crate_that_slides_sounds_until_it_stops()
    {
        Floor("Wood");
        var crate = Crate("Metal", new(-3, 0.5f, 0));
        Run(0.2f);
        App.GetBody(crate)!.LinearVelocity = new(4, 0, 0);
        Run(0.2f);
        Assert.Equal(1, App.Surfaces.PlayingSlides);
        Assert.Equal("scrape.wav", Assert.Single(_played, effect => effect.Kind == SurfaceEffectKind.Slide).Clip);
        Run(3);
        Assert.Equal(0, App.Surfaces.PlayingSlides);
    }

    [PhysXFact]
    public void A_slide_is_silent_while_the_game_is_paused()
    {
        Floor("Wood");
        var crate = Crate("Metal", new(-3, 0.5f, 0));
        Run(0.2f);
        App.GetBody(crate)!.LinearVelocity = new(4, 0, 0);
        Run(0.2f);
        var voice = Assert.Single(_played, effect => effect.Kind == SurfaceEffectKind.Slide).Source!;
        _time.Scale = 0;
        Run(1);
        Assert.False(voice.IsPlaying);
        _time.Scale = 1;
        Run(0.05f);
        Assert.True(voice.IsPlaying);
    }

    [PhysXFact]
    public void A_crate_that_rides_a_conveyor_does_not_slide()
    {
        Floor("Metal");
        Add("Belt", new() { ForceZone = new() { Mode = ForceZoneMode.Conveyor, Size = new(20, 4, 20), Direction = Vector3.UnitX, Strength = 2 } });
        var crate = Crate("Metal", new(-3, 0.5f, 0));
        Run(2);
        Assert.InRange(App.GetBody(crate)!.LinearVelocity.X, 1.8f, 2.2f);
        Assert.Equal(0, App.Surfaces.PlayingSlides);
    }

    /// <summary>Carries what stands on it, as a script does that moves a lift in Update.</summary>
    private sealed class Lift : Behaviour
    {
        public override void Update(Time time) => Node.Transform.Position += new Vector3(2 * time.Delta, 0, 0);
    }

    [PhysXTheory]
    [InlineData(60)]
    [InlineData(144)]
    public void A_crate_that_rides_a_moving_platform_does_not_scrape_whatever_the_frame_rate(int rate)
    {
        var platform = Add("Platform", new() { Body = new() { Motion = BodyMotion.Kinematic, BoxSize = new(4, 1, 4), Surface = "Metal" } }, new(0, -0.5f, 0));
        Crate("Metal", new(0, 0.5f, 0));
        Run(0.5f);
        App.AddBehaviour<Lift>(platform);
        var sounding = 0;
        for (var frame = 0; frame < 3 * rate; frame++)
        {
            _time.Advance(1.0 / rate);
            _runtime.Update(_time);
            // The start pulls the platform away under the crate.
            if (frame > rate && App.Surfaces.PlayingSlides > 0) sounding++;
        }
        Assert.Equal(0, sounding);
    }

    [PhysXFact]
    public void A_prefab_despawned_early_and_spawned_again_by_the_game_stays()
    {
        Floor("Wood");
        Crate("Metal", new(0, 1, 0));
        Run(0.6f);
        var dust = Assert.Single(_played, effect => effect.Prefab is not null).Prefab!;
        App.Prefabs.Despawn(dust);
        Assert.Same(dust, App.Prefabs.Spawn("Splinters"));
        Run(3);
        Assert.Equal(1, App.Prefabs.Count("Splinters"));
    }

    [PhysXFact]
    public void Crates_at_rest_with_a_surface_make_no_garbage()
    {
        Floor("Wood");
        for (var index = 0; index < 16; index++) App.GetBody(Crate("Metal", new(index % 4 * 2 - 3, 0.5f, index / 4 * 2 - 3)))!.SleepThreshold = 0;
        Run(1);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var contact = 0; contact < 100; contact++) App.Surfaces.Contacts.Add(new(this, _scene, null, null, Wood, Metal, default, Vector3.UnitY, 0, default, false, false));
        App.Surfaces.Update(Frame);
        before = GC.GetAllocatedBytesForCurrentThread();
        for (var contact = 0; contact < 100; contact++) App.Surfaces.Contacts.Add(new(this, _scene, null, null, Wood, Metal, default, Vector3.UnitY, 0, default, false, false));
        App.Surfaces.Update(Frame);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [PhysXFact]
    public void A_script_gives_a_running_body_another_surface()
    {
        var floor = Floor(null);
        Run(0.1f);
        App.GetBody(floor)!.Surface = "Metal";
        Assert.True(App.Physics.Raycast(new Ray(new(0, 2, 0), -Vector3.UnitY), 10, out var hit));
        Assert.Equal("Metal", hit.Surface!.Key);
    }

    [PhysXFact]
    public void Footsteps_follow_the_ground_under_a_character_and_stop_in_the_air()
    {
        Floor("Wood");
        Floor("Metal", x: 10);
        var walker = Add("Walker", new() { Character = new() { Keyboard = false } }, new(0, 0.1f, 0));
        Run(0.3f, Stand);
        var step = App.Surfaces.Footstep(walker, volume: 0.5f)!;
        Assert.Equal((SurfaceEffectKind.Footstep, "wood-step.wav", "Wood", null), (step.Kind, step.Clip, step.Surface!.Key, step.Prefab));
        Assert.InRange(step.Volume, 0.4f, 0.5f);
        Assert.Equal("Steps", step.Source!.Bus);

        walker = Add("Runner", new() { Character = new() { Keyboard = false } }, new(10, 0.1f, 0));
        Run(0.3f, Stand);
        Assert.Equal(("metal-step.wav", "Sparks.prefab.json"), App.Surfaces.Footstep(walker) is { } next ? (next.Clip, next.Prefab!.Name) : default);
        Run(2.2f);
        Assert.Null(_scene.Root.Find("Sparks.prefab.json")); // Its time is over.

        App.GetCharacter(walker)!.Jump();
        Run(0.2f, Stand);
        Assert.Null(App.Surfaces.Footstep(walker));

        void Stand() => App.GetCharacter(walker)!.Move(default, Frame);
    }

    [PhysXFact]
    public void The_footstep_event_of_an_animation_steps_for_the_character_that_carries_the_model()
    {
        Floor("Wood");
        var walker = Add("Walker", new() { Character = new() { Keyboard = false } }, new(0, 0.1f, 0));
        var model = walker.Add(new Node("Model"));
        Run(0.3f, () => App.GetCharacter(walker)!.Move(default, Frame));
        App.Surfaces.OnAnimationEvent(model, new("footstep", "Walk", 0.2f, 1, "Base"));
        App.Surfaces.OnAnimationEvent(model, new("footstep", "Run", 0.2f, 0.3f, "Base")); // The walk shows more.
        App.Surfaces.OnAnimationEvent(model, new("whistle", "Walk", 0.2f, 1, "Base"));
        Assert.Same(walker, Assert.Single(_played).OtherNode);

        _scene.SurfaceEffects = _scene.SurfaceEffects with { FootstepEvent = "whistle" };
        App.Surfaces.OnAnimationEvent(model, new("whistle", "Walk", 0.4f, 1, "Base"));
        Assert.Equal(2, _played.Count);
    }

    [PhysXFact]
    public void A_bullet_marks_a_wall_and_not_a_crate_and_uses_the_response_for_its_own_surface()
    {
        App.Surfaces.Types.Register("Bullet", new());
        _scene.SurfaceEffects = _scene.SurfaceEffects with { Responses = [new() { A = "Bullet", B = "Metal", Sounds = new() { Clips = ["ricochet.wav"] } }] };
        Floor("Wood");
        Crate("Metal", new(3, 0.5f, 0));
        Run(0.2f);
        _played.Clear();
        Assert.True(App.Physics.Raycast(new Ray(new(0, 2, 0), -Vector3.UnitY), 5, out var floor));
        Assert.True(App.Physics.Raycast(new Ray(new(3, 3, 0), -Vector3.UnitY), 5, out var crate));
        Assert.StartsWith("wood-", App.Surfaces.Impact(floor, by: "Bullet")!.Clip);
        Assert.Equal(1, _scene.Decals.Count);
        Assert.Equal("ricochet.wav", App.Surfaces.Impact(crate, by: "Bullet")!.Clip);
        Assert.Equal(1, _scene.Decals.Count);
    }

    [PhysXFact]
    public void Clips_change_from_hit_to_hit_and_a_missing_one_leaves_the_rest_of_the_effect()
    {
        Floor("Wood");
        Assert.True(App.Physics.Raycast(new Ray(new(0, 2, 0), -Vector3.UnitY), 5, out var hit));
        var clips = Enumerable.Range(0, 6).Select(_ => App.Surfaces.Impact(hit)!.Clip).ToArray();
        for (var index = 1; index < clips.Length; index++) Assert.NotEqual(clips[index - 1], clips[index]);

        App.Surfaces.Types.Register("Wood", Wood with { Impacts = new() { Clips = ["missing.wav"] } });
        Assert.True(App.Physics.Raycast(new Ray(new(0, 2, 0), -Vector3.UnitY), 5, out hit));
        Assert.Equal((null, "Splinters.prefab.json"), App.Surfaces.Impact(hit) is { } effect ? (effect.Source, effect.Prefab!.Name) : default);
    }

    [Fact]
    public void In_2D_boxes_sound_and_a_character_steps_on_the_tile_under_it()
    {
        Add("Ledge", new() { RigidBody2D = new() { Motion = BodyMotion.Static, Colliders = [new() { Size = new(6, 1), Surface = "Wood" }] } }, new(-10, -0.5f, 0));
        var box = Add("Box", new() { RigidBody2D = new() { Colliders = [new() { Surface = "Metal" }] } }, new(-10, 3, 0));
        var map = new Node("Map")
        {
            Components = new() { Tilemap = new() { Layers = [new() { Tiles = TileGrid.Empty.WithRectangle(new(0, -1), new(4, -1), 1).WithRectangle(new(5, -1), new(9, -1), 2) }] } },
        };
        map.Runtime.Tilemap!.Tileset = new()
        {
            Tiles = [new() { Id = 1, Collision = TileCollision.Full, Surface = "Wood" }, new() { Id = 2, Collision = TileCollision.Full, Surface = "Metal" }],
        };
        App.Spawn(map);
        var hero = Add("Hero", new() { Character2D = new() { Keyboard = false } }, new(2, 0.02f, 0));
        var script = App.AddBehaviour<Landing>(box);
        Run(1.5f);

        var hit = Assert.Single(_played, effect => effect.Kind == SurfaceEffectKind.Impact);
        Assert.Equal(("Wood", "clang.wav"), (hit.Surface!.Key, hit.Clip));
        Assert.Equal(("Wood", "Metal"), (script.On, script.Own));
        Assert.Equal(0, _scene.Decals.Count);

        Assert.Equal("wood-step.wav", App.Surfaces.Footstep(hero)!.Clip);
        App.GetCharacter2D(hero)!.Position = new(7, 0.02f);
        Run(0.2f);
        Assert.Equal("metal-step.wav", App.Surfaces.Footstep(hero)!.Clip);
    }

    [PhysXFact]
    public void The_ground_takes_the_surface_of_the_layer_that_covers_most_of_it()
    {
        LandscapeLayer[] layers = [new(null, 1, 1) { Surface = "Grass" }, new(null, 1, 1), new(null, 1, 1) { Surface = "Rock" }, new(null, 1, 1) { Surface = "Snow" }];
        Assert.Equal("Rock", LandscapeLayer.SurfaceOf(layers, Weights(0.2f, 0.1f, 0.6f, 0.1f)));
        Assert.Equal("Grass", LandscapeLayer.SurfaceOf(layers, Weights(0.6f, 0.2f, 0.1f, 0.1f)));
        Assert.Null(LandscapeLayer.SurfaceOf(layers, Weights(0.1f, 0.7f, 0.1f, 0.1f)));

        static LayerWeights Weights(params ReadOnlySpan<float> values)
        {
            var weights = new LayerWeights();
            values.CopyTo(weights);
            return weights;
        }

        var ground = App.Physics.CreateHeightfield(new Heightfield(new float[17 * 17], 17, 1, new(-8, -8)));
        ground.SurfaceAt = point => point.X < 0 ? "Wood" : "Metal";
        Assert.True(App.Physics.Raycast(new Ray(new(-1, 2, 0), -Vector3.UnitY), 5, out var left));
        Assert.True(App.Physics.Raycast(new Ray(new(1, 2, 0), -Vector3.UnitY), 5, out var right));
        Assert.Equal(("Wood", "Metal"), (left.Surface!.Key, right.Surface!.Key));
    }

    [Fact]
    public void A_scene_from_before_loads_and_saves_unchanged_and_the_new_settings_round_trip()
    {
        var scene = new Scene();
        scene.Root.Add(new Node("Crate")
        {
            Components = new()
            {
                Body = new(), RigidBody2D = new(), Tilemap = new() { Layers = [new()] },
            },
        });
        scene.Landscape = new() { Layers = [new(null, 1, 1)] };
        var before = SceneSerializer.Save(scene);
        Assert.DoesNotContain("surfaceEffects", before);
        Assert.DoesNotContain("\"surface\"", before);
        var read = SceneSerializer.Load(before, _ => null, _ => null);
        Assert.Equal(new SurfaceEffectSettings().MinImpactSpeed, read.SurfaceEffects.MinImpactSpeed);
        Assert.Equal(before, SceneSerializer.Save(read));

        read.SurfaceEffects = new() { MaxVoices = 4, Responses = [new() { A = "Wood", MinSpeed = 2, Prefab = "Dust.prefab.json", Decal = new() { AlbedoTexture = "a.png" } }] };
        read.Root.Children[0].Components = read.Root.Children[0].Components! with { Body = new() { Surface = "Wood" } };
        var after = SceneSerializer.Save(read);
        var again = SceneSerializer.Load(after, _ => null, _ => null);
        Assert.Equal((4, "Dust.prefab.json", "a.png", "Wood"), (again.SurfaceEffects.MaxVoices, again.SurfaceEffects.Responses[0].Prefab,
            again.SurfaceEffects.Responses[0].Decal!.AlbedoTexture, again.Root.Children[0].Components!.Body!.Surface));
        Assert.Equal(after, SceneSerializer.Save(again));
        again.Clear();
        Assert.Equal(16, again.SurfaceEffects.MaxVoices);
        Assert.Throws<ArgumentException>(() => again.SurfaceEffects = new() { FullImpactSpeed = 0 });
    }

    [Fact]
    public void In_the_browser_queries_and_footsteps_read_the_same_types()
    {
        var scene = new Scene();
        var floor = scene.Root.Add(new Node("Floor") { Components = new() { Body = new() { BoxSize = new(4, 1, 4), Offset = new(0, -0.5f, 0), Surface = "Wood" } } });
        var walker = scene.Root.Add(new Node("Walker") { Components = new() { Body = new() { Motion = BodyMotion.Kinematic, Surface = "Metal" } } });
        var physics = new WebPhysics(() => [scene]);
        physics.Surfaces.Register("Wood", Wood);
        physics.Surfaces.Register("Metal", Metal);

        Assert.Equal("Wood", physics.Raycast(new Ray(new(1.5f, 2, 0), -Vector3.UnitY))!.Value.Surface!.Key);
        var under = physics.ProbeSurface(new(0, 0.3f, 0), 1, walker)!.Value;
        Assert.Equal(("Wood", floor, false), (under.Surface!.Key, under.Node, under.Moves));
    }

    [Fact]
    public void In_the_browser_a_surface_asked_for_before_the_assets_are_there_is_found_later()
    {
        var types = new SurfaceTypes();
        Assert.Null(types.Get("Wood.surfacetype"));
        types.Resolve = _ => Wood;
        Assert.Equal("Flammable", types.Get("Wood.surfacetype")!.Tag);
    }

    [Fact]
    public void In_the_browser_a_character_knows_the_surface_of_the_floor_and_of_the_wall()
    {
        var scene = new Scene();
        var floor = scene.Root.Add(new Node("Floor") { Components = new() { Body = new() { BoxSize = new(10, 1, 10), Offset = new(0, -0.5f, 0), Surface = "Wood" } } });
        var wall = scene.Root.Add(new Node("Wall") { Components = new() { Body = new() { BoxSize = new(1, 4, 10), Offset = new(1.2f, 2, 0), Surface = "Metal" } } });
        var walker = scene.Root.Add(new Node("Walker") { Components = new() { Character = new() } });
        var physics = new WebPhysics(() => [scene]);
        physics.Surfaces.Register("Wood", Wood);
        physics.Surfaces.Register("Metal", Metal);
        var character = new WebCharacter(walker, physics);
        for (var frame = 0; frame < 30; frame++) character.Move(new(3, 0, 0), Frame);
        var hits = character.ReportHits();
        Assert.Equal(("Wood", "Metal"), (hits[floor].Surface!.Key, hits[wall].Surface!.Key));
    }
}
