using System.Numerics;
using System.Text.Json;
using Vultured.Animation;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>
/// Morph targets from the file to the drawn vertices. The face is a cube with targets made in code: "smile" lifts it,
/// "blink" squashes it and "jawOpen" pushes it forward.
/// </summary>
public sealed class MorphTargetTests : IDisposable
{
    private readonly List<IDisposable> _owned = [];
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("vultured-morphs-");

    public void Dispose()
    {
        foreach (var item in _owned) item.Dispose();
        _folder.Delete(true);
    }

    private static MeshData FaceMesh()
    {
        var mesh = MeshData.Cube();
        mesh.AddMorphTarget("smile", vertex => vertex.Position + new Vector3(0, 0.5f, 0));
        mesh.AddMorphTarget("blink", vertex => vertex.Position * new Vector3(1, 0.5f, 1));
        mesh.AddMorphTarget("jawOpen", vertex => vertex.Position + new Vector3(0, 0, vertex.Position.Y < 0 ? 1 : 0));
        return mesh;
    }

    /// <summary>A model with the face on one node. The file gives "jawOpen" 0.25, and its clips move the weights.</summary>
    private static ImportedModel Head() => new("Head",
        [new("Root", default, Quaternion.Identity, Vector3.One, -1, [1], -1, -1), new("Face", default, Quaternion.Identity, Vector3.One, 0, [], 0, -1) { MorphWeights = [0, 0, 0.25f] }],
        [0], [new("Face", [new(FaceMesh(), -1)])], [], [], [],
        [
            new("Laugh", [new MorphWeightChannel(1, AnimationInterpolation.Linear, [0, 1], [[0, 0, 0], [1, 0, 0.5f]])]),
            new("Sleep", [new MorphWeightChannel(1, AnimationInterpolation.Linear, [0, 1], [[0, 1, 0], [0, 1, 0]])]),
            new("Nod", [new MorphWeightChannel(1, AnimationInterpolation.Linear, [0, 1], [[0.2f, 0, 0], [0.6f, 0, 0]])]),
        ]);

    private sealed class Stage
    {
        private readonly Time _time = new();

        public Stage(MorphTargetTests test, MorphTargetsSettings? settings = null, AnimatorSettings? animator = null)
        {
            Runtime = new(null!, Scene, null, new() { ReadModel = _ => Model, Saves = new(new SaveGames(new FileSaveStorage(test._folder.FullName))) }, isolatedWidgets: true, sharedScripts: null);
            test._owned.Add(Runtime);
            Root = Scene.Root.Add(ModelHierarchy.CreateHierarchy(Model, "head.glb"));
            Root.Components = new() { MorphTargets = settings };
            Face = Root.Find("Face")!;
            Face.MeshRenderer!.Mesh = new Mesh(null, Model.Meshes[0].Primitives[0].Data, MeshUsage.Static);
            if (animator is not null) App.SetAnimator(Root, Animator = animator.Create(ModelInstance.Bind(Model, Root)));
        }

        public ImportedModel Model { get; } = Head();
        public Scene Scene { get; } = new();
        public SceneRuntime Runtime { get; }
        public AppServices App => Runtime.App;
        public Node Root { get; }
        public Node Face { get; }
        public Animator? Animator { get; }
        public MorphTargets Morphs => App.GetMorphTargets(Root)!;

        public void Run(float seconds, float frame = 0.05f)
        {
            for (var index = 0; index < MathF.Round(seconds / frame); index++)
            {
                _time.Advance(frame);
                Runtime.Update(_time);
            }
        }

        /// <summary>The vertices as the scene draws them.</summary>
        public Vector3[] Drawn()
        {
            var vertices = Model.Meshes[0].Primitives[0].Data.Vertices.ToArray();
            if (Face.MeshRenderer!.RefreshMorphs() is { } state) state.Geometry.Deform(state.Active, vertices);
            return [.. vertices.Select(vertex => vertex.Position)];
        }
    }

    // Import and formats.

