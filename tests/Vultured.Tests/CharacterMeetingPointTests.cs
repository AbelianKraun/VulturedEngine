using System.Numerics;
using Vultured.Editor;
using Vultured.Logic;
using Vultured.Physics;
using Vultured.Player;
using Vultured.Splines;
using Vultured.Testing;
using Assert = Xunit.Assert;

namespace Vultured.Tests;

/// <summary>Shared clips, graphs, ragdolls, roads and sprite rigs where one meets another, a session, a frame capture or an export.</summary>
[Collection("Physics")]
public sealed class CharacterMeetingPointTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured-character-points-");
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public CharacterMeetingPointTests()
    {
        _project = new ProjectTemplates(Path.Combine(AppContext.BaseDirectory, "Templates"), Path.Combine(_root.FullName, "user")).Create("empty", Path.Combine(_root.FullName, "game"), "Game");
        _assets = new(_project.Assets);
        Save("Man.glb", RagdollHumanoid.Create(Vector4.One));
        Save("Tall.glb", HumanoidFigure.Lanky.Create());
        _assets.WriteAnimatorController("Moves.animator", new()
        {
            Parameters = [new() { Name = "speed" }],
            Base = new()
            {
                States = [new() { Name = "Stand", Clip = "Man.glb#Idle" }, new() { Name = "Go", Clip = "Man.glb#Walk" }],
                Transitions = [new() { From = "Stand", To = "Go", Conditions = [new() { Parameter = "speed", Is = AnimatorComparison.Greater, Value = 0.5f }] }],
            },
        }, overwrite: false);
        File.WriteAllText(Path.Combine(_project.Assets, "Halt.dialogue"), "speaker guard \"Guard\"\n:: start\nguard: Halt!\n");
        _assets.WriteGraph("Guard.behaviourtree", new BehaviourTreeGraph
        {
            Root = 1, Blackboard = [new("goal", BlackboardType.Vector)],
            Nodes =
            [
                new(1, TreeNodeKind.Sequence) { Children = [2, 3, 4] },
                new(2, TreeNodeKind.Task) { Task = GraphPart.Of<SetAnimatorParameter>(set => set.Parameter = "speed") },
                new(3, TreeNodeKind.Task) { Task = GraphPart.Of<StartDialogue>(talk => (talk.Dialogue, talk.WaitForEnd) = ("Halt.dialogue", false)) },
                new(4, TreeNodeKind.Task) { Task = GraphPart.Of<MoveTo>(move => (move.Point, move.Speed) = (new(0, 0, 12), 1.5f)) },
            ],
        }, overwrite: false);
        var rgba = new byte[64 * 16 * 4];
        rgba.AsSpan().Fill(255);
        PngEncoder.Save(Path.Combine(_project.Assets, "arm.png"), 64, 16, rgba);
        _assets.SetImportSettings("arm.png", _assets.ImportSettings("arm.png") with { Sprites = new() { Regions = [new("arm", 0, 0, 44, 16), new("hand", 46, 0, 16, 16)] } });
        _assets.WriteSpriteRig("Arm.rig2d", new()
        {
            PixelsPerUnit = 10, Texture = "arm.png",
            Bones = [new() { Name = "Upper", Length = 2 }, new() { Name = "Lower", Parent = "Upper", Position = new(2, 0), Length = 2 }],
            Parts = [new() { Name = "Arm", Bone = "Upper", Sprite = "arm", Sprites = [new() { Region = "arm", Position = new(2, 0) }] }, new() { Name = "Fist", Bone = "Lower", Sprite = "hand", Sprites = [new() { Region = "hand" }] }],
            Clips = [new() { Name = "Wave", Bones = [new() { Bone = "Lower", Rotation = [new(0, -90), new(1, 0)] }] }],
        }, overwrite: false);
        Directory.CreateDirectory(Path.Combine(_project.Assets, "Scripts"));
        foreach (var file in Directory.GetFiles(Path.Combine(_project.PathOnDisk, ScriptSources.TestRoot))) File.Delete(file);
    }

    public void Dispose() => _root.Delete(recursive: true);

    private void Save(string name, ImportedModel model) => File.WriteAllBytes(Path.Combine(_project.Assets, name), GltfWriter.Write(model, new() { Container = GltfContainer.Glb }).Main);

    private void Author(Action<Scene> edit) => _project.Edit("Main", null, scene => { edit(scene); return true; });

    /// <summary>A guard whose tree walks it with the clips of another person, on ground with a road.</summary>
    private void Guard(Scene scene)
    {
        scene.Landscape = new() { Height = 0, Collision = true };
        var guard = _assets.Instantiate(scene, "Tall.glb");
        guard.Name = "Guard";
        guard.Transform.Position = Vector3.Zero;
        guard.Components = (guard.Components ?? new()) with
        {
            Animator = new() { Asset = "Tall.glb", Controller = "Moves.animator" }, BehaviourTree = new() { Graph = "Guard.behaviourtree" },
            CharacterRagdoll = new() { GetUpAfter = 0.2f, GetUpTime = 0.3f, FaceUpClip = "Man.glb#Walk", FaceDownClip = "Man.glb#Walk" },
        };
    }

    private async Task Run(string script, string checks)
    {
        File.WriteAllText(Path.Combine(_project.Assets, "Scripts", "Actor.cs"), """
            using System;
            using System.Numerics;
            using Vultured;
            using Vultured.Physics;
            using Vultured.Splines;
            namespace Game;

            """ + script);
        File.WriteAllText(Path.Combine(_project.PathOnDisk, ScriptSources.TestRoot, "Checks.cs"), """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Numerics;
            using System.Threading.Tasks;
            using Vultured;
            using Vultured.Physics;
            using Vultured.Splines;
            using Vultured.Testing;
            namespace Game;
            public sealed class Checks : GameTest
            {
                [Test(Width = 320, Height = 180)] public async Task Holds()
                {

            """ + checks + "\n    }\n}\n");
        var test = Assert.Single((await GameTestRunner.Run(_project, new(Output: Path.Combine(_root.FullName, "results")), CancellationToken.None)).Tests);
        Assert.True(test.Passed, test.Message);
    }

    /// <summary>The road moves and the guard is knocked over by the clock of the game and a throw of its dice.</summary>
    private const string Actor = """
        public sealed class Actor : Behaviour
        {
            private SceneSpline _road = null!;
            private int _steps;

            public override void Start() => _road = App.GetSpline(App.Terrain.CreateRoad("Road", [new(-20, 0.5f, 4), new(0, 0.5f, 4), new(20, 0.5f, 4)], 5))!;

            public override void FixedUpdate(Time time)
            {
                _steps++;
                if (_steps % 20 == 0) App.GetBody2D(Scene.Root.Find("Crate")!)!.ApplyImpulse(new(App.Random.NextSingle() - 0.5f, 3));
                if (_steps == 40) _road.MovePoint(1, new(0, 1.5f, 5));
                if (_steps == 150) App.GetCharacterRagdoll(Scene.Root.Find("Guard")!)!.Fall(new(App.Random.NextSingle() * 60, 0, 60));
            }
        }
        """;

    [GraphicsFact]
    public async Task A_session_with_a_guard_a_ragdoll_a_2D_body_and_a_road_that_moves_replays_the_same()
    {
        Author(scene =>
        {
            Guard(scene);
            scene.Root.Add(new Node("Actor") { Behaviours = { "Game.Actor" } });
            scene.Root.Add(new Node("Crate") { Transform = { Position = new(-6, 3, 0) }, Components = new() { RigidBody2D = new() } });
            scene.Root.Add(new Node("Floor 2D") { Transform = { Position = new(-6, 1, 0) }, Components = new() { RigidBody2D = new() { Motion = BodyMotion.Static, Colliders = [new() { Size = new(30, 1) }] } } });
        });
        await Run(Actor, """
                    App.Session.Record(new() { FromStart = true });
                    await Frames(2);
                    var walked = false;
                    var (clips, states) = (new HashSet<string>(), new HashSet<RagdollState>());
                    for (var frame = 0; frame < 900; frame++)
                    {
                        await Frames(1);
                        var guard = Find("Guard");
                        clips.Add(App.GetAnimator(guard)!.Model.Clips[App.GetAnimator(guard)!.ClipIndex].Name);
                        states.Add(App.GetCharacterRagdoll(guard)!.State);
                        walked |= App.GetAnimator(guard)!.GetFloat("speed") == 1 && App.Dialogue.Current?.Owner == guard;
                    }
                    var height = App.Terrain.Heightfield!.GetHeight(0, 5);
                    Assert.True(walked, "The tree set the parameter and began to talk.");
                    Assert.True(clips.Contains("Man.glb#Walk"), string.Join(", ", clips));
                    Assert.True(states.Count == 3, string.Join(", ", states));
                    Assert.True(height > 1.3f, $"The road moved to {height}.");
                    var (place, crate) = (Find("Guard").Transform.Position, Find("Crate").Transform.Position);
                    var recording = App.Session.Stop()!;

                    App.Session.Replay(recording);
                    await Frames(30);
                    // Looking at a frame does not change the game.
                    var frame2 = await App.CaptureFrame();
                    Assert.True(frame2.Draws.Any(draw => draw.Nodes.Any(node => node.Name == "Road")), "The capture shows the replayed scene.");
                    await Until(() => App.Session.State != PlaySessionState.Replaying, timeout: 60);
                    Assert.Matches(App.Session.Result!);
                    // A frame or two went by after the end.
                    Assert.True(Vector3.Distance(Find("Guard").Transform.Position, place) < 0.1f && Vector3.Distance(Find("Crate").Transform.Position, crate) < 0.2f, $"The guard is at {Find("Guard").Transform.Position}, not {place}; the crate at {Find("Crate").Transform.Position}, not {crate}.");
            """);
    }

    [GraphicsFact]
    public async Task A_capture_shows_the_passes_of_a_rig_2D_lights_a_road_a_river_transparency_and_a_streamed_texture_while_the_game_stands()
    {
        var pixels = new byte[1024 * 1024 * 4];
        new Random(3).NextBytes(pixels);
        PngEncoder.Save(Path.Combine(_project.Assets, "Noise.png"), 1024, 1024, pixels);
        _assets.WriteMaterial("Noise.material.json", new() { Albedo = "Noise.png" }, overwrite: false);
        _assets.WriteMaterial("Glass.material.json", new() { BaseColor = new(1, 0, 0, 0.5f), AlphaMode = AlphaMode.Blend }, overwrite: false);
        Author(scene =>
        {
            scene.Landscape = new() { Height = 0 };
            scene.Rendering.Transparency = TransparencyMode.WeightedBlended;
            var camera = scene.MainCamera.Node!;
            camera.Transform.Position = new(0, 4, 14);
            camera.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.25f);
            camera.Behaviours.Clear();
            foreach (var (name, material, x) in new[] { ("Painted", "Noise.material.json", -3f), ("Glass", "Glass.material.json", 3f) })
                scene.Root.Add(new Node(name) { Transform = { Position = new(x, 2, 0) }, Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube", Material = MaterialAssets.Prefix + material } } });
            var rig = scene.NewSpriteRig("Puppet", new() { Rig = "Arm.rig2d", Lit = true, SortingLayer = SortingLayers.Default, OrderInLayer = 2 });
            rig.Transform.Position = new(0, 2, 2);
            rig.Components = rig.Components! with { ShadowCaster2D = new() { Shape = ShadowCaster2DShape.Sprite } };
            scene.Root.Add(rig);
            scene.Root.Add(new Node("Lamp") { Transform = { Position = new(0, 4, 2) }, Components = new() { Light2D = new() { Radius = 6 } } });
        });
        await Run("", """
                    var road = App.Terrain.CreateRoad("Road", [new(-20, 0.3f, 4), new(20, 0.3f, 4)], 4);
                    var river = App.Terrain.CreateRiver("River", [new(-20, 0, -6), new(20, 0, -6)], 6);
                    App.Textures.Budget = 0;
                    await Seconds(1);
                    App.Time.Scale = 0;
                    await Frames(3);
                    var first = await App.CaptureFrame();
                    await Frames(10);
                    var second = await App.CaptureFrame();

                    foreach (var name in new[] { "Road", "Painted", "Glass" })
                        Assert.True(first.Draws.Any(draw => draw.Nodes.Any(node => node.Name == name || node.Parent?.Name == name)), $"{name} is not in\n{first}");
                    Assert.True(first.Find("Sprites")!.Triangles == 4, "Both images of the rig are drawn.");
                    Assert.True(first.AllPasses.Where(pass => pass.Name.StartsWith("Water")).Sum(pass => pass.Triangles) > 0, "The river has water.");
                    var passes = first.AllPasses.Select(pass => pass.Name).ToArray();
                    foreach (var name in new[] { "Terrain", "Sprites", "Transparent", "2D shadows" })
                        Assert.True(passes.Any(pass => pass.Contains(name, StringComparison.OrdinalIgnoreCase)), $"No {name} in {string.Join(", ", passes)}");
                    Assert.True(first.Draws.Any(draw => draw.State?.Blend == "WeightedTransparency"), "The glass is blended by weight.");
                    var noise = first.Draws.First(draw => draw.Nodes.Any(node => node.Name == "Painted") && draw.Textures.Count > 0).Textures[0];
                    Assert.True(noise.MissingLevels > 0, $"{noise} is whole.");
                    // A rig reads its atlas outside the materials, so it stays whole.
                    Assert.True(App.Textures.List().Any(texture => texture.Key == "arm.png" && texture.Reason is not null && texture.Loaded == 0), string.Join("\n", App.Textures.List()));
                    Assert.Equal(first.Draws.Count, second.Draws.Count);
                    Assert.Equal(first.Triangles, second.Triangles);
            """);
    }

    [Fact]
    public void A_tree_walks_over_the_road_that_bridges_a_ditch()
    {
        var scene = new Scene();
        var field = new Heightfield([.. new float[65 * 65]], 65, 1, new(-32));
        var splat = new SplatMap(64, field.Origin, field.WorldSize, 5);
        var terrain = new SceneTerrain(scene, () => new TerrainLayerTests.FakeGround(field, splat), null);
        scene.Baking = scene.Baking with { Navigation = new(CellSize: 0.5f, AgentRadius: 0.4f, MaxSlope: 45) { Terrain = true } };
        terrain.Sculpt(new(TerrainBrushMode.Ramp, new(0, -40), 3) { End = new(0, 40), Height = -6, EndHeight = -6, Falloff = 0 });
        scene.Navigation.Mesh = NavMeshBaker.Bake(BakeGeometry.Capture(scene, field).Navigation, scene.Baking.Navigation);
        using var runtime = new SceneRuntime(null!, scene, null, new() { Saves = new(new SaveGames(new FileSaveStorage(Path.Combine(_root.FullName, "saves")))) }, isolatedWidgets: true, sharedScripts: null);
        runtime.App.RegisterGraph("go", new BehaviourTreeGraph { Root = 1, Nodes = [new(1, TreeNodeKind.Task) { Task = GraphPart.Of<MoveTo>(move => (move.Point, move.Speed) = (new(15, 0, 0), 6)) }] });
        LogicStatus Walk(out float furthest)
        {
            var node = runtime.App.Spawn(new Node("Walker") { Transform = { Position = new(-15, 0, 0) }, Components = new() { BehaviourTree = new() { Graph = "go", Loop = false } } });
            var (time, runner) = (new Time(), runtime.App.GetBehaviourTree(node)!);
            furthest = 0;
            for (var frame = 0; frame < 900 && (frame < 2 || runner.IsRunning); frame++)
            {
                time.Advance(1 / 60f);
                runtime.Update(time);
                if (MathF.Abs(node.Transform.Position.X) < 1) furthest = MathF.Max(furthest, node.Transform.Position.Z);
            }
            return runner.Status;
        }

        Assert.NotEqual(LogicStatus.Succeeded, Walk(out _));
        terrain.CreateRoad("Causeway", [new(-14, 0, 10), new(14, 0, 10)], 5);
        terrain.Update();
        Assert.Equal(LogicStatus.Succeeded, Walk(out var side));
        // Its shoulders slope enough to walk on, too.
        Assert.InRange(side, 4, 13);
    }

    [Fact]
    public void An_export_has_the_new_kinds_of_assets_and_neither_tests_nor_sessions()
    {
        _assets.WriteAvatar("Tall.avatar", HumanoidAvatar.Create(_assets.Read("Tall.glb")), overwrite: false);
        _assets.SetAvatar("Tall.glb", "Tall.avatar");
        PngEncoder.Save(Path.Combine(_project.Assets, "Hill.png"), 4, 4, new byte[64]);
        Author(scene =>
        {
            Guard(scene);
            scene.Root.Add(scene.NewSpriteRig("Puppet", new() { Rig = "Arm.rig2d" }));
            scene.Landscape = scene.Landscape! with { EditLayers = [new() { Name = "Hill", Stamp = new("Hill.png") }] };
        });
        var sessions = Directory.CreateDirectory(Path.Combine(_project.PathOnDisk, SessionFiles.Folder));
        File.WriteAllText(Path.Combine(sessions.FullName, "Bug.session"), "a recording");
        var recordings = Directory.CreateDirectory(Path.Combine(_project.PathOnDisk, ScriptSources.TestRoot, "Recordings"));
        File.WriteAllText(Path.Combine(recordings.FullName, "Bug.session"), "a recording");

        var shipped = BuildExport.Requested(_project, _assets, [_project.Load("Main")], [], []).Select(static asset => asset.Key).ToHashSet();

        Assert.Superset(new HashSet<string> { "Tall.glb", "Man.glb", "Moves.animator", "Guard.behaviourtree", "Halt.dialogue", "Arm.rig2d", "arm.png", "Hill.png" }, shipped);
        Assert.DoesNotContain(shipped, static key => key.EndsWith(".session", StringComparison.Ordinal) || key.Contains("Tests", StringComparison.Ordinal));
    }

    [Fact]
    public void A_web_build_without_scripts_has_a_registry_without_empty_switches()
    {
        var file = Path.Combine(_root.FullName, "Registry.cs");
        BuildExport.WriteWebBehaviourRegistry(file, [], []);
        Assert.DoesNotContain("switch", File.ReadAllText(file));
        BuildExport.WriteWebBehaviourRegistry(file, ["Game.Actor"], []);
        Assert.Contains("Game.Actor", File.ReadAllText(file));
        Assert.DoesNotContain("CreatePublishedLogic", File.ReadAllText(file));
    }

    [Fact]
    public void Problems_name_every_broken_file_of_the_new_kinds()
    {
        string[] broken = ["Bad.avatar", "Bad.behaviourtree", "Bad.statemachine", "Bad.rig2d"];
        foreach (var name in broken) File.WriteAllText(Path.Combine(_project.Assets, name), "{ not a file");
        var problems = ProjectScan.Import(new(_project.Assets)).Select(static problem => problem.Asset).Concat(ProjectScan.Run(_project, []).Select(static problem => problem.Asset)).ToHashSet();
        Assert.Superset(new HashSet<string?>(broken), problems);
    }
}
