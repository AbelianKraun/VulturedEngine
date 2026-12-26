using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Physics;
using Vultured.Player;
using Vultured.Splines;
using Xunit.Abstractions;

namespace Vultured.Tests;

[Collection("Physics")]
public sealed class TerrainEditLayerTests(ITestOutputHelper output)
{
    /// <summary>A terrain without a window: what the renderer does with a change of the ground happens to its paint alone.</summary>
    private sealed class Stage
    {
        public Stage(int samples = 129, float height = 20)
        {
            Field = height == 0 ? new([.. new float[samples * samples]], samples, 1, new(-(samples - 1) / 2f))
                : Heightfield.FromNormalized(HeightmapGenerator.Fbm(samples, 11), samples, samples - 1, height, -5);
            Splat = new SplatMap(samples - 1, Field.Origin, Field.WorldSize, 5);
            Field.CoverChanged += area => Splat.Follow(Field, area, cover: true);
            Field.HeightsChanged += change => Splat.Follow(Field, change.Rect);
            var ground = new TerrainLayerTests.FakeGround(Field, Splat);
            Terrain = new(Scene, () => ground, null);
        }

        public Scene Scene { get; } = new();
        public Heightfield Field { get; }
        public SplatMap Splat { get; }
        public SceneTerrain Terrain { get; }
        public float[] Heights => Field.Heights.ToArray();

        /// <summary>The same layers composed at once over an untouched ground.</summary>
        public float[] Fresh()
        {
            var field = new Heightfield(Untouched, Field.Samples, Field.CellSize, Field.Origin);
            field.Compose(Field.Sculpt, Terrain.EditLayers, Scene, null);
            return field.Heights.ToArray();
        }

        private float[] Untouched => [.. Enumerable.Range(0, Field.Samples * Field.Samples).Select(i => Field.Unsculpted(i % Field.Samples, i / Field.Samples))];
    }

    private static TerrainBrush Raise(Vector2 at, float amount, float radius = 8) => new(TerrainBrushMode.Raise, at, radius) { Amount = amount, Falloff = 0 };

    [Fact]
    public void A_terrain_without_layers_is_its_base_and_its_file_names_none()
    {
        var stage = new Stage();
        var ground = stage.Heights;
        stage.Terrain.Sculpt(new(TerrainBrushMode.Noise, new(3, 4), 30) { Amount = 2.3f });
        var sculpt = stage.Field.Sculpt!;
        for (var z = 0; z < 129; z++)
        for (var x = 0; x < 129; x++)
        {
            var units = sculpt.Units(z / 32 * sculpt.TilesPerSide + x / 32);
            Assert.Equal(ground[z * 129 + x] + (units.IsEmpty ? 0 : units[z % 32 * 32 + x % 32]) / 4096f, stage.Field[x, z]);
        }
        Assert.Empty(stage.Terrain.EditLayers);

        stage.Scene.Landscape = new() { Samples = 129, Size = 128, Sculpt = sculpt };
        var json = SceneSerializer.Save(stage.Scene);
        Assert.DoesNotContain("editLayers", json);
        var loaded = SceneSerializer.Load(json, _ => null, _ => null).Landscape!;
        Assert.Null(loaded.EditLayers);
        Assert.Equal(stage.Scene.Landscape with { Sculpt = null }, loaded with { Sculpt = null });
    }