    [Fact]
    public void A_glb_keeps_the_names_default_weights_and_clips_of_its_targets_through_every_format()
    {
        var written = GltfWriter.Write(Head()).Save(Path.Combine(_folder.FullName, "head.glb"))[0];
        var imported = GltfImporter.Import(written);
        using var stream = new MemoryStream();
        NativeAssetFile.Write(stream, new ModelAsset(imported));
        stream.Position = 0;
        var cooked = Assert.IsType<ModelAsset>(NativeAssetFile.Read(stream)).Model;
        foreach (var model in new[] { imported, cooked })
        {
            var targets = model.Meshes[0].Primitives[0].MorphTargets;
            Assert.Equal(["smile", "blink", "jawOpen"], targets.Select(target => target.Name));
            Assert.All(targets[0].Positions, delta => Assert.Equal(new Vector3(0, 0.5f, 0), delta));
            Assert.Equal(24, targets[1].Normals.Length);
            var face = model.Nodes.Single(node => node.Name == "Face");
            Assert.Equal([0, 0, 0.25f], face.MorphWeights);
            var channel = Assert.IsType<MorphWeightChannel>(Assert.Single(model.Animations.Single(clip => clip.Name == "Laugh").Channels));
            Assert.Equal([1, 0, 0.5f], channel.Values[1]);
        }
    }

    [Fact]
    public void Targets_without_a_name_are_numbered_and_two_of_a_name_stay_apart()
    {
        var plain = new ImportedMorphTarget([], [], []);
        var geometry = MorphGeometry.Create(4, [plain, plain with { Name = "smile" }, plain with { Name = "smile" }])!;
        Assert.Equal(["Target 0", "smile", "smile 2"], geometry.Names);
        Assert.Throws<ArgumentException>(() => MorphGeometry.Create(4, [new([Vector3.One], [], [])]));
    }

    // Scripts.

    private sealed class Actor : Behaviour
    {
        public MorphTargets Face = null!;
        public override void Start()
        {
            Face = App.GetMorphTargets(Node)!;
            Face["smile"] = 0.5f;
            Face.Set(1, 1);
        }
    }

    [Fact]
    public void A_behaviour_reads_the_targets_and_its_weights_move_the_drawn_vertices()
    {
        var stage = new Stage(this);
        var rest = stage.Drawn();
        var actor = stage.App.AddBehaviour<Actor>(stage.Root);
        stage.Run(0.1f);

        Assert.Equal(["smile", "blink", "jawOpen"], actor.Face.Names);
        Assert.Equal(1, actor.Face.IndexOf("blink"));
        Assert.Equal((0.5f, 1), (actor.Face.Get(0), actor.Face["blink"]));
        var drawn = stage.Drawn();
        for (var index = 0; index < rest.Length; index++)
            Near(rest[index] * new Vector3(1, 0.5f, 1) + new Vector3(0, 0.25f, 0), drawn[index]);

        actor.Face.Clear();
        Assert.Equal(rest, stage.Drawn());
        Assert.Throws<ArgumentException>(() => actor.Face.Set("frown", 1));
        Assert.Throws<ArgumentException>(() => actor.Face.Get("frown"));
        Assert.Null(stage.App.GetMorphTargets(stage.Scene.Root.Add(new Node("Rock"))));
    }

    [Fact]
    public void The_nearer_component_wins_and_a_script_wins_over_both()
    {
        var stage = new Stage(this, new() { Weights = [new("smile", 0.2f), new("blink", 0.3f), new("nothing has this", 1)] });
        stage.Face.Components = stage.Face.Components! with { MorphTargets = new() { Weights = [new("smile", 0.8f)] } };
        Assert.Equal((0.8f, 0.3f), (stage.Morphs["smile"], stage.Morphs["blink"]));
        stage.App.GetMorphTargets(stage.Root)!.Set("smile", 0.1f);
        Assert.Equal(0.1f, stage.Morphs["smile"]);
        stage.App.GetMorphTargets(stage.Face)!.Set("smile", 0.9f);
        Assert.Equal(0.9f, stage.Morphs["smile"]);
    }

    // Clips.

