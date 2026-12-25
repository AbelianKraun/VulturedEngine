using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;
using Vultured.Physics;
using Vultured.Player;
using Vultured.Ui;

namespace Vultured.Tests;

/// <summary>Changing a running game from the editor and keeping the changes: the real scene runtime without a window or a GPU.</summary>
[Collection("Physics")]
public sealed class PlayTuningTests : IDisposable
{
    private const string Crate = "Crate.prefab.json";

    /// <summary>Moves its node, hurts itself and dims the light every frame, as games do.</summary>
    private sealed class Patrol : Behaviour
    {
        public float Speed = 2;
        public int Health = 10;
        public string Mood = "calm";
        public int Fixed;

        public override void Update(Time time)
        {
            Node.Transform.Position += new Vector3(0, 0, Speed * time.Delta);
            Health--;
            if (Node.Components?.PointLight is { } lamp) Node.Components = Node.Components with { PointLight = lamp with { Range = lamp.Range + 1 } };
            Scene.Rendering.BloomStrength += 0.01f;
        }

        public override void FixedUpdate(Time time) => Fixed++;
    }

    private readonly string _directory = Directory.CreateTempSubdirectory("vultured-tuning-").FullName;
    private readonly Workspace _project;
    private readonly ScriptAssembly _scripts = new([typeof(Patrol)]);

    public PlayTuningTests()
    {
        _project = new Workspace(_directory);
        _project.Initialize("Tuning", demo: false);
        var crate = new Node("Parent").Add(new Node("Crate"));
        crate.Add(new Node("Lamp") { Components = new() { PointLight = new() { Intensity = 5 } } });
        _project.Prefabs.Create(Crate, crate);
        _project.Edit("Main", null, scene =>
        {
            var guard = scene.Root.Add(new Node("Guard") { Components = new() { PointLight = new() { Intensity = 3, Range = 8 } } });
            guard.Behaviours.Add(typeof(Patrol).FullName!);
            guard.SetBehaviourField<Patrol>(nameof(Patrol.Speed), 4f);
            return 0;
        });
    }