    [Fact]
    public void Layers_go_over_the_base_and_each_can_be_changed_moved_and_turned_off()
    {
        var stage = new Stage(height: 0);
        var terrain = stage.Terrain;
        terrain.Sculpt(Raise(default, 2, 30));
        var hill = terrain.AddEditLayer(new() { Name = "Hill" });
        var cap = terrain.AddEditLayer(new() { Name = "Cap", Blend = TerrainLayerBlend.Min, Noise = new() { Amount = 0, Level = 4 } });
        terrain.ActiveEditLayer = hill;
        terrain.Sculpt(Raise(default, 5));
        // The brush sees the ground up to its layer, and the cap cuts the result.
        Assert.Equal(4, stage.Field.GetHeight(0, 0), 1e-3f);
        Assert.Equal(2, stage.Field.GetHeight(20, 0), 1e-3f);

        terrain.SetEditLayer(terrain.FindEditLayer("cap")! with { Enabled = false });
        Assert.Equal(7, stage.Field.GetHeight(0, 0), 1e-3f);
        terrain.SetEditLayer(terrain.FindEditLayer("Hill")! with { Opacity = 0.5f });
        Assert.Equal(4.5f, stage.Field.GetHeight(0, 0), 1e-3f);
        // Three metres more on top of a layer at half its strength.
        terrain.Sculpt(Raise(default, 3));
        Assert.Equal(7.5f, stage.Field.GetHeight(0, 0), 1e-3f);

        terrain.SetEditLayer(terrain.FindEditLayer("cap")! with { Enabled = true });
        Assert.Equal(4, stage.Field.GetHeight(0, 0), 1e-3f);
        terrain.MoveEditLayer(cap, 0);
        Assert.Equal([cap, hill], terrain.EditLayers.Select(layer => layer.Id));
        Assert.Equal(7.5f, stage.Field.GetHeight(0, 0), 1e-3f);
        Assert.Equal(stage.Fresh(), stage.Heights);

        terrain.RemoveEditLayer(hill);
        Assert.Null(terrain.ActiveEditLayer);
        terrain.RemoveEditLayer(cap);
        Assert.Equal(2, stage.Field.GetHeight(0, 0), 1e-3f);
        terrain.ResetHeights();
        Assert.All(stage.Heights, height => Assert.Equal(0, height));
    }

    [Fact]
    public void Every_blend_holds_what_a_brush_gives_its_layer()
    {
        foreach (var blend in Enum.GetValues<TerrainLayerBlend>())
        {
            var stage = new Stage();
            stage.Terrain.AddEditLayer(new() { Name = "Below", Noise = new() { Amount = 1.5f } });
            stage.Terrain.ActiveEditLayer = stage.Terrain.AddEditLayer(new() { Name = "Edit", Blend = blend, Opacity = 0.6f });
            var before = stage.Field.GetHeight(0, 0);
            var up = blend is not TerrainLayerBlend.Min;
            stage.Terrain.Sculpt(new(TerrainBrushMode.SetHeight, default, 6) { Height = before + (up ? 3 : -3), Falloff = 0 });
            Assert.Equal(before + (up ? 3 : -3), stage.Field.GetHeight(0, 0), 2e-3f);
            Assert.Equal(stage.Fresh(), stage.Heights);
        }
    }

    [Fact]
    public void Turning_every_kind_of_layer_off_gives_the_ground_and_the_paint_back_exactly()
    {
        var stage = new Stage();
        stage.Terrain.Paint(1, new(10, 10), 12, 0.7f);
        var (ground, paint) = (stage.Heights, stage.Splat.Texels.ToArray());
        stage.Terrain.ActiveEditLayer = stage.Terrain.AddEditLayer(new() { Name = "Sculpted" });
        stage.Terrain.Sculpt(Raise(new(-20, 5), 3));
        stage.Terrain.Paint(2, new(12, 12), 9);
        stage.Terrain.AddEditLayer(new() { Name = "Noise", Noise = new() { Amount = 2, Center = new(10, 10), Radius = 20 } });
        stage.Terrain.CreateRoad("Road", [new(-50, 3, -20), new(0, 6, 0), new(50, 2, 20)], 6, layer: 3);
        stage.Terrain.CreateRiver("River", [new(-50, 6, 40), new(50, 1, 45)], 8, 2, layer: 4);
        Assert.NotEqual(ground, stage.Heights);
        Assert.NotEqual(paint, stage.Splat.Texels.ToArray());
        Assert.True(stage.Splat.Sample(0, 0)[3] > 0.95f);
        var all = (stage.Heights, Paint: stage.Splat.Texels.ToArray());

        foreach (var layer in stage.Terrain.EditLayers.ToArray()) stage.Terrain.SetEditLayer(layer with { Enabled = false });
        Assert.Equal(ground, stage.Heights);
        Assert.Equal(paint, stage.Splat.Texels.ToArray());
        Assert.False(stage.Field.HasBare);
        foreach (var layer in stage.Terrain.EditLayers.Reverse().ToArray()) stage.Terrain.SetEditLayer(layer with { Enabled = true });
        Assert.Equal(all.Heights, stage.Heights);
        Assert.Equal(all.Paint, stage.Splat.Texels.ToArray());
        Assert.Throws<InvalidOperationException>(() =>
        {
            stage.Terrain.ActiveEditLayer = stage.Terrain.FindEditLayer("Road")!.Id;
            stage.Terrain.Sculpt(Raise(default, 1));
        });
    }