    [Fact]
    public void Clips_move_the_weights_and_layers_blend_them()
    {
        var stage = new Stage(this, new() { Weights = [new("jawOpen", 0.4f)] }, new()
        {
            ClipIndex = 0, Speed = 0, StartTime = 0.5f,
            Layers = [new() { Name = "Eyes", Motion = "Sleep", Weight = 0 }],
        });
        stage.Run(0.1f);
        // The clip holds every target of the mesh, over what the component says.
        Same(new(0.5f, 0, 0.25f), Weights());

        stage.Animator!.FindLayer("Eyes")!.Weight = 0.5f;
        stage.Run(1);
        Same(new(0.25f, 0.5f, 0.125f), Weights());

        stage.Morphs["smile"] = 1;
        stage.Run(0.1f);
        Same(new(1, 0.5f, 0.125f), Weights());

        Vector3 Weights() => new(stage.Morphs["smile"], stage.Morphs["blink"], stage.Morphs["jawOpen"]);
    }

    [Fact]
    public void An_additive_layer_adds_the_change_since_its_first_frame()
    {
        var stage = new Stage(this, null, new()
        {
            ClipIndex = 1,
            Layers = [new() { Name = "More", Motion = "Nod", Weight = 1, Additive = true, Loop = false }],
        });
        stage.Run(3);
        Assert.Equal(0.4f, stage.Morphs["smile"], 3);
        Assert.Equal(1, stage.Morphs["blink"], 3);
    }

    [Theory]
    [InlineData(AnimationInterpolation.Step, 0)]
    [InlineData(AnimationInterpolation.Linear, 0.5f)]
    [InlineData(AnimationInterpolation.CubicSpline, 0.625f)]
    public void Weight_channels_follow_their_interpolation(AnimationInterpolation interpolation, float expected)
    {
        // A cubic key is its incoming tangent, its value and its outgoing tangent.
        float[][] values = interpolation == AnimationInterpolation.CubicSpline ? [[0], [0], [1], [0], [1], [0]] : [[0], [1]];
        Span<float> sampled = stackalloc float[1];
        new MorphWeightChannel(0, interpolation, [0, 1], values).Sample(0.5f, sampled);
        Assert.Equal(expected, sampled[0], 5);
    }

    // Expressions, blinks and visemes.

    [Fact]
    public void Expressions_blend_in_cross_fade_and_let_go()
    {
        var stage = new Stage(this, new()
        {
            Weights = [new("jawOpen", 0.4f)],
            Expressions = [new() { Name = "Happy", Blend = 1, Weights = [new("smile", 1)] }, new() { Name = "Asleep", Blend = 1, Weights = [new("blink", 1), new("smile", 0.5f)] }],
        });
        var face = stage.Morphs;
        face.Play("Happy");
        Assert.Equal(0, face["smile"]);
        stage.Run(0.5f);
        Assert.Equal(0.5f, face["smile"], 3);
        Assert.True(face.Blending);
        stage.Run(0.5f);
        Assert.Equal((1, 0.4f), (face["smile"], face["jawOpen"]));
        Assert.False(face.Blending);

        face.Play("Asleep");
        stage.Run(0.5f);
        Assert.Equal((0.75f, 0.5f), (MathF.Round(face["smile"], 3), MathF.Round(face["blink"], 3)));
        // Turning back halfway goes on from there without a jump.
        face.Play("Happy");
        Assert.Equal(0.75f, face["smile"], 3);
        stage.Run(1);
        Assert.Equal((1, 0), (face["smile"], face["blink"]));
        Assert.Equal("Happy", face.Expression);

        face.Stop(0);
        Assert.Equal((0, (string?)null), (face["smile"], face.Expression));
        face.Play(new MorphExpression { Name = "Script", Weights = [new("blink", 0.6f)] }, blend: 0, weight: 0.5f);
        Assert.Equal(0.3f, face["blink"], 4);
        Assert.Throws<ArgumentException>(() => face.Play("Angry"));
    }