    public void Dispose()
    {
        _scripts.Unload();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>One Play of the saved Main scene.</summary>
    private sealed class Play : IDisposable
    {
        private readonly PlayTuningTests _test;
        private readonly LiveEditing _live;

        public Play(PlayTuningTests test, float? fixedStep = null)
        {
            _test = test;
            Clock = new(fixedStep);
            Scene = test._project.Load("Main").Scene;
            Runtime = new SceneRuntime(null!, Scene, null,
                new() { ReadPrefab = key => test._project.Prefabs.ReadSpawnable(key), ReadModel = _ => RagdollHumanoid.Create(Vector4.One), Saves = new(new SaveGames(new FileSaveStorage(Path.Combine(test._directory, "saves")))) },
                isolatedWidgets: true, sharedScripts: test._scripts);
            Changes = new(name => test._project.Load(name).Scene, key => ProjectAssets.DescribeMaterial(new ProjectAssets(test._project.Assets).ReadMaterial(key)));
            _live = new(Changes, test._scripts.DescribeFields());
        }

        public Scene Scene { get; }
        public SceneRuntime Runtime { get; }
        public PlayClock Clock { get; }
        public PlayChanges Changes { get; }
        public Node Guard => Scene.Root.Children.First(node => node.Name == "Guard");
        public Patrol Script => Runtime.App.GetBehaviour<Patrol>(Guard)!;

        public void Frame(int count = 1)
        {
            for (var frame = 0; frame < count; frame++)
            {
                if (!Clock.Advance(1f / 60)) continue;
                Runtime.Update(Clock.Time);
                Clock.CompleteFrame();
            }
        }

        public void Edit(Node node, Action edit) => _live.Change("Main", Runtime, null, [node], edit);
        public void EditSettings(Action edit) => _live.ChangeSettings("Main", Scene, null, edit);
        public IDisposable ShowFields(Node node) => _live.ShowFields(Runtime, [node]);

        public void SetField(string field, JsonNode? value) => Edit(Guard, () => ScriptFieldEditing.Set(Scene, Guard, typeof(Patrol).FullName!,
            Array.Find(_test._scripts.DescribeFields()[typeof(Patrol).FullName!], each => each.Name == field)!, value, new ProjectAssets(_test._project.Assets)));

        public void SetIntensity(float intensity) => Edit(Guard, () => Guard.Components = Guard.Components! with { PointLight = Guard.Components!.PointLight! with { Intensity = intensity } });

        /// <summary>Stops Play and saves the edited scene with the changes that <paramref name="keep"/> picks.</summary>
        public void Stop(Func<PlayChange, bool> keep)
        {
            var kept = Changes.List().Where(keep).ToArray();
            Runtime.Dispose();
            var file = _test._project.Load("Main");
            var scene = Workspace.Decode(PlayChanges.Apply(SceneSerializer.Save(file.Scene), kept, _test._project.Prefabs.Relink));
            _test._project.Save("Main", scene, file.Revision);
        }

        public void Dispose() => Runtime.Dispose();
    }

    private Scene Saved => _project.Load("Main").Scene;
    private Node SavedGuard => Saved.Root.Children.First(node => node.Name == "Guard");
    private static string[] Paths(PlayChanges changes) => [.. changes.List().Select(change => change.Path)];

    [Fact]
    public void The_list_of_changes_is_built_again_only_after_a_change()
    {
        using var play = new Play(this);
        play.Changes.Record("Main", play.Guard, [("components/audioSource", new JsonObject { ["volume"] = 1 })]);
        var first = play.Changes.List();
        Assert.Same(first, play.Changes.List());

        // The value goes into the component that was added, which stays one change.
        play.Changes.Record("Main", play.Guard, [("components/audioSource/volume", 2)]);
        Assert.Equal(2, Assert.Single(play.Changes.List()).Value!["volume"]!.GetValue<int>());

        play.SetIntensity(9);
        Assert.Equal(2, play.Changes.List().Count);
        play.EditSettings(() => play.Scene.Rendering.Exposure = 0.4f);
        Assert.Equal(3, play.Changes.List().Count);
    }

    [Fact]
    public void A_live_change_reaches_the_scene_file_only_when_it_is_kept()
    {
        var before = _project.GetRevision("Main");
        using (var play = new Play(this))
        {
            play.Frame(3);
            play.SetIntensity(9);
            Assert.Equal(9, play.Guard.Components!.PointLight!.Intensity);
            play.Frame(3);
            Assert.Equal(before, _project.GetRevision("Main"));
            play.Stop(_ => false);
        }
        Assert.Equal(3, SavedGuard.Components!.PointLight!.Intensity);

        using (var play = new Play(this))
        {
            play.SetIntensity(9);
            play.Frame(3);
            play.Stop(_ => true);
        }
        Assert.Equal(9, SavedGuard.Components!.PointLight!.Intensity);
        // The range grew every frame, but the game did that.
        Assert.Equal(8, SavedGuard.Components!.PointLight!.Range);
    }

    [Fact]
    public void What_the_game_changes_by_itself_is_not_offered()
    {
        using var play = new Play(this);
        play.Frame(10);
        play.Runtime.App.Destroy(play.Runtime.App.Prefabs.Spawn(Crate, Vector3.One));
        play.Runtime.App.Prefabs.Spawn(Crate, Vector3.One);
        Assert.Empty(play.Changes.List());

        play.SetIntensity(9);
        play.EditSettings(() => play.Scene.Rendering.Exposure = 0.5f);
        play.Frame(10);

        Assert.Equal(["components/pointLight/intensity", "rendering/exposure"], Paths(play.Changes));
        var intensity = play.Changes.List()[0];
        Assert.Equal((3f, 9f), (intensity.Authored!.GetValue<float>(), intensity.Value!.GetValue<float>()));
        Assert.Equal("Point light, intensity", intensity.Label);
    }

    [Fact]
    public void Dragging_one_axis_keeps_only_that_axis_and_going_back_offers_nothing()
    {
        using var play = new Play(this);
        play.Frame(30);
        Assert.NotEqual(0, play.Guard.Transform.Position.Z);
        play.Edit(play.Guard, () => play.Guard.Transform.Position = play.Guard.Transform.Position with { X = 7 });
        Assert.Equal(["position/x"], Paths(play.Changes));
        Assert.Equal("Position X", play.Changes.List()[0].Label);

        play.SetIntensity(9);
        play.SetIntensity(3);
        Assert.Equal(["position/x"], Paths(play.Changes));

        play.Stop(_ => true);
        Assert.Equal(new Vector3(7, 0, 0), SavedGuard.Transform.Position);
    }

    [Fact]
    public void Dragging_a_pivot_in_Play_keeps_the_outlines_that_moved_with_it()
    {
        var live = new Scene();
        var node = live.CreateSprite("Hero", Vector3.Zero, new());
        node.Components = node.Components! with
        {
            RigidBody2D = new() { Colliders = [new() { Offset = new(0.1f, 0) }] },
            Light2D = new() { Type = Light2DType.Freeform }, ShadowCaster2D = new() { Shape = ShadowCaster2DShape.Polygon },
        };
        var (authored, before) = (SceneSerializer.Save(live), LiveEditing.Save(node));
        new SpriteGesture(node, (new(-0.5f), Vector2.One)).SetPivot(Vector2.Zero);
        var after = LiveEditing.Save(node);

        Assert.Equal(["components/light2D/points", "components/rigidBody2D/colliders", "components/shadowCaster2D/points", "components/sprite/pivot"],
            Recorded(pivot: true).Where(path => path.StartsWith("components")).Order());
        // Any other drag leaves them alone: the game may have changed them.
        Assert.Equal(["components/sprite/pivot"], Recorded(pivot: false).Where(path => path.StartsWith("components")));

        string[] Recorded(bool pivot)
        {
            var changes = new PlayChanges(_ => Workspace.Decode(authored), _ => []);
            new LiveEditing(changes, new Dictionary<string, ScriptField[]>()).RecordDrag("Main", node, before, after, pivot);
            return Paths(changes);
        }
    }

    [Fact]
    public void Script_fields_show_and_change_the_running_values()
    {
        using var play = new Play(this);
        play.Frame(4);
        var type = typeof(Patrol).FullName!;
        using (play.ShowFields(play.Guard))
        {
            Assert.Equal(6, play.Guard.GetBehaviourField<Patrol>(nameof(Patrol.Health)));
            // One that still has the script's default stores nothing.
            Assert.Null(play.Guard.StoredBehaviourField(type, nameof(Patrol.Mood)));
        }
        Assert.Null(play.Guard.GetBehaviourField<Patrol>(nameof(Patrol.Health)));

        play.SetField(nameof(Patrol.Speed), 20);
        play.SetField(nameof(Patrol.Mood), "angry");
        Assert.Equal((20f, "angry", 6), (play.Script.Speed, play.Script.Mood, play.Script.Health));
        var from = play.Guard.Transform.Position.Z;
        play.Frame(3);
        Assert.Equal(1, play.Guard.Transform.Position.Z - from, 0.001);
        Assert.Equal([$"behaviourFields/{type}/Speed", $"behaviourFields/{type}/Mood"], Paths(play.Changes));

        // Back to the script's own value, which the scene does not have.
        play.SetField(nameof(Patrol.Speed), null);
        Assert.Equal(2, play.Script.Speed);
        play.Stop(_ => true);
        Assert.Null(SavedGuard.GetBehaviourField<Patrol>(nameof(Patrol.Speed)));
        Assert.Equal("angry", SavedGuard.GetBehaviourField<Patrol>(nameof(Patrol.Mood)));
        Assert.Null(SavedGuard.GetBehaviourField<Patrol>(nameof(Patrol.Health)));
    }

    [Fact]
    public void A_pinned_value_is_marked_and_the_others_are_not()
    {
        using var play = new Play(this);
        var guard = play.Guard.Id;
        play.Changes.Pin("Main", guard, "components/pointLight/intensity", on: true);
        Assert.Empty(play.Changes.List());
        play.SetIntensity(9);
        play.Edit(play.Guard, () => play.Guard.Transform.Scale = new(2));
        play.Stop(play.Changes.Pinned);
        Assert.Equal((9f, Vector3.One), (SavedGuard.Components!.PointLight!.Intensity, SavedGuard.Transform.Scale));

        play.Changes.Pin("Main", guard, "components/pointLight", on: false);
        Assert.False(play.Changes.Pinned("Main", guard, "components/pointLight/intensity"));
    }

    [Fact]
    public void A_component_added_in_Play_runs_at_once_and_is_kept_whole()
    {
        using var play = new Play(this);
        play.Edit(play.Guard, () => play.Guard.Components = play.Guard.Components! with { Particles = new() { Rate = 20 } });
        play.Frame(20);
        Assert.NotEmpty(play.Scene.Emitters);
        play.Edit(play.Guard, () => play.Guard.Components = play.Guard.Components! with { Particles = play.Guard.Components.Particles! with { Rate = 50 } });
        Assert.Equal(["components/particles"], Paths(play.Changes));
        Assert.Equal(50, play.Scene.Emitters[0].Rate);
        play.Stop(_ => true);
        Assert.Equal(50, SavedGuard.Components!.Particles!.Rate);
    }

    [PhysXFact]
    public void Paths_rigs_graphs_animators_ragdolls_and_ground_layers_are_tuned_like_everything_else()
    {
        _project.Edit("Main", null, scene =>
        {
            var guard = scene.Root.Children.First(node => node.Name == "Guard");
            guard.Components = guard.Components! with { Path = new(), SpriteRig = new(), StateMachine = new(), BehaviourTree = new(), CharacterRagdoll = new(), Animator = new() { Asset = "Man.glb" } };
            scene.Landscape = new() { Height = 0, EditLayers = [new() { Name = "Hill" }] };
            return 0;
        });
        using var play = new Play(this);
        play.Frame(3);
        // The game turns a graph off by itself.
        play.Guard.Components = play.Guard.Components! with { BehaviourTree = play.Guard.Components.BehaviourTree! with { AutoStart = false } };
        play.Edit(play.Guard, () => play.Guard.Components = play.Guard.Components! with
        {
            Path = play.Guard.Components!.Path! with { Width = 4 }, SpriteRig = play.Guard.Components.SpriteRig! with { OrderInLayer = 3 },
            StateMachine = play.Guard.Components.StateMachine! with { AutoStart = false }, CharacterRagdoll = play.Guard.Components.CharacterRagdoll! with { GetUpAfter = 2 },
            Animator = play.Guard.Components.Animator! with { Clip = "Man.glb#Walk" },
        });
        play.EditSettings(() => play.Scene.Landscape = play.Scene.Landscape! with { EditLayers = [play.Scene.Landscape.EditLayers![0] with { Enabled = false }] });
        play.Frame(3);
        Assert.DoesNotContain(Paths(play.Changes), path => path.Contains("behaviourTree"));

        play.Stop(_ => true);

        var kept = SavedGuard.Components!;
        Assert.Equal((4f, (short)3, false, 2f, "Man.glb#Walk"), (kept.Path!.Width, kept.SpriteRig!.OrderInLayer, kept.StateMachine!.AutoStart, kept.CharacterRagdoll!.GetUpAfter, kept.Animator!.Clip));
        Assert.True(kept.BehaviourTree!.AutoStart);
        Assert.False(Saved.Landscape!.EditLayers![0].Enabled);
    }

    [Fact]
    public void A_spawned_object_is_kept_as_a_new_prefab_instance_or_dropped()
    {
        using var play = new Play(this);
        var crate = play.Runtime.App.Prefabs.Spawn(Crate, new(1, 2, 3));
        var lamp = crate.Children[0];
        play.Edit(lamp, () => lamp.Components = lamp.Components! with { PointLight = lamp.Components!.PointLight! with { Intensity = 40 } });
        var change = Assert.Single(play.Changes.List());
        Assert.Equal((crate.Id, "New object", "Crate"), (change.Node, change.Label, change.Name));
        Assert.True(play.Changes.Changed("Main", lamp.Id, "components/pointLight/intensity"));
        // It was destroyed since, and can still be kept.
        play.Runtime.App.Destroy(crate);
        play.Stop(_ => true);

        var kept = Saved.Root.Children.First(node => node.Name == "Crate");
        Assert.Equal((new Vector3(1, 2, 3), 40f), (kept.Transform.Position, kept.Children[0].Components!.PointLight!.Intensity));
        Assert.Equal(Crate, kept.Prefab!.Asset);
        Assert.Contains(PrefabAssets.Overrides(kept), item => item.Path == "components/pointLight/intensity");
        Assert.DoesNotContain("prefabSource", File.ReadAllText(_project.ScenePath("Main")));
    }

    [Fact]
    public void A_change_on_a_prefab_instance_is_kept_as_an_override()
    {
        _project.Edit("Main", null, scene => { _project.Prefabs.Instantiate(scene, Crate); return 0; });
        using var play = new Play(this);
        var lamp = play.Scene.Root.Children.First(node => node.Name == "Crate").Children[0];
        play.Edit(lamp, () => lamp.Components = lamp.Components! with { PointLight = lamp.Components!.PointLight! with { Intensity = 40 } });
        play.Stop(_ => true);

        var instance = Saved.Root.Children.First(node => node.Name == "Crate");
        var item = Assert.Single(PrefabAssets.Overrides(instance), item => !item.Placement);
        Assert.Equal(("components/pointLight/intensity", 40f), (item.Path, item.Value!.GetValue<float>()));
        Assert.Equal(5, _project.Prefabs.ReadSpawnable(Crate).Children[0].Components!.PointLight!.Intensity);
    }

    [Fact]
    public void Spawned_objects_that_hold_a_node_of_the_scene_or_each_other_are_kept_without_doubles()
    {
        using var play = new Play(this);
        var crate = play.Runtime.App.Prefabs.Spawn(Crate, new(1, 2, 3));
        var other = play.Runtime.App.Spawn(new Node("Other"));
        play.Edit(other, () => other.Transform.Position = new(4, 0, 0));
        // The game picks the guard and the other object up.
        crate.Add(play.Guard);
        crate.Add(other);
        play.Edit(crate, () => crate.Transform.Position = new(5, 0, 0));
        play.Stop(_ => true);

        var saved = Scene.AuthoredNodes(Saved.Root).ToArray();
        Assert.Equal(saved.Length, saved.Select(node => node.Id).Distinct().Count());
        Assert.Single(saved, node => node.Name == "Guard");
        Assert.Equal(4, Assert.Single(saved, node => node.Name == "Other").Transform.Position.X);
        Assert.Equal(5, Assert.Single(saved, node => node.Name == "Crate").Transform.Position.X);
    }

    [Fact]
    public void A_value_of_a_spawned_object_that_was_pinned_first_keeps_the_object()
    {
        using var play = new Play(this);
        var crate = play.Runtime.App.Prefabs.Spawn(Crate, new(1, 2, 3));
        var lamp = crate.Children[0];
        play.Changes.Pin("Main", lamp.Id, "components/pointLight/intensity", true);
        play.Edit(lamp, () => lamp.Components = lamp.Components! with { PointLight = lamp.Components!.PointLight! with { Intensity = 40 } });
        Assert.True(play.Changes.Pinned(Assert.Single(play.Changes.List())));
        Assert.True(play.Changes.Pinned("Main", lamp.Id, "components/pointLight/intensity"));
        play.Changes.Pin("Main", lamp.Id, "components/pointLight/intensity", false);
        Assert.False(play.Changes.Pinned(Assert.Single(play.Changes.List())));
    }

    [Fact]
    public void Settings_that_fail_to_change_stay_as_they_were()
    {
        using var play = new Play(this);
        var wind = play.Scene.Wind;
        var strength = play.Scene.Rendering.Exposure;
        Assert.Throws<ArgumentException>(() => play.EditSettings(() =>
        {
            play.Scene.Rendering.Exposure = strength + 1;
            play.Scene.MirrorBudget = 1;
            play.Scene.Wind.Settings = play.Scene.Wind.Settings with { Gustiness = 0.33f };
            throw new ArgumentException("no");
        }));
        Assert.Equal((strength, 3), (play.Scene.Rendering.Exposure, play.Scene.MirrorBudget));
        Assert.Same(wind, play.Scene.Wind);
        Assert.NotEqual(0.33f, wind.Settings.Gustiness);
        Assert.Empty(play.Changes.List());
    }

    [Fact]
    public void An_edit_that_fails_leaves_the_running_node_as_it_was()
    {
        using var play = new Play(this);
        var guard = play.Guard;
        Assert.Throws<ArgumentException>(() => play.Edit(guard, () =>
        {
            guard.Name = "Ghost";
            guard.Transform.Position = Vector3.One;
            throw new ArgumentException("no");
        }));
        Assert.Throws<InvalidOperationException>(() => play.Edit(play.Guard, () => play.Guard.Behaviours.Clear()));
        Assert.Equal((Vector3.Zero, 1), (play.Guard.Transform.Position, play.Guard.Behaviours.Count));
        Assert.Empty(play.Changes.List());
        play.Frame();
        Assert.Equal(9, play.Script.Health);
    }

    [Fact]
    public void Keeping_changes_is_one_step_of_the_history()
    {
        using var play = new Play(this);
        play.SetIntensity(9);
        play.EditSettings(() => play.Scene.Rendering.Exposure = 0.5f);
        var edited = _project.Load("Main").Scene;
        var history = new EditHistory(edited);
        var before = SceneEditState.Capture(edited);
        edited = Workspace.Decode(PlayChanges.Apply(SceneSerializer.Save(edited), play.Changes.List().ToArray(), _project.Prefabs.Relink));
        history.Record("Keep", before, SceneEditState.Capture(edited));

        Assert.Equal((1, 0.5f), (history.Position, edited.Rendering.Exposure));
        history.Jump(0, edited, json => edited = Workspace.Decode(json));
        Assert.Equal(3, edited.Root.Children.First(node => node.Name == "Guard").Components!.PointLight!.Intensity);
        Assert.False(history.IsDirty);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0f)]
    [InlineData(0.25f)]
    public void One_fixed_step_runs_FixedUpdate_once_whatever_the_time_scale(float scale)
    {
        using var play = new Play(this);
        play.Frame(3);
        play.Clock.Time.Scale = scale;
        play.Clock.TogglePause();
        play.Frame(5);
        var from = play.Script.Fixed;
        for (var step = 1; step <= 5; step++)
        {
            play.Clock.Step(play.Runtime.ToFixedStep);
            play.Frame(3);
            Assert.Equal(from + step, play.Script.Fixed);
        }
        Assert.Equal(scale, play.Clock.Time.Scale);
        // A step of a frame follows the time scale.
        var total = play.Clock.Time.Total;
        play.Clock.Step();
        play.Frame();
        Assert.Equal(PlayClock.StepSeconds * scale, play.Clock.Time.Total - total, 1e-6);
    }