    [Fact]
    public void A_road_ramps_between_its_points_tilts_with_their_roll_and_clears_what_grows()
    {
        var stage = new Stage(height: 0);
        stage.Scene.Landscape = new() { Scatter = new(1, 2, 1, 90) };
        var plants = stage.Scene.PaintScatter(stage.Field, Vector2.Zero, 40, "Bush", () => new Node("Bush"));
        var road = stage.Terrain.CreateRoad("Road", [new(-40, 0, 0), new(0, 4, 0), new(40, 8, 0)], 8);
        stage.Terrain.Update();
        Assert.Equal(4 - 0.06f, stage.Field.GetHeight(0, 0), 0.02f);
        Assert.Equal(stage.Field.GetHeight(20, 3), stage.Field.GetHeight(20, -3), 0.02f);
        Assert.InRange(stage.Field.GetHeight(20, 9), 0.5f, 5.5f);
        Assert.Equal(0, stage.Field.GetHeight(20, 16));
        // Half the width and the margin of 0.75 m, to the cell.
        Assert.All(plants, plant =>
        {
            var aside = MathF.Abs(plant.Transform.Position.Z);
            if (MathF.Abs(aside - 4.75f) > 0.75f) Assert.Equal(aside > 4.75f, plant.Visible);
        });
        Assert.Contains(plants, plant => !plant.Visible);
        // Hidden by the road and not by the author, so the scene file keeps them.
        Assert.DoesNotContain("\"visible\": false", SceneSerializer.Save(stage.Scene));

        var spline = new SceneSpline(road);
        spline.SetPoint(1, spline.GetPoint(1) with { Roll = float.DegreesToRadians(10) });
        stage.Terrain.Update();
        // Positive roll leans to the right of the way, which is +Z here.
        Assert.Equal(-6 * MathF.Tan(float.DegreesToRadians(10)), stage.Field.GetHeight(0, 3) - stage.Field.GetHeight(0, -3), 0.05f);
        spline.SetPoint(1, spline.GetPoint(1) with { Scale = 2 });
        stage.Terrain.Update();
        Assert.True(stage.Field.IsBare(0f, 7.5f));

        stage.Scene.Root.Remove(road);
        stage.Terrain.Update();
        Assert.All(stage.Heights, height => Assert.Equal(0, height));
        Assert.All(plants, plant => Assert.True(plant.Visible));
    }

    [Fact]
    public void A_river_carves_a_bed_between_banks_and_its_water_carries_along_the_bend()
    {
        var stage = new Stage(height: 0);
        var river = stage.Terrain.CreateRiver("River", [new(-40, -0.3f, 0), new(0, -0.5f, 0), new(0.5f, -1, 45)], 8, 1.5f);
        stage.Terrain.Update();
        Assert.Equal(-0.35f - 1.5f, stage.Field.GetHeight(-30, 0), 0.15f);
        // The ground comes out of the water inside the edge of its mesh.
        Assert.True(stage.Field.GetHeight(-30, 3.9f) > -0.45f);
        Assert.Equal(0, stage.Field.GetHeight(-30, 20));

        river.MeshRenderer!.Mesh = new Mesh(null, PathMesh.Build(river.Components!.Path!, null)!, MeshUsage.Static);
        var water = river.Runtime.Water!;
        Assert.True(water.Refresh());
        Assert.InRange(water.CurrentAt(new(-30, 0, 0)).X, 1.4f, 1.51f);
        Assert.InRange(water.CurrentAt(new(0.5f, 0, 35)).Z, 1.4f, 1.51f);
        Assert.Equal(Vector3.Zero, water.CurrentAt(new(-30, 0, 30)));
    }