    [Fact]
    public void A_script_saves_an_expression_that_the_scene_file_keeps()
    {
        var stage = new Stage(this);
        stage.Morphs["smile"] = 0.7f;
        stage.Morphs.SaveExpression("Smirk", 0.4f);
        stage.Morphs.Clear();
        var loaded = SceneSerializer.Load(SceneSerializer.Save(stage.Scene), _ => null, _ => null);
        var expression = Assert.Single(loaded.Root.Children.Single().Components!.MorphTargets!.Expressions);
        Assert.Equal(("Smirk", 0.4f), (expression.Name, expression.Blend));
        Assert.Equal(new MorphWeight("smile", 0.7f), Assert.Single(expression.Weights));
        stage.Morphs.Play("Smirk", 0);
        Assert.Equal(0.7f, stage.Morphs["smile"], 4);
        // A closed mouth is part of the expression where the component opens it.
        stage.Root.Components = stage.Root.Components! with { MorphTargets = stage.Root.Components.MorphTargets! with { Weights = [new("jawOpen", 0.5f)] } };
        stage.Morphs["jawOpen"] = 0;
        stage.Morphs.SaveExpression("Shut");
        stage.Morphs.Clear();
        Assert.Equal(0.5f, stage.Morphs["jawOpen"]);
        stage.Morphs.Play("Shut", 0);
        Assert.Equal((0, 0.7f), (stage.Morphs["jawOpen"], MathF.Round(stage.Morphs["smile"], 4)));
        Assert.True(stage.Morphs.RemoveExpression("Shut"));
        Assert.True(stage.Morphs.RemoveExpression("Smirk"));
        Assert.Empty(stage.Morphs.Expressions);
    }

    [Fact]
    public void A_blink_closes_the_eyes_over_the_expression_and_gives_them_back()
    {
        var stage = new Stage(this, new() { Weights = [new("blink", 0.3f)] });
        var blink = new EyeBlink(stage.Morphs) { MinPause = 1, MaxPause = 1, Duration = 0.2f };
        Assert.Equal(["blink"], blink.Targets);
        var most = 0f;
        blink.Blink();
        for (var frame = 0; frame < 30; frame++)
        {
            blink.Update(0.01f);
            most = MathF.Max(most, stage.Morphs["blink"]);
            Assert.True(stage.Morphs["blink"] >= 0.3f - 1e-4f);
        }
        Assert.InRange(most, 0.95f, 1);
        Assert.Equal(0.3f, stage.Morphs["blink"]);
        Assert.False(stage.Morphs.IsSet("blink"));

        var closed = 0;
        for (var frame = 0; frame < 1000; frame++)
        {
            var before = blink.Closed;
            blink.Update(0.01f);
            if (before == 0 && blink.Closed > 0) closed++;
        }
        Assert.InRange(closed, 7, 10);
        Assert.Throws<ArgumentException>(() => new EyeBlink(stage.Morphs, ["frown"]));
    }

    [Fact]
    public void Visemes_turn_a_value_into_the_two_nearest_mouth_shapes()
    {
        var stage = new Stage(this);
        var mouth = new Visemes(stage.Morphs, ["smile", "blink", "jawOpen"]) { Smoothing = 0, Shape = 1.25f, Open = 0.8f };
        mouth.Update(0.02f);
        Same(new(0, 0.6f, 0.2f), new(stage.Morphs["smile"], stage.Morphs["blink"], stage.Morphs["jawOpen"]));
        mouth.Show("smile");
        mouth.Update(0.02f);
        Same(new(1, 0, 0), new(stage.Morphs["smile"], stage.Morphs["blink"], stage.Morphs["jawOpen"]));
        mouth.Smoothing = 0.1f;
        mouth.Open = 0;
        mouth.Update(0.1f);
        Assert.Equal(MathF.Exp(-1), stage.Morphs["smile"], 3);
        mouth.Stop();
        Assert.False(stage.Morphs.IsSet("smile"));
        Assert.Equal(["jawOpen"], new Visemes(stage.Morphs).Shapes);
    }

    // What the renderer gets.

    [Fact]
    public void At_most_thirty_two_targets_draw_and_they_are_the_ones_that_move_the_mesh_farthest()
    {
        var mesh = MeshData.Cube();
        for (var index = 0; index < 40; index++)
        {
            var far = (index * 7 % 40 + 1) * 0.01f;
            mesh.AddMorphTarget($"t{index}", vertex => vertex.Position + new Vector3(far, 0, 0));
        }
        var node = new Node("Many");
        node.AddMeshRenderer(new Mesh(null, mesh, MeshUsage.Static));
        for (var index = 0; index < 40; index++) node.Runtime.MorphTargets.Set(index, 1);
        var state = node.MeshRenderer!.RefreshMorphs()!;
        Assert.Equal(MorphTargets.MaxActive, state.Active.Length);
        Assert.All(state.Active.ToArray(), active => Assert.True(state.Geometry.Reaches[active.Target] > 0.0805f));
        // A small one with a large weight counts more than a large one with a small weight.
        node.Runtime.MorphTargets.Set(0, 30);
        node.MeshRenderer.RefreshMorphs();
        Assert.Contains(state.Active.ToArray(), active => active.Target == 0);
    }

