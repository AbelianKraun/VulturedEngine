using System.Numerics;
using System.Text.Json;
using Vultured.Physics;

namespace Vultured.Tests;

[Collection("Physics")]
public class TerrainSculptTests
{
    private static Heightfield Flat(int samples = 65, float height = 0) =>
        new([.. Enumerable.Repeat(height, samples * samples)], samples, 1, new(-(samples - 1) / 2f));

    private static Heightfield Hills(int samples = 129, float size = 128) =>
        Heightfield.FromNormalized(HeightmapGenerator.Fbm(samples, 11), samples, size, 20, -5);

    private static void Same(ReadOnlySpan<float> expected, ReadOnlySpan<float> actual, float tolerance = 1f / 4096)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++) Assert.Equal(expected[i], actual[i], tolerance);
    }

    [Fact]
    public void Each_brush_shapes_the_ground_as_it_says()
    {
        var field = Flat();
        field.Apply(new(TerrainBrushMode.Raise, new(0, 0), 8) { Amount = 3 });
        Assert.Equal(3, field.GetHeight(0, 0), 1e-3f);
        Assert.InRange(field.GetHeight(4, 0), 1, 2);
        Assert.Equal(0, field.GetHeight(9, 0));
        Assert.Equal((0, 3), (field.MinHeight, field.MaxHeight));

        field.Apply(new(TerrainBrushMode.Lower, new(0, 0), 8) { Amount = 5, Falloff = 0 });
        Assert.Equal(-2, field.GetHeight(0, 0), 1e-3f);
        Assert.Equal(-5, field.MinHeight, 0.1f);
        field.ResetHeights();
        Assert.All(field.Heights.ToArray(), height => Assert.Equal(0, height));
        Assert.Equal((0, 0), (field.MinHeight, field.MaxHeight));

        field.Apply(new(TerrainBrushMode.SetHeight, new(-10, 0), 4) { Height = 2.5f, Falloff = 0 });
        Assert.Equal(2.5f, field.GetHeight(-10, 0));
        // Flatten takes the height in the middle and spreads it.
        field.Apply(new(TerrainBrushMode.Flatten, new(-10, 0), 8) { Falloff = 0 });
        Assert.Equal(2.5f, field.GetHeight(-17, 0));

        field.Apply(new(TerrainBrushMode.Ramp, new(-10, 0), 2) { End = new(10, 0), Falloff = 0 });
        Assert.Equal(1.25f, field.GetHeight(0, 0), 1e-3f);
        Assert.Equal(1.25f, field.GetHeight(0, 1), 1e-3f);
        Assert.Equal(0, field.GetHeight(0, 3));

        field.ResetHeights();
        field.Apply(new(TerrainBrushMode.Noise, new(0, 0), 20) { Amount = 2, Scale = 6, Falloff = 0 });
        Assert.True(field.MaxHeight > 0.5f && field.MinHeight < -0.5f, $"{field.MinHeight} to {field.MaxHeight}");
        var rough = Roughness(field);
        field.Apply(new(TerrainBrushMode.Sharpen, new(0, 0), 20) { Falloff = 0 });
        Assert.True(Roughness(field) > rough);
        for (var i = 0; i < 5; i++) field.Apply(new(TerrainBrushMode.Smooth, new(0, 0), 20) { Falloff = 0 });
        Assert.True(Roughness(field) < rough / 2);

        field.ResetHeights();
        // A ramp image: dark on the left, bright on the right.
        var stamp = new TerrainStamp([0, 1, 0, 1], 2);
        field.Apply(new(TerrainBrushMode.Stamp, new(0, 0), 10) { Amount = 4, Falloff = 0, Stamp = stamp });
        Assert.Equal(1, field.GetHeight(-5, 0), 1e-3f);
        Assert.Equal(3, field.GetHeight(5, 0), 1e-3f);
        field.ResetHeights();
        field.Apply(new(TerrainBrushMode.Stamp, new(0, 0), 10) { Amount = 4, Falloff = 0, Stamp = stamp, Rotation = 90 });
        Assert.Equal(1, field.GetHeight(0, -5), 1e-2f);
        Assert.Equal(3, field.GetHeight(0, 5), 1e-2f);

        static float Roughness(Heightfield field)
        {
            var sum = 0f;
            for (var z = 25; z < 40; z++)
            for (var x = 25; x < 40; x++) sum += MathF.Abs(4 * field[x, z] - field[x - 1, z] - field[x + 1, z] - field[x, z - 1] - field[x, z + 1]);
            return sum;
        }
    }

    [Fact]
    public void Every_falloff_curve_goes_from_full_in_the_middle_to_nothing_at_the_rim()
    {
        foreach (var curve in Enum.GetValues<TerrainFalloff>())
        {
            var brush = new TerrainBrush(TerrainBrushMode.Raise, default, 1) { Curve = curve };
            var last = 1f;
            for (var distance = 0f; distance <= 1.001f; distance += 0.05f)
            {
                var strength = brush.Profile(distance);
                Assert.InRange(strength, 0, last);
                last = strength;
            }
            Assert.Equal((1, 0), (brush.Profile(0), brush.Profile(1)));
            Assert.Equal(1, (brush with { Falloff = 0 }).Profile(0.99f));
        }
    }

    [Fact]
    public void A_brush_with_a_wrong_or_missing_value_leaves_the_ground_alone()
    {
        var field = Flat();
        Assert.Throws<ArgumentOutOfRangeException>(() => field.Apply(new(TerrainBrushMode.Raise, new(float.NaN, 0), 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => field.Apply(new(TerrainBrushMode.Raise, default, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => field.Apply(new(TerrainBrushMode.Raise, default, 1) { Strength = 2 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => field.Apply(new(TerrainBrushMode.Raise, default, 1) { Amount = float.PositiveInfinity }));
        Assert.Throws<ArgumentException>(() => field.Apply(new(TerrainBrushMode.SetHeight, default, 1)));
        Assert.Throws<ArgumentException>(() => field.Apply(new(TerrainBrushMode.Ramp, default, 1)));
        Assert.Throws<ArgumentException>(() => field.Apply(new(TerrainBrushMode.Stamp, default, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => field.ReadHeights(new(60, 0, 10, 1)));
        Assert.Throws<ArgumentException>(() => field.WriteHeights(new(0, 0, 2, 2), [1, 2, 3]));
        Assert.Throws<ArgumentOutOfRangeException>(() => field.WriteHeights(new(0, 0, 1, 1), [float.NaN]));
        field.Apply(new(TerrainBrushMode.Raise, new(500, 500), 5)); // Off the terrain.
        Assert.Equal(0, field.HeightsVersion);
        Assert.Null(field.Sculpt);
    }

    [Fact]
    public void Written_heights_come_back_and_only_they_are_reported()
    {
        var field = Hills();
        var original = field.Heights.ToArray();
        List<HeightChange> changes = [];
        field.HeightsChanged += changes.Add;
        var rect = field.SamplesIn(new(-3, 4), new(2, 6));
        Assert.Equal(new TexelRect(61, 68, 6, 3), rect);
        var wanted = field.ReadHeights(rect).Select((height, i) => height + i * 0.1f + 0.05f).ToArray();
        field.WriteHeights(rect, wanted);
        Same(wanted, field.ReadHeights(rect));
        var change = Assert.Single(changes);
        Assert.Equal(rect, change.Rect);
        Same(original.AsSpan(68 * 129 + 61, 6), change.Before.AsSpan(0, 6), 0);
        for (var i = 0; i < original.Length; i++)
            if (i % 129 is < 61 or > 66 || i / 129 is < 68 or > 70) Assert.Equal(original[i], field.Heights[i]);
        Assert.Equal((field.Heights.ToArray().Min(), field.Heights.ToArray().Max()), (field.MinHeight, field.MaxHeight));
    }

    [Fact]
    public void A_stroke_keeps_the_tiles_it_does_not_touch_and_undo_moves_only_its_ground()
    {
        var field = Hills();
        field.Apply(new(TerrainBrushMode.Raise, new(-40, -40), 6));
        var first = field.Sculpt!;
        var before = field.Heights.ToArray();
        field.Apply(new(TerrainBrushMode.Lower, new(40, 40), 6));
        var second = field.Sculpt!;
        Assert.True(second.TileCount > first.TileCount);
        foreach (var tile in first.Touched) Assert.True(TerrainSculpt.Same(first, second, tile));

        List<TexelRect> changes = [];
        field.HeightsChanged += change => changes.Add(change.Rect);
        field.Sculpt = first;
        Same(before, field.Heights, 0);
        Assert.InRange(Assert.Single(changes).Width, 9, 13);
        field.Sculpt = second;
        field.Sculpt = null;
        Same(Hills().Heights, field.Heights, 0);
    }

    [Fact]
    public void A_scene_file_brings_the_same_ground_back_whatever_the_number_of_strokes()
    {
        var field = Hills();
        var random = new Random(3);
        for (var i = 0; i < 60; i++)
            field.Apply(new((TerrainBrushMode)random.Next(3), new(random.Next(-20, 20), random.Next(-20, 20)), random.Next(2, 9)) { Amount = random.NextSingle() * 3 });

        var scene = new Scene { Landscape = new() { Samples = 129, Size = 128, Sculpt = field.Sculpt } };
        var json = SceneSerializer.Save(scene);
        var loaded = SceneSerializer.Load(json, _ => null, _ => null).Landscape!.Sculpt!;
        var again = Hills();
        again.Sculpt = loaded;
        Same(field.Heights, again.Heights, 0);
        Assert.Equal(JsonSerializer.Serialize(field.Sculpt), JsonSerializer.Serialize(loaded));
        // About 2000 samples moved: 60 strokes take no more room than their ground.
        Assert.InRange(json.Length, 2000, 14000);
        Assert.DoesNotContain("sculpt", SceneSerializer.Save(new Scene { Landscape = new() }));

        Assert.Throws<InvalidDataException>(() => TerrainSculpt.FromText(129, [(0, "nonsense!")]).Units(0).Length);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TerrainSculpt>("""{"samples":129,"tiles":{"900":"AA"}}"""));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TerrainSculpt>("""{"samples":0,"tiles":{}}"""));
    }

    [Fact]
    public void Tiles_hold_the_largest_differences_exactly()
    {
        var random = new Random(1);
        var units = Enumerable.Range(0, 1024).Select(i => i % 7 == 0 ? (i % 2 == 0 ? 819_200_000 : -819_200_000) : random.Next(-100_000, 100_000)).ToArray();
        Assert.Equal(units, TerrainSculpt.Decode(TerrainSculpt.Encode(units)));
    }

    [Fact]
    public void Drawn_chunks_follow_an_edit_as_if_built_anew()
    {
        var field = Hills();
        var geometry = new TerrainGeometry(field, 32);
        var random = new Random(5);
        for (var i = 0; i < 25; i++)
        {
            var changed = new TexelRect();
            void Note(HeightChange change) => changed = change.Rect;
            field.HeightsChanged += Note;
            field.Apply(new(TerrainBrushMode.Raise, new(random.Next(-64, 64), random.Next(-64, 64)), random.Next(1, 30)) { Amount = random.Next(-9, 9), Falloff = 0.5f });
            field.HeightsChanged -= Note;
            geometry.Update(field, changed);
        }
        var fresh = new TerrainGeometry(field, 32);
        var grid = 33 * 33;
        for (var chunk = 0; chunk < fresh.Chunks.Length; chunk++)
        {
            var start = chunk * fresh.VerticesPerChunk;
            Assert.Equal(fresh.Vertices.AsSpan(start, grid).ToArray(), geometry.Vertices.AsSpan(start, grid).ToArray());
            Assert.Equal((fresh.Chunks[chunk].MinY, fresh.Chunks[chunk].MaxY), (geometry.Chunks[chunk].MinY, geometry.Chunks[chunk].MaxY));
            // The skirts reach at least as deep as this chunk and its neighbours need.
            Assert.True(geometry.Vertices[start].Position.Y - geometry.Vertices[start + grid].Position.Y >= 0.5f);
        }
        Assert.Equal(fresh.LodErrors, geometry.LodErrors);
        Assert.Empty(geometry.Update(field, default));
        // A small edit in the middle of a chunk leaves the others alone.
        Assert.Equal([5], geometry.Update(field, new(40, 40, 10, 10)));
        Assert.Equal([0, 1, 4, 5], geometry.Update(field, new(32, 32, 1, 1)).Order());
    }

    [Fact]
    public void Layers_follow_an_edit_as_if_painted_anew()
    {
        var settings = new LandscapeSettings
        {
            Samples = 129, Size = 128, Height = 20, BaseHeight = -5, Options = new() { ChunkCells = 32, SplatResolution = 128, AlpineMaterials = true },
            Brushes = [new(1, new(5, 5), 12, 0.7f, 0.5f), new(3, new(20, -10), 9, 1, 0.2f)],
        };
        var field = Hills();
        var live = settings.BuildSplat(field);
        var random = new Random(9);
        field.HeightsChanged += change => live.Follow(field, change.Rect);
        for (var i = 0; i < 12; i++) field.Apply(new(TerrainBrushMode.Raise, new(random.Next(-60, 60), random.Next(-60, 60)), random.Next(2, 15)) { Amount = random.Next(-9, 14) });
        var fresh = settings.BuildSplat(field);
        for (var slice = 0; slice < fresh.SliceCount; slice++) Assert.Equal(fresh.Slice(slice).ToArray(), live.Slice(slice).ToArray());
        for (var layer = 0; layer < 4; layer++) Assert.Equal(fresh.Coverage(layer), live.Coverage(layer), 1e-4f);

        // A map no rules painted belongs to whoever painted it.
        var own = new SplatMap(32, field.Origin, field.WorldSize);
        own.Paint(2, default, 30, 1, 0);
        own.Follow(field, new(0, 0, 129, 129));
        Assert.Equal(1, own.Sample(2, 0, 0));
    }

    [Fact]
    public void Navigation_baked_again_around_an_edit_equals_a_whole_bake()
    {
        var field = Hills(65, 64);
        var scene = new Scene();
        var obstacle = scene.Root.Add(new Node("Wall"));
        obstacle.Components = new() { Body = new() { Motion = BodyMotion.Static, Shape = BodyShape.Box, BoxSize = new(6, 40, 1) } };
        scene.Baking = scene.Baking with { Navigation = new(CellSize: 0.5f, AgentRadius: 0.6f, MaxSlope: 35) { Terrain = true } };
        scene.Navigation.Mesh = Bake();
        var terrain = new SceneTerrain(scene, () => new TerrainLayerTests.FakeGround(field, new SplatMap(32, field.Origin, field.WorldSize)), null);
        var mesh = scene.Navigation.Mesh;
        var random = new Random(2);
        for (var i = 0; i < 30; i++)
        {
            terrain.Sculpt(new(i % 3 == 2 ? TerrainBrushMode.Smooth : TerrainBrushMode.Raise, new(random.Next(-32, 32), random.Next(-32, 32)), random.Next(1, 8)) { Amount = random.Next(-6, 6) });
            terrain.Update();
            var fresh = Bake();
            Assert.Same(mesh, scene.Navigation.Mesh);
            Assert.Equal(fresh.Polygons.Length, mesh.Polygons.Length);
            Assert.Equal(Links(fresh), Links(mesh));
        }
        Assert.Equal(Bake().Contours.Length, mesh.Contours.Length);
        // Two places reach each other exactly when a whole bake says so.
        var whole = Bake();
        for (var i = 0; i < 40; i++)
        {
            Vector3 a = whole.Polygons[random.Next(whole.Polygons.Length)].Center, b = whole.Polygons[random.Next(whole.Polygons.Length)].Center;
            Assert.Equal(whole.FindPath(a, b).Length > 0, mesh.FindPath(a, b).Length > 0);
        }

        NavMesh Bake() => NavMeshBaker.Bake(BakeGeometry.Capture(scene, field).Navigation, scene.Baking.Navigation);

        // Each polygon by its corners with the middles of its neighbours, in an order of its own.
        static string[] Links(NavMesh mesh) => [.. mesh.Polygons.Select(polygon =>
            string.Join(";", polygon.Vertices) + "|" + string.Join(";", polygon.Neighbors.Select(n => n < 0 ? "-" : mesh.Polygons[n].Center.ToString()))).Order()];
    }

    [Fact]
    public void An_agent_finds_a_way_that_a_ramp_opens_and_loses_it_with_a_trench()
    {
        // A step two metres high across the field.
        var heights = new float[65 * 65];
        for (var i = 0; i < heights.Length; i++) heights[i] = i % 65 > 32 ? 2 : 0;
        var field = new Heightfield(heights, 65, 1, new(-32));
        var scene = new Scene();
        scene.Baking = scene.Baking with { Navigation = new(CellSize: 0.5f) { Terrain = true } };
        scene.Navigation.Mesh = NavMeshBaker.Bake(BakeGeometry.Capture(scene, field).Navigation, scene.Baking.Navigation);
        var terrain = new SceneTerrain(scene, () => new TerrainLayerTests.FakeGround(field, new SplatMap(32, field.Origin, field.WorldSize)), null);
        Vector3 low = new(-10, 0, 0), high = new(10, 2, 0);
        Assert.Empty(scene.Navigation.FindPath(low, high));

        terrain.Sculpt(new(TerrainBrushMode.Ramp, new(-6, 0), 4) { End = new(4, 0), Falloff = 0.3f });
        terrain.Update();
        Assert.NotEmpty(scene.Navigation.FindPath(low, high));

        terrain.Sculpt(new(TerrainBrushMode.Ramp, new(-3, -40), 1.5f) { End = new(-3, 40), Height = -5, EndHeight = -5, Falloff = 0 });
        terrain.Update();
        Assert.Empty(scene.Navigation.FindPath(low, high));
    }

    [PhysXFact]
    public void Collision_follows_and_what_stands_on_rising_ground_rides_up()
    {
        using var world = new PhysicsWorld();
        var field = Flat();
        world.CreateHeightfield(field);
        var ball = world.CreateDynamic(new ColliderShape.Sphere(0.4f), new(0, 0.4f, 0));
        var apart = world.CreateDynamic(new ColliderShape.Sphere(0.4f), new(20, 0.4f, 20));
        for (var i = 0; i < 200; i++) world.Advance(1 / 60f);

        // Flat ground has no range of heights of its own, and still takes a gentle rise.
        field.Apply(new(TerrainBrushMode.Raise, default, 10) { Amount = 0.3f, Falloff = 0.5f });
        Assert.True(world.Raycast(new(0.5f, 50, 0.5f), -Vector3.UnitY, 100, out var hit));
        Assert.Equal(0.3f, hit.Point.Y, 0.002f);
        field.Apply(new(TerrainBrushMode.Raise, default, 10) { Amount = 6, Falloff = 0.5f });
        Assert.Equal(6.7f, ball.Position.Y, 0.05f);
        Assert.Equal(0.4f, apart.Position.Y, 0.05f);
        for (var i = 0; i < 60; i++) world.Advance(1 / 60f);
        Assert.Equal(6.7f, ball.Position.Y, 0.06f);
        for (var x = -12f; x <= 12; x += 1.7f)
        {
            Assert.True(world.Raycast(new(x, 50, 2.3f), -Vector3.UnitY, 100, out hit));
            Assert.Equal(field.GetHeight(x, 2.3f), hit.Point.Y, 0.12f);
        }

        // Past the range the field had, and away again: the sleeping ball falls.
        field.Apply(new(TerrainBrushMode.Lower, default, 10) { Amount = 40, Falloff = 0.5f });
        Assert.True(world.Raycast(new(0.5f, 50, 0.5f), -Vector3.UnitY, 100, out hit));
        Assert.Equal(-33.7f, hit.Point.Y, 0.01f);
        for (var i = 0; i < 60; i++) world.Advance(1 / 60f);
        Assert.True(ball.Position.Y < 3, $"The ball is at {ball.Position}.");
    }

    [Fact]
    public void Marks_are_smoothed_and_placed_objects_move_with_the_ground()
    {
        var field = Flat();
        var scene = new Scene { Landscape = new() { Scatter = new(1, 2, 1, 90) } };
        var terrain = new SceneTerrain(scene, () => new TerrainLayerTests.FakeGround(field, new SplatMap(32, field.Origin, field.WorldSize)), null);
        var plants = scene.PaintScatter(field, Vector2.Zero, 20, "Bush", () => new Node("Bush"));
        var own = scene.Root.Add(new Node("Placed by hand"));
        scene.GroundMarks.Enabled = true;
        scene.GroundMarks.Host = new() { Terrain = () => new TerrainLayerTests.FakeGround(field, new SplatMap(32, field.Origin, field.WorldSize)) };
        var mud = new SurfaceMarks { Depth = 0.2f };
        Assert.True(scene.GroundMarks.Stamp(new(new(0, 0, 0), new(1, 1)) { Marks = mud }));
        Assert.True(scene.GroundMarks.Stamp(new(new(15, 0, 0), new(1, 1)) { Marks = mud }));

        terrain.Sculpt(new(TerrainBrushMode.Raise, default, 10) { Amount = 2 });
        Assert.Equal(0, scene.GroundMarks.DepthAt(new(0, 2, 0)));
        Assert.NotEqual(0, scene.GroundMarks.DepthAt(new(15, 0, 0)));
        Assert.All(plants, plant => Assert.Equal(field.GetHeight(plant.Transform.Position.X, plant.Transform.Position.Z), plant.Transform.Position.Y, 0.01f));
        Assert.Contains(plants, plant => plant.Transform.Position.Y > 1);
        Assert.Equal(0, own.Transform.Position.Y);
    }

    [Fact]
    public void A_sixteen_bit_image_makes_the_same_ground_again()
    {
        var field = Hills();
        field.Apply(new(TerrainBrushMode.Raise, default, 30) { Amount = 12 });
        var range = field.MaxHeight - field.MinHeight;
        foreach (var heights in new[] { HeightmapLoader.DecodePng(HeightmapWriter.EncodePng(field), out var samples), HeightmapLoader.DecodeRaw16(HeightmapWriter.Encode(field, "a.r16"), out _) })
        {
            Assert.Equal(129, samples);
            Same(field.Heights, Heightfield.FromNormalized(heights, 129, 128, range, field.MinHeight).Heights, range / 65535);
        }
        Assert.Throws<ArgumentException>(() => HeightmapWriter.Encode(field, "a.jpg"));
    }

    [Fact]
    public void Resampling_keeps_the_shape()
    {
        var field = Flat(65);
        field.Apply(new(TerrainBrushMode.Raise, default, 20) { Amount = 5 });
        var fine = new Heightfield(new float[129 * 129], 129, 0.5f, new(-32)) { Sculpt = field.Sculpt };
        var coarse = new Heightfield(new float[33 * 33], 33, 2, new(-32)) { Sculpt = field.Sculpt };
        for (var x = -30f; x <= 30; x += 3.3f)
        {
            Assert.Equal(field.GetHeight(x, 4), fine.GetHeight(x, 4), 0.05f);
            Assert.Equal(field.GetHeight(x, 4), coarse.GetHeight(x, 4), 0.4f);
        }
        Assert.Equal(129, fine.Sculpt!.Samples);
    }

    [Fact]
    public void Two_edits_far_apart_cost_only_their_own_ground()
    {
        var field = Hills();
        List<TexelRect> changes = [];
        field.HeightsChanged += change => changes.Add(change.Rect);
        var before = field.Heights.ToArray();
        field.Apply(new(TerrainBrushMode.Raise, new(-55, -55), 4));
        var one = field.Sculpt!;
        field.Apply(new(TerrainBrushMode.Raise, new(55, 55), 4));
        changes.Clear();
        // Undo of both at once, as a script does that takes everything back.
        field.Sculpt = null;
        Assert.Equal(2, changes.Count);
        Assert.All(changes, rect => Assert.InRange(rect.Width * rect.Height, 1, 100));
        Same(before, field.Heights, 0);
        field.Sculpt = one;

        var scene = new Scene();
        scene.Baking = scene.Baking with { Navigation = new(CellSize: 0.5f, AgentRadius: 0.6f, MaxSlope: 60) { Terrain = true } };
        scene.Navigation.Mesh = NavMeshBaker.Bake(BakeGeometry.Capture(scene, field).Navigation, scene.Baking.Navigation);
        var terrain = new SceneTerrain(scene, () => new TerrainLayerTests.FakeGround(field, new SplatMap(32, field.Origin, field.WorldSize)), null);
        var middle = scene.Navigation.Mesh.Polygons.Single(polygon => Vector2.Distance(new(polygon.Center.X, polygon.Center.Z), new(0.25f, 0.25f)) < 0.1f);
        terrain.Sculpt(new(TerrainBrushMode.Raise, new(-40, 40), 3));
        terrain.Sculpt(new(TerrainBrushMode.Raise, new(40, -40), 3));
        terrain.Update();
        // A polygon that was baked again is another object.
        Assert.Contains(scene.Navigation.Mesh.Polygons, polygon => ReferenceEquals(polygon, middle));
        Assert.Equal(NavMeshBaker.Bake(BakeGeometry.Capture(scene, field).Navigation, scene.Baking.Navigation).Polygons.Length, scene.Navigation.Mesh.Polygons.Length);
    }

    [Fact]
    public void Regions_join_when_they_touch_and_never_grow_in_number_without_end()
    {
        var regions = new TexelRegions();
        regions.Add(new(0, 0, 4, 4));
        regions.Add(new(100, 100, 4, 4));
        regions.Add(new(4, 0, 4, 4));
        Assert.Equal([new(100, 100, 4, 4), new(0, 0, 8, 4)], regions.Take());
        Assert.True(regions.IsEmpty);
        TexelRect[] many = [.. Enumerable.Range(0, 400).Select(i => new TexelRect(i % 20 * 10, i / 20 * 10, 3, 3))];
        foreach (var rect in many) regions.Add(rect);
        var kept = regions.Take();
        Assert.InRange(kept.Length, 1, 32);
        Assert.All(many, rect => Assert.Contains(kept, region => region.Union(rect) == region));
    }

    [Fact]
    public void An_edit_wider_than_a_bake_may_be_leaves_navigation_alone()
    {
        var field = Flat();
        var scene = new Scene();
        scene.Baking = scene.Baking with { Navigation = new(CellSize: 0.02f) { Terrain = true } };
        // Baked before it took the terrain in, with cells far too small for all of it.
        scene.Navigation.Mesh = NavMeshBaker.Bake([new(new(0, 0, 0), new(0, 0, 1), new(1, 0, 0))], scene.Baking.Navigation);
        var polygons = scene.Navigation.Mesh.Polygons;
        var terrain = new SceneTerrain(scene, () => new TerrainLayerTests.FakeGround(field, new SplatMap(32, field.Origin, field.WorldSize)), null);
        terrain.Sculpt(new(TerrainBrushMode.Raise, default, 60));
        terrain.Update();
        Assert.Same(polygons, scene.Navigation.Mesh.Polygons);
    }

    [Fact]
    public void Navigation_follows_holes_and_a_terrain_of_another_size()
    {
        var field = Flat();
        var scene = new Scene();
        scene.Baking = scene.Baking with { Navigation = new(CellSize: 0.5f, AgentRadius: 0) { Terrain = true } };
        scene.Navigation.Mesh = NavMeshBaker.Bake(BakeGeometry.Capture(scene, field).Navigation, scene.Baking.Navigation);
        var terrain = new SceneTerrain(scene, () => new TerrainLayerTests.FakeGround(field, new SplatMap(32, field.Origin, field.WorldSize)), null);
        terrain.Update();
        var whole = scene.Navigation.Mesh.Polygons.Length;
        terrain.CutHole(default, 3);
        terrain.Update();
        Assert.Equal(whole - field.Holes.Count * 4, scene.Navigation.Mesh.Polygons.Length);

        field = new Heightfield(new float[33 * 33], 33, 1, new(-16));
        terrain.Update();
        Assert.Equal(64 * 64, scene.Navigation.Mesh.Polygons.Length);
    }
}