    [Fact]
    public void Moving_a_point_composes_only_the_ground_beside_its_segments_and_the_same_as_from_scratch()
    {
        var stage = new Stage(1025, height: 30);
        Vector3[] points = [.. Enumerable.Range(0, 12).Select(i => new Vector3(-440 + i * 80, 8 + i % 3 * 3, 60 * MathF.Sin(i * 1.3f)))];
        var road = stage.Terrain.CreateRoad("Road", points, 7, layer: 1);
        stage.Terrain.CreateRiver("River", [new(-300, 9, -400), new(-280, 5, 0), new(-310, 1, 400)], layer: 2);
        var spline = new SceneSpline(road);
        stage.Terrain.Update();
        var whole = stage.Terrain.LastComposition;
        List<TexelRect> changes = [];
        stage.Field.HeightsChanged += change => changes.Add(change.Rect);
        var milliseconds = new List<double>();
        for (var step = 1; step <= 20; step++)
        {
            spline.MovePoint(6, points[6] + new Vector3(0, step * 0.1f, step * 0.5f));
            stage.Terrain.Update();
            milliseconds.Add(stage.Terrain.LastComposition.Milliseconds);
            // Four segments of 80 m with their falloff, out of a square kilometre.
            Assert.InRange(stage.Terrain.LastComposition.Samples, 1, 1025 * 1025 / 12);
        }
        output.WriteLine($"First {whole.Samples} samples in {whole.Milliseconds:0.0} ms; a moved point {stage.Terrain.LastComposition.Samples} of {1025 * 1025} samples, median {milliseconds.Order().ElementAt(10):0.00} ms, slowest {milliseconds.Max():0.00} ms.");
        Assert.All(changes, rect => Assert.InRange(rect.X, 512 + 40 - 200, 512 + 40 + 200));
        Assert.Equal(stage.Fresh(), stage.Heights);
        var fresh = new SplatMap(1024, stage.Field.Origin, stage.Field.WorldSize, 5);
        fresh.Follow(stage.Field, new(0, 0, 1025, 1025), cover: true);
        Assert.Equal(fresh.Texels.ToArray(), stage.Splat.Texels.ToArray());

        changes.Clear();
        stage.Terrain.Update();
        Assert.Empty(changes);
        // Something else in the scene that moves is not a reason to look at the ground.
        stage.Scene.Root.Add(new Node("Other")).Transform.Position = Vector3.One;
        stage.Terrain.Update();
        Assert.Empty(changes);
    }

    [PhysXFact]
    public void Collision_and_navigation_follow_a_road_that_moves()
    {
        using var world = new PhysicsWorld();
        var stage = new Stage(65, height: 0);
        world.CreateHeightfield(stage.Field);
        stage.Scene.Baking = stage.Scene.Baking with { Navigation = new(CellSize: 0.5f, AgentRadius: 0.4f, MaxSlope: 45) { Terrain = true } };
        // A ditch across the terrain with walls too steep to walk.
        stage.Terrain.Sculpt(new(TerrainBrushMode.Ramp, new(0, -40), 3) { End = new(0, 40), Height = -6, EndHeight = -6, Falloff = 0 });
        stage.Scene.Navigation.Mesh = NavMeshBaker.Bake(BakeGeometry.Capture(stage.Scene, stage.Field).Navigation, stage.Scene.Baking.Navigation);
        Assert.Empty(stage.Scene.Navigation.FindPath(new(-15, 0, 0), new(15, 0, 0)));

        var road = stage.Terrain.CreateRoad("Causeway", [new(-14, 0, 10), new(14, 0, 10)], 5);
        stage.Terrain.Update();
        Assert.NotEmpty(stage.Scene.Navigation.FindPath(new(-15, 0, 0), new(15, 0, 0)));
        Assert.True(world.Raycast(new(0.2f, 20, 10.2f), -Vector3.UnitY, 60, out var hit));
        Assert.Equal(-0.06f, hit.Point.Y, 0.02f);

        road.Transform.Position += new Vector3(0, 0, -20);
        stage.Terrain.Update();
        Assert.True(world.Raycast(new(0.2f, 20, 20.2f), -Vector3.UnitY, 60, out hit));
        Assert.Equal(-6, hit.Point.Y, 0.05f);
        Assert.True(world.Raycast(new(0.2f, 20, -9.8f), -Vector3.UnitY, 60, out hit));
        Assert.Equal(-0.06f, hit.Point.Y, 0.02f);
        Assert.NotEmpty(stage.Scene.Navigation.FindPath(new(-15, 0, 0), new(15, 0, 0)));
    }