    [Fact]
    public void The_shader_reads_the_same_offsets_the_cpu_blends_and_only_for_the_vertices_that_move()
    {
        var mesh = FaceMesh();
        var geometry = MorphGeometry.Create(mesh.Vertices.Count, mesh.MorphTargets)!;
        ActiveMorph[] active = [new(1, 0.5f), new(2, 0.7f)];
        var cpu = mesh.Vertices.ToArray();
        geometry.Deform(active, cpu);
        var words = geometry.PackOffsets();
        Assert.Equal((true, false, 6), (geometry.HasNormals, geometry.HasTangents, geometry.Stride));
        for (var index = 0; index < cpu.Length; index++)
        {
            var (position, normal) = (mesh.Vertices[index].Position, mesh.Vertices[index].Normal);
            foreach (var (target, weight) in active)
            {
                var place = (uint)(index - geometry.Range(target).First);
                if (place >= geometry.Range(target).Count) continue;
                var at = geometry.Offset(target) + (int)place * geometry.Stride;
                position += new Vector3(words.AsSpan(at, 3)) * weight;
                normal += new Vector3(words.AsSpan(at + 3, 3)) * weight;
            }
            Near(position, cpu[index].Position);
            Near(Vector3.Normalize(normal), cpu[index].Normal);
        }

        var corner = MorphGeometry.Create(6, [new([default, default, Vector3.UnitX, Vector3.UnitY, default, default], [], [])])!;
        Assert.Equal((2, 2), corner.Range(0));
        Assert.Equal([1f, 0, 0, 0, 1, 0], corner.PackOffsets());
    }

    [Fact]
    public void Morphing_meshes_get_vertices_of_their_own_and_still_ones_do_not()
    {
        var stage = new Stage(this);
        var other = stage.Scene.Root.Add(new Node("Twin"));
        other.AddMeshRenderer(stage.Face.MeshRenderer!.Mesh);
        // Not drawn without a material on desktop, so the items are made here.
        RenderItem Item(Node node) => new(node.MeshRenderer!.Mesh!, null!, node.WorldMatrix) { Morph = node.MeshRenderer.RefreshMorphs() };
        Assert.False(Item(stage.Face).IsDeformed);
        var still = Item(stage.Face).WorldBounds;

        stage.Morphs["smile"] = 1;
        stage.App.GetMorphTargets(other)!["blink"] = 1;
        var packing = new SkinFramePacking(16);
        packing.Add(Item(stage.Face));
        packing.Add(Item(other));
        packing.Add(Item(other));
        Assert.Equal((2, 1, 2), (packing.Jobs.Count, packing.JointCount, packing.MorphCount));
        var palette = new Matrix4x4[1];
        packing.WritePalettes(palette);
        Assert.Equal(Matrix4x4.Identity, palette[0]);
        var entries = new MorphEntry[2];
        packing.WriteMorphs(entries);
        Assert.Equal([1f, 1f], entries.Select(entry => entry.Weight));
        Assert.Equal(still.Radius + 0.5f, Item(stage.Face).WorldBounds.Radius, 4);
    }

    [Fact]
    public void A_ray_hits_the_shape_that_shows()
    {
        var stage = new Stage(this);
        var above = new Ray(new(0.1f, 5, 0.1f), -Vector3.UnitY);
        Assert.True(stage.Scene.Raycast(above, out var rest));
        stage.Morphs["smile"] = 1;
        Assert.True(stage.Scene.Raycast(above, out var lifted));
        Assert.Equal(rest.Point.Y + 0.5f, lifted.Point.Y, 4);
        Assert.Same(stage.Face, lifted.Node);
    }