    [Fact]
    public void Editing_components_changes_what_runs()
    {
        if (!PhysicsWorld.IsNativeAvailable) return;
        _project.Edit("Main", null, scene =>
        {
            scene.Root.Add(new Node("Box") { Components = new() { Body = new() { Motion = BodyMotion.Dynamic, BoxSize = Vector3.One, Mass = 1 } } }).Transform.Position = new(0, 50, 0);
            scene.Root.Add(new Node("Label") { Components = new() { Widget = new() { Kind = WidgetKind.Label, Text = "One" } } });
            return 0;
        });
        using var play = new Play(this);
        var box = play.Scene.Root.Children.First(node => node.Name == "Box");
        play.Frame(30);
        var speed = play.Runtime.App.GetBody(box)!.LinearVelocity.Y;
        Assert.True(speed < -1);

        // The mass changes on the falling body, and another shape makes a new one that falls as fast.
        play.Edit(box, () => box.Components = box.Components! with { Body = box.Components.Body! with { Mass = 7 } });
        Assert.Equal(7, play.Runtime.App.GetBody(box)!.Mass, 0.001);
        play.Edit(box, () => box.Components = box.Components! with { Body = box.Components.Body! with { BoxSize = new(3) } });
        Assert.Equal(speed, play.Runtime.App.GetBody(box)!.LinearVelocity.Y, 0.2);

        play.Edit(box, () => box.Transform.Position = new(0, 80, 0));
        Assert.Equal(80, play.Runtime.App.GetBody(box)!.Position.Y, 0.001);
        play.Frame();
        Assert.InRange(box.Transform.Position.Y, 79, 80);

        play.Edit(box, () => box.Components = box.Components! with { Body = null });
        Assert.Null(play.Runtime.App.GetBody(box));

        var label = play.Scene.Root.Children.First(node => node.Name == "Label");
        var widget = play.Runtime.App.GetWidget<Label>(label)!;
        play.Edit(label, () => label.Components = label.Components! with { Widget = label.Components.Widget! with { Text = "Two" } });
        Assert.Same(widget, play.Runtime.App.GetWidget<Label>(label));
        Assert.Equal("Two", widget.Text);
    }