    [Fact]
    public void A_scene_file_keeps_the_layers_and_the_history_goes_through_their_sculpting_alone()
    {
        var scene = SceneEditing.NewScene(demo: false);
        var sculpted = new TerrainEditLayer { Name = "Sculpted", Blend = TerrainLayerBlend.Max };
        scene.Landscape = new() { Samples = 65, Size = 64, Height = 0, Options = new() { ChunkCells = 32 }, EditLayers = [sculpted, new() { Name = "Noise", Noise = new() }] };
        var (node, layer) = TerrainPathEditing.Create(scene, TerrainSplineKind.Road, "Road", [new(-20, 1, 0), new(20, 2, 0)], 5, 0, material: 1);
        var field = new Heightfield(new float[65 * 65], 65, 1, new(-32));
        field.Compose(null, scene.Landscape.EditLayers, scene, null);

        var history = new EditHistory(scene);
        List<string> states = [SceneSerializer.Save(scene)];
        foreach (var at in new[] { new Vector2(-20, -20), new Vector2(20, 20) })
        {
            var stroke = new TerrainStroke(scene, field, null, sculpted.Id);
            stroke.Apply(new TerrainBrush(TerrainBrushMode.Raise, at, 5) { Amount = 3 });
            Assert.True(stroke.Record(history, "Sculpt"));
            Assert.InRange(history.Steps[^1].Changes.Keys.Count(key => key.Tile is not null), 1, 4);
            states.Add(SceneSerializer.Save(scene));
        }
        foreach (var position in new[] { 1, 0, 2, 0, 1, 2 })
        {
            history.Jump(position, scene, _ => Assert.Fail("Undo went through the whole scene."), (id, sculpt) => scene.Landscape = scene.Landscape!.WithSculpt(id, sculpt));
            Assert.Equal(states[position], SceneSerializer.Save(scene));
        }
        // The same steps with a change of another kind among them go through the text of the scene.
        Assert.Equal(states[2], SceneEditState.Capture(scene) is var state ? SceneSerializer.Save(SceneSerializer.Load(state.ToSceneJson(), _ => null, _ => null)) : null);

        var loaded = SceneSerializer.Load(states[2], _ => null, _ => null);
        var again = new Heightfield(new float[65 * 65], 65, 1, new(-32));
        again.Compose(loaded.Landscape!.Sculpt, loaded.Landscape.EditLayers, loaded, null);
        Assert.Equal(field.Heights.ToArray(), again.Heights.ToArray());
        Assert.Equal((node.Id, 1), (loaded.Landscape.EditLayers![2].Spline!.Node, loaded.Landscape.EditLayers[2].Spline!.Layer!.Value));
        Assert.Equal(TerrainLayerKind.Road, loaded.Landscape.EditLayers[2].Kind);

        var arranged = scene.Landscape.MoveLayer(1, 0);
        Assert.Equal(0, arranged.EditLayers![2].Spline!.Layer);
        Assert.Null(scene.Landscape.RemoveLayer(1).EditLayers![2].Spline!.Layer);
        Assert.Equal(layer.Id, arranged.EditLayers[2].Id);
    }

    /// <summary>What a script does: a path in the scene, moved and sampled, and the collision and follower that come with it.</summary>
    private sealed class RoadWorker : Behaviour
    {
        public Node Path = null!;
        public SceneSpline Spline = null!;
        public bool Move;

        public override void Start()
        {
            Path = App.Spawn(new Node("Ramp") { Components = new() { Path = new() { Points = [new(new(0, 1, 0)), new(new(10, 1, 0))], Width = 4, Level = true, Geometry = PathGeometry.Strip, Collision = true }, MeshRenderer = new() } });
            Spline = App.GetSpline(Path)!;
        }