    [Fact]
    public void An_edit_keeps_the_targets_and_another_vertex_count_drops_them()
    {
        var mesh = new Mesh(null, FaceMesh(), MeshUsage.Dynamic);
        mesh.Edit(data => data.Vertices[0] = data.Vertices[0] with { Color = Vector4.One });
        Assert.Equal(3, mesh.Morphs!.Count);
        mesh.SetGeometry([.. MeshData.Plane().Vertices], [.. MeshData.Plane().Indices]);
        Assert.Null(mesh.Morphs);

        var grown = new Mesh(null, FaceMesh(), MeshUsage.Dynamic);
        grown.Edit(data => data.Vertices.Add(data.Vertices[0]));
        Assert.Null(grown.Morphs);
        grown.Edit(data => data.AddMorphTarget("up", vertex => vertex.Position + Vector3.UnitY));
        Assert.Equal(["up"], grown.Morphs!.Names);
        // A script that gives new targets with the new vertices keeps them.
        grown.Edit(data =>
        {
            data.Vertices.Add(data.Vertices[0]);
            data.MorphTargets = [];
            data.AddMorphTarget("down", vertex => vertex.Position - Vector3.UnitY);
        });
        Assert.Equal(["down"], grown.Morphs!.Names);
    }

    // Timeline and editor.

    [Fact]
    public void Keys_on_the_timeline_move_the_weights_between_them()
    {
        var stage = new Stage(this, new() { Weights = [new("blink", 0.2f)] });
        stage.Scene.Timeline = new SceneSequence([], AutoPlay: false)
        {
            MorphTracks = [new(stage.Root.Id, [new(0, [new("smile", 0)]), new(2, [new("smile", 1), new("jawOpen", 0.5f)])])],
        };
        var json = SceneSerializer.Save(stage.Scene);
        Assert.Equal(2, SceneSerializer.Load(json, _ => null, _ => null).Timeline!.Duration);
        stage.Scene.Timeline.Seek(stage.Scene, 1);
        Same(new(0.5f, 0.2f, 0.25f), new(stage.Morphs["smile"], stage.Morphs["blink"], stage.Morphs["jawOpen"]));
    }

    [Fact]
    public void A_face_goes_back_to_its_component_when_the_timeline_lets_go_of_it()
    {
        var stage = new Stage(this, new() { Weights = [new("smile", 0.2f)] });
        var keyed = new SceneSequence([], AutoPlay: false) { MorphTracks = [new(stage.Root.Id, [new(0, [new("smile", 1)])])] };
        stage.Scene.Timeline = keyed;
        keyed.Seek(stage.Scene, 0);
        Assert.Equal(1, stage.Morphs["smile"]);
        // A key that changed does not let go in between.
        stage.Scene.Timeline = keyed with { AutoPlay = true };
        Assert.Equal(1, stage.Morphs["smile"]);
        stage.Scene.Timeline = keyed with { MorphTracks = [] };
        Assert.Equal(0.2f, stage.Morphs["smile"]);
        stage.Scene.Timeline = keyed;
        keyed.Seek(stage.Scene, 0);
        stage.Scene.Timeline = null;
        stage.Root.Components = stage.Root.Components! with { MorphTargets = new() { Weights = [new("smile", 0.6f)] } };
        Assert.Equal(0.6f, stage.Morphs["smile"]);
    }

    [Fact]
    public void Layers_that_split_the_vertices_keep_the_targets()
    {
        var face = FaceMesh();
        var split = Assert.IsType<MeshData>(SurfaceTexels.Build(face, SurfaceUvSet.Auto, 64).Remapped);
        Assert.Equal(["smile", "blink", "jawOpen"], split.MorphTargets.Select(target => target.Name));
        ActiveMorph[] active = [new(1, 0.5f), new(2, 1)];
        Vector3[] whole = Shape(face), pieces = Shape(split);
        Assert.Equal(whole.Distinct().OrderBy(Order), pieces.Distinct().OrderBy(Order));

        Vector3[] Shape(MeshData mesh)
        {
            var vertices = mesh.Vertices.ToArray();
            MorphGeometry.Create(vertices.Length, mesh.MorphTargets)!.Deform(active, vertices);
            return [.. vertices.Select(vertex => vertex.Position)];
        }

        static (float, float, float) Order(Vector3 position) => (position.X, position.Y, position.Z);
    }