    [Fact]
    public void A_command_edits_the_running_scene_and_leaves_the_file()
    {
        var tools = new EditorTools(_project);
        var revision = _project.GetRevision("Main");
        using var play = new Play(this);
        play.Frame();
        Run("component_set", $$$"""{"nodeId":"{{{play.Guard.Id}}}","component":"pointLight","settings":{"intensity":21}}""");
        Run("script_field_set", $$$"""{"nodeId":"{{{play.Guard.Id}}}","type":"{{{typeof(Patrol).FullName}}}","fields":{"Mood":"angry"}}""");

        Assert.Equal(21, play.Guard.Components!.PointLight!.Intensity);
        Assert.Equal("angry", play.Script.Mood);
        Assert.Equal(revision, _project.GetRevision("Main"));
        Assert.Equal([$"behaviourFields/{typeof(Patrol).FullName}/Mood", "components/pointLight/intensity"], Paths(play.Changes).Order(StringComparer.Ordinal));

        var refused = Assert.Throws<ArgumentException>(() => Run("node_remove", $$$"""{"nodeId":"{{{play.Guard.Id}}}"}"""));
        Assert.Contains("running game", refused.Message);
        Assert.Throws<ArgumentException>(() => Run("component_set", $$$"""{"nodeId":"{{{play.Guard.Id}}}"}"""));

        void Run(string command, string json)
        {
            var arguments = JsonDocument.Parse(json).RootElement;
            Assert.Equal([play.Guard.Id], EditorTools.LiveTargets(arguments));
            play.Edit(play.Guard, () => tools.EditLive(command, play.Scene, arguments, _scripts.DescribeFields()));
        }
    }