        public override void Update(Time time)
        {
            if (!Move) return;
            Move = false;
            Spline.MovePoint(1, new(10, 5, 0));
            Spline.AddPoint(new(20, 5, 0), scale: 1.5f);
        }
    }

    [PhysXFact]
    public void The_collision_of_a_road_follows_its_node_and_a_road_that_comes_back_has_a_new_mesh()
    {
        using var stage = new ForceStage();
        var worker = stage.App.AddBehaviour<RoadWorker>(stage.Add("Worker", new()));
        stage.Run(0.1f);
        worker.Path.Transform.Position = new(0, 2, 50);
        stage.Run(0.1f);
        Assert.Null(Hit(0));
        Assert.Equal(3, Hit(50)!.Value, 0.02f);
        worker.Path.Transform.Scale = new(1, 3, 1);
        stage.Run(0.1f);
        Assert.Equal(5, Hit(50)!.Value, 0.02f);
        var mesh = worker.Path.MeshRenderer!.Mesh!;
        stage.App.Destroy(worker.Path);
        stage.Run(0.1f);
        Assert.Null(Hit(50));
        Assert.NotSame(mesh, worker.Path.MeshRenderer.Mesh);

        float? Hit(float z) => stage.App.Physics.Raycast(new(5, 30, z), -Vector3.UnitY, 60, out var hit) ? hit.Point.Y : null;
    }

    [Fact]
    public void A_rail_without_a_mesh_leaves_the_model_of_its_node_alone()
    {
        var scene = new Scene();
        var (model, made) = (new Mesh(null, SomeMesh(), MeshUsage.Dynamic), 0);
        var rail = scene.Root.Add(new Node("Rail", model, null) { Components = new() { MeshRenderer = new(), Path = new() { Points = [new(Vector3.Zero), new(new(10, 0, 0))] } } });
        using var splines = new SceneSplines(scene, data => { made++; return new Mesh(null, data, MeshUsage.Dynamic); }, null, _ => { }, _ => { }, _ => { });
        splines.Update();
        new SceneSpline(rail).MovePoint(1, new(12, 0, 0));
        splines.Update();
        Assert.Same(model, rail.MeshRenderer!.Mesh);

        // With a mesh of its own, one that a tool puts in its place is followed too, and nothing drawn is a mesh that is gone.
        rail.Components = rail.Components! with { Path = rail.Components.Path! with { Geometry = PathGeometry.Strip } };
        splines.Update();
        var own = rail.MeshRenderer.Mesh;
        Assert.NotSame(model, own);
        rail.Components = rail.Components with { Path = rail.Components.Path with { Width = 9 } };
        rail.MeshRenderer.Mesh = new Mesh(null, SomeMesh(), MeshUsage.Dynamic);
        splines.Adopt(rail);
        new SceneSpline(rail).MovePoint(1, new(20, 0, 0));
        splines.Update();
        Assert.Equal(20, rail.MeshRenderer.Mesh!.Source!.Vertices.Max(vertex => vertex.Position.X), 0.1f);
        rail.Components = rail.Components with { Path = null };
        splines.Update();
        Assert.Null(rail.MeshRenderer.Mesh);
        Assert.Equal(2, made);

        static MeshData SomeMesh() => PathMesh.Build(new() { Geometry = PathGeometry.Strip, Points = [new(Vector3.Zero), new(Vector3.UnitZ)] }, null)!;
    }