    [Fact]
    public async Task The_editor_sets_saves_and_keys_a_face_that_a_script_then_plays()
    {
        var project = new Workspace(_folder.FullName);
        project.Initialize("Faces", demo: false);
        GltfWriter.Write(Head()).Save(Path.Combine(project.Assets, "Head.glb"));
        var tools = new EditorTools(project);
        async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
            await tools.Execute(operation, JsonSerializer.SerializeToElement(arguments, Workspace.Json), CancellationToken.None), Workspace.Json);
        var id = Guid.Empty;
        project.Edit("Main", null, scene => id = new Player.ProjectAssets(project.Assets).Instantiate(scene, "Head.glb").Id);

        var listed = (await Call("face_targets", new { scene = "Main", nodeId = id })).GetProperty("targets").EnumerateArray().ToArray();
        Assert.Equal(["smile", "blink", "jawOpen"], listed.Select(target => target.GetProperty("name").GetString()));
        Assert.Equal(0.25f, listed[2].GetProperty("weight").GetSingle());
        await Call("face_set", new { scene = "Main", nodeId = id, weights = new { smile = 0.8f, jawOpen = 0f } });
        await Call("face_expression_save", new { scene = "Main", nodeId = id, name = "Grin", blend = 0.5f });
        await Call("face_key", new { scene = "Main", nodeId = id, seconds = 1.5f });
        await Assert.ThrowsAsync<ArgumentException>(() => Call("face_set", new { scene = "Main", nodeId = id, weights = new { frown = 1f } }));
        await Assert.ThrowsAsync<ArgumentException>(() => Call("component_set", new { scene = "Main", nodeId = id, component = "morphTargets", settings = new { weights = new[] { new { target = "", weight = 1 } } } }));

        var scene = project.Load("Main").Scene;
        var settings = SceneEditing.Find(scene, id).Components!.MorphTargets!;
        var grin = Assert.Single(settings.Expressions);
        Assert.Equal(("Grin", 0.5f), (grin.Name, grin.Blend));
        // The file opens the jaw, so the expression says that it is closed.
        Assert.Equal([new("smile", 0.8f), new("jawOpen", 0)], grin.Weights);
        Assert.Equal(1.5f, Assert.Single(scene.Timeline!.MorphTracks).Keys.Single().Seconds);

        var stage = new Stage(this, settings with { Weights = [] });
        stage.Morphs.Play("Grin");
        stage.Run(0.5f);
        Assert.Equal(0.8f, stage.Morphs["smile"], 3);
    }

    [Fact]
    public void Showing_an_expression_and_the_pose_of_the_timeline_write_the_component()
    {
        var stage = new Stage(this, new() { Weights = [new("blink", 1)], Expressions = [new() { Name = "Happy", Weights = [new("smile", 1)] }] });
        FaceEditing.Load(stage.Root, "Happy");
        Assert.Equal([new("smile", 1)], stage.Root.Components!.MorphTargets!.Weights);
        FaceEditing.SetWeight(stage.Root, "smile", null);
        Assert.Empty(stage.Root.Components.MorphTargets.Weights);

        var timeline = new SceneSequence([]) { MorphTracks = [new(stage.Root.Id, [new(0, []), new(1, [new("blink", 1)])])] };
        FaceEditing.ApplyTimeline(stage.Scene, timeline, 0.5f);
        Assert.Equal([new("blink", 0.5f)], stage.Root.Components.MorphTargets.Weights);
        // A slider still counts afterwards.
        FaceEditing.SetWeight(stage.Root, "blink", 0.1f);
        Assert.Equal(0.1f, stage.Morphs["blink"], 4);
        FaceEditing.Remove(stage.Root, "Happy");
        Assert.Empty(stage.Root.Components.MorphTargets.Expressions);
        Assert.Same(stage.Root, FaceEditing.Owner(stage.Face));
    }

    private static void Near(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"expected {expected}, got {actual}");
    private static void Same(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 1e-3f, $"expected {expected}, got {actual}");
}