    [Fact]
    public void A_material_command_takes_known_settings_only()
    {
        var current = ProjectAssets.DescribeMaterial(new());
        var patched = EditorTools.PatchMaterial(current, JsonDocument.Parse("""{"settings":{"roughness":0.25}}""").RootElement);

        Assert.Equal(0.25f, ProjectAssets.ParseMaterial(patched).Roughness);
        Assert.Equal(["roughness"], PlayChanges.MaterialDifferences(current, patched).Select(each => each.Path));
        Assert.Throws<ArgumentException>(() => EditorTools.PatchMaterial(current, JsonDocument.Parse("""{"settings":{"shine":1}}""").RootElement));
    }

    [Fact]
    public async Task The_command_line_reaches_the_editor_that_has_the_project_open()
    {
        var arguments = JsonDocument.Parse("""{"nodeId":"x"}""").RootElement;
        var alone = await Assert.ThrowsAsync<InvalidOperationException>(() => PlayLink.Send(_directory, "play_status", arguments, default));
        Assert.Contains("No editor has this project open", alone.Message);

        using var link = new PlayLink(_directory);
        Assert.ThrowsAny<Exception>(() => new PlayLink(_directory).Dispose());

        var (first, second) = (PlayLink.Send(_directory + Path.DirectorySeparatorChar, "play_status", arguments, default), PlayLink.Send(_directory, "play_set", arguments, default));
        for (var answered = 0; answered < 2;)
        {
            if (!link.TryTake(out var call))
            {
                await Task.Delay(5);
                continue;
            }
            Assert.Equal("x", call.Arguments.GetProperty("nodeId").GetString());
            if (call.Command == "play_status") call.Answer(new { playing = true });
            else call.Fail("The game is not running.");
            answered++;
        }
        Assert.True((await first).GetProperty("playing").GetBoolean());
        Assert.Equal("The game is not running.", (await Assert.ThrowsAsync<InvalidOperationException>(() => second)).Message);
    }
}