    [Fact]
    public void A_road_that_is_refused_leaves_no_node_and_roads_that_stand_cost_no_garbage()
    {
        var stage = new Stage(65, 0);
        Assert.ThrowsAny<ArgumentException>(() => stage.Terrain.CreateRoad("Lane", [new(-20, 1, 0), new(20, 1, 0)], layer: 99));
        Assert.ThrowsAny<ArgumentException>(() => stage.Terrain.CreateRiver("Brook", [new(-20, 1, 0), new(20, 1, 0)], layer: -1));
        Assert.Empty(stage.Scene.Root.Children);
        stage.Terrain.CreateRoad("Lane", [new(-20, 1, 0), new(20, 1, 0)]);
        for (var i = 0; i < 5; i++) stage.Terrain.Update();
        var other = new Node("Other");
        Assert.Equal(0, Garbage.Of(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                // The terrain looks again for what its roads clear whenever a node changes, also one elsewhere.
                other.Name = "Another";
                stage.Terrain.Update();
            }
        }));
    }

    [Fact]
    public void In_the_browser_what_a_road_clears_is_solid_again_when_the_road_is_turned_off()
    {
        var stage = new Stage(65, 0);
        var rock = stage.Scene.Root.Add(new Node("Rock") { ScatterGroup = "Rocks", Components = new() { Body = new() { Motion = BodyMotion.Static, Shape = BodyShape.Box } } });
        var physics = new WebPhysics(() => [stage.Scene]);
        Assert.True(Hit());
        var road = stage.Terrain.CreateRoad("Lane", [new(-20, 0, 0), new(20, 0, 0)]);
        stage.Terrain.Update();
        Assert.False(rock.Visible || Hit());
        stage.Terrain.SetEditLayer(stage.Terrain.EditLayers[0] with { Enabled = false });
        stage.Terrain.Update();
        Assert.True(rock.Visible && Hit());

        bool Hit() => physics.Raycast(new(new(0, 10, 0), -Vector3.UnitY), 30) is not null;
    }

    [PhysXFact]
    public void A_script_moves_the_points_of_a_spline_and_its_mesh_and_collision_follow_in_the_same_frame()
    {
        using var stage = new ForceStage();
        var worker = stage.App.AddBehaviour<RoadWorker>(stage.Add("Worker", new()));
        stage.Run(0.1f);
        Assert.Equal(1, Height(9), 0.02f);
        Assert.Null(Hit(15));
        var mesh = worker.Path.MeshRenderer!.Mesh;
        worker.Move = true;
        stage.Run(1.5f / 60);
        Assert.Same(mesh, worker.Path.MeshRenderer.Mesh);
        Assert.Equal(5, Height(15), 0.4f);
        Assert.InRange(Height(9), 4, 5.1f);
        Assert.Equal(5, worker.Spline.PositionAt(worker.Spline.Length).Y, 0.01f);
        Assert.Equal(3, worker.Spline.PointCount);
        Assert.Equal(1, MathF.Abs(worker.Spline.FrameAt(1).Right.Z), 0.01f);
        Assert.Equal(new Vector3(20, 5, 0), worker.Spline.PointPosition(2));
        Assert.InRange(worker.Spline.Project(new(15, 9, 0)).Distance, 3.6f, 4.1f);
        Assert.Throws<ArgumentException>(() => worker.Spline.MovePoint(1, worker.Spline.PointPosition(0)));
        worker.Path.Components = worker.Path.Components! with { Path = null };
        Assert.Null(stage.App.GetSpline(worker.Path));
        stage.Run(0.1f);
        // Neither the strip nor the mesh made for it stay behind.
        Assert.Null(Hit(15));
        Assert.Null(worker.Path.MeshRenderer.Mesh);

        Vector3? Hit(float x) => stage.App.Physics.Raycast(new(x, 30, 0.3f), -Vector3.UnitY, 60, out var hit) ? hit.Point : null;
        float Height(float x) => Hit(x)!.Value.Y;
    }

    [Fact]
    public void Settings_that_cannot_work_are_refused()
    {
        var terrain = new Stage(65).Terrain;
        foreach (var layer in new TerrainEditLayer[]
        {
            new() { Name = "" }, new() { Opacity = 1.1f }, new() { Noise = new() { Scale = 0 } }, new() { Stamp = new("") }, new() { Noise = new(), Stamp = new("a.png") },
            new() { Spline = new(Guid.NewGuid()) { Layer = 9 } }, new() { Spline = new(Guid.NewGuid()) { Falloff = float.NaN } },
        }) Assert.ThrowsAny<ArgumentException>(() => terrain.AddEditLayer(layer));
        Assert.Throws<ArgumentException>(() => terrain.ActiveEditLayer = Guid.NewGuid());
        Assert.Empty(terrain.EditLayers);
        // A spline that is not there, or not any more, shapes nothing.
        terrain.AddEditLayer(new() { Spline = new(Guid.NewGuid()) });
        terrain.Update();
    }
}
