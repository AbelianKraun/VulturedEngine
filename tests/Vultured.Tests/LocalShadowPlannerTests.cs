using System.Numerics;
using System.Text.Json;
using Vultured.Editor;

namespace Vultured.Tests;

public class LocalShadowPlannerTests
{
    [Fact]
    public void Atlas_tiles_never_overlap_while_lights_come_and_go()
    {
        var atlas = new ShadowAtlas();
        var random = new Random(7);
        var placed = new List<ShadowTile>();
        for (var step = 0; step < 4000; step++)
        {
            if (placed.Count > 0 && random.Next(5) < 2)
            {
                var index = random.Next(placed.Count);
                atlas.Free(placed[index]);
                placed.RemoveAt(index);
            }
            else if (atlas.Allocate(ShadowAtlas.MinTile << random.Next(6)) is { } tile)
            {
                AssertInside(tile);
                Assert.DoesNotContain(placed, other => Overlap(other, tile));
                placed.Add(tile);
            }
            Assert.True(placed.Sum(tile => (long)tile.Size * tile.Size) <= ShadowAtlas.Capacity);
        }

        foreach (var tile in placed) atlas.Free(tile);
        for (var layer = 0; layer < ShadowAtlas.Layers; layer++)
            Assert.Equal(new ShadowTile(layer, 0, 0, ShadowAtlas.LayerSize), atlas.Allocate(ShadowAtlas.LayerSize));
        Assert.Null(atlas.Allocate(ShadowAtlas.MinTile));
    }

    [Fact]
    public void Plan_keeps_tiles_apart_and_inside_the_budget_when_every_light_wants_the_largest_map()
    {
        var planner = new LocalShadowPlanner();
        var settings = new SceneRendering { SpotShadowBudget = 16 };
        var shadow = new LightShadow(true, PointShadowResolution.High);
        var points = Enumerable.Range(0, 6).Select(i => new PointLight(new(i, 0, 0), Vector3.One) { Shadow = shadow }).ToArray();
        var random = new Random(3);
        for (var frame = 0; frame < 200; frame++)
        {
            var spots = Enumerable.Range(0, random.Next(24)).Select(_ => Spot(new(random.Next(-80, 80), 3, 0), shadow)).ToArray();
            var rects = Enumerable.Range(0, random.Next(6)).Select(i => Rect(new(i, 2, 1), shadow)).ToArray();
            planner.Plan(points, spots, rects, Vector3.Zero, settings);

            Assert.Equal(LocalShadowMath.PointCapacity, planner.Points);
            Assert.InRange(planner.Cones, 0, 16);
            Assert.InRange(planner.LayersUsed, 1, ShadowAtlas.Layers);
            var tiles = planner.Slots.Where(slot => slot.Active).SelectMany(slot => slot.Tiles).ToArray();
            for (var i = 0; i < tiles.Length; i++)
            {
                AssertInside(tiles[i]);
                for (var j = i + 1; j < tiles.Length; j++) Assert.False(Overlap(tiles[i], tiles[j]));
            }
        }
    }

    [Fact]
    public void Budget_goes_to_the_strongest_spot_and_area_lights_together()
    {
        var planner = new LocalShadowPlanner();
        var shadow = new LightShadow(true);
        SpotLight[] spots = [Spot(new(0, 9, 0), shadow), Spot(new(0, 2, 0), shadow), Spot(new(0, 1, 0), default)];
        RectLight[] rects = [Rect(new(0, 3, 0), shadow)];
        var settings = new SceneRendering { SpotShadowBudget = 2 };
        planner.Plan([], spots, rects, Vector3.Zero, settings);
        Assert.Equal(2, planner.Cones);
        Assert.Equal(0, planner.SlotNumber(ShadowLightKind.Spot, 0));
        Assert.NotEqual(0, planner.SlotNumber(ShadowLightKind.Spot, 1));
        Assert.Equal(0, planner.SlotNumber(ShadowLightKind.Spot, 2));
        Assert.NotEqual(0, planner.SlotNumber(ShadowLightKind.Area, 0));

        settings.SpotShadowBudget = 0;
        planner.Plan([], spots, rects, Vector3.Zero, settings);
        Assert.Equal(0, planner.Cones);
        Assert.Equal(0, planner.SlotNumber(ShadowLightKind.Spot, 1));
    }

    [Theory]
    [InlineData(1, 0, 512)]
    [InlineData(25, 0, 256)]
    [InlineData(50, 0, 128)]
    [InlineData(21, 512, 512)] // Just past two ranges it keeps the larger map.
    [InlineData(23, 512, 256)]
    [InlineData(19, 256, 256)]
    [InlineData(17, 256, 512)]
    public void Spot_and_area_maps_shrink_with_distance_and_do_not_flicker_at_the_limit(float distance, int current, int expected) =>
        Assert.Equal(expected, LocalShadowMath.ConeResolution(PointShadowResolution.Medium, distance, 10, current));

    [Fact]
    public void A_still_light_keeps_its_tile_and_its_depth()
    {
        var planner = new LocalShadowPlanner();
        SpotLight[] spots = [Spot(new(0, 3, 0), new(true)), Spot(new(4, 3, 0), new(true))];
        Assert.True(Draw(spots));
        var tile = planner.Slots[planner.SlotNumber(ShadowLightKind.Spot, 0) - 1].Tiles[0];
        Assert.False(Draw(spots));
        // Softness and bias change the sampling, not the map.
        Assert.False(Draw([spots[0] with { Shadow = spots[0].Shadow with { Softness = 0.3f, Bias = 2 } }, spots[1]]));
        // Another light leaving does not move this one.
        Assert.False(Draw(spots[..1]));
        Assert.Equal(tile, planner.Slots[planner.SlotNumber(ShadowLightKind.Spot, 0) - 1].Tiles[0]);
        Assert.True(Draw([spots[0] with { Position = new(0, 4, 0) }]));

        bool Draw(SpotLight[] lights)
        {
            planner.Plan([], lights, [], Vector3.Zero, new SceneRendering());
            var slot = planner.Slots[planner.SlotNumber(ShadowLightKind.Spot, 0) - 1];
            return slot.Cache.Update(new(slot.Views[0], slot.Resolution), null, []);
        }
    }

    [Fact]
    public void Maps_cover_the_whole_cone_and_look_along_the_front_of_an_area_light()
    {
        var planner = new LocalShadowPlanner();
        planner.Plan([], [Spot(new(0, 5, 0), new(true))], [Rect(new(0, 5, 0), new(true))], Vector3.Zero, new SceneRendering());
        var spot = planner.Slots[planner.SlotNumber(ShadowLightKind.Spot, 0) - 1].Views[0];
        var edge = new Vector3(MathF.Tan(0.6f) * 5, 0, 0);
        Assert.InRange(MathF.Abs(Project(edge, spot).X) + MathF.Abs(Project(edge, spot).Y), 0.9f, 0.951f);
        var area = planner.Slots[planner.SlotNumber(ShadowLightKind.Area, 0) - 1].Views[0];
        Assert.InRange(Project(new(0, 5, -3), area).Z, 0, 1);
        Assert.False(new Frustum(area).Contains(new Vector3(0, 5, 3)));
    }

    /// <summary>The editor accepts a bias up to 16, so the shadow has to follow it that far.</summary>
    [Fact]
    public void The_largest_bias_the_editor_accepts_reaches_the_shadow()
    {
        var settings = new SpotLightSettings { CastShadows = true, ShadowBias = 16, ShadowNormalBias = 16 };
        var node = new Node("Spot");
        ComponentEditing.Find("spotLight").Set(node, JsonSerializer.SerializeToNode(settings, Workspace.Json)!.AsObject(), new ProjectAssets("Assets"));
        Assert.Equal(settings, node.Components!.SpotLight);

        var planner = new LocalShadowPlanner();
        planner.Plan([], [Spot(new(0, 3, 0), new(true, Bias: 16, NormalBias: 16))], [], Vector3.Zero, new SceneRendering());
        var filter = planner.Slots[planner.SlotNumber(ShadowLightKind.Spot, 0) - 1].Gpu.Filter;
        Assert.Equal((16, 256), (filter.Y, filter.Z));
    }

    /// <summary>What a script changes through App.GetLight reaches the light's GPU record and the number of maps in use.</summary>
    [Fact]
    public void Behaviour_toggles_the_shadows_and_softness_of_spot_area_and_point_lights()
    {
        var scene = new Scene();
        using var session = new ScriptSession(scene, null!, new AppServices(null!, scene, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!), null);
        var script = new ShadowScript();
        session.Add(scene.Root, script);
        var planner = new LocalShadowPlanner();

        Assert.Equal((0, 0, 0f, 0f, 0f), Frame());

        script.Step = lamp => (lamp.CastShadows, lamp.ShadowSoftness) = (true, 0.5f);
        var (points, cones, point, spot, area) = Frame();
        Assert.Equal((1, 2), (points, cones));
        Assert.True(point > 0 && spot > 0 && area > 0);
        Assert.Equal(3, new[] { point, spot, area }.Distinct().Count());
        Assert.Equal(0.5f, planner.Slots[(int)point - 1].Gpu.SourceX.X);
        Assert.Equal(0.5f, planner.Slots[(int)spot - 1].Gpu.SourceX.X);
        // An area light's softness multiplies its half-size, 1 by 0.5 m here.
        Assert.Equal(0.5f, planner.Slots[(int)area - 1].Gpu.SourceX.AsVector3().Length(), 4);
        Assert.Equal(0.25f, planner.Slots[(int)area - 1].Gpu.SourceY.AsVector3().Length(), 4);

        script.Step = lamp => lamp.ShadowSoftness = 0;
        Frame();
        Assert.Equal(Vector3.Zero, planner.Slots[(int)spot - 1].Gpu.SourceX.AsVector3());
        Assert.Equal(Vector3.Zero, planner.Slots[(int)area - 1].Gpu.SourceX.AsVector3());

        script.Step = lamp => { if (lamp.Type != LightType.Area) lamp.CastShadows = false; };
        (points, cones, point, spot, area) = Frame();
        Assert.Equal((0, 1, 0f, 0f), (points, cones, point, spot));
        Assert.True(area > 0);

        (int, int, float, float, float) Frame()
        {
            session.Update(new Time());
            var lights = new LightGather();
            lights.Add(scene, sun: false);
            var (p, s, r) = (lights.Points.ToArray(), lights.Spots.ToArray(), lights.Rects.ToArray());
            planner.Plan(p, s, r, Vector3.Zero, scene.Rendering);
            return (planner.Points, planner.Cones,
                LightPacking.Point(p[0], -1, planner.SlotNumber(ShadowLightKind.Point, 0)).AxisB.W,
                LightPacking.Spot(s[0], -1, planner.SlotNumber(ShadowLightKind.Spot, 0)).AxisB.W,
                LightPacking.Rect(r[0], -1, planner.SlotNumber(ShadowLightKind.Area, 0)).AxisB.W);
        }
    }

    private sealed class ShadowScript : Behaviour
    {
        private Node[] _lamps = [];
        public Action<Light>? Step { get; set; }

        public override void Start() => _lamps =
        [
            Scene.CreatePointLight("Lamp", new(0, 2, 0), new PointLightSettings()),
            Scene.CreateSpotLight("Spot", new(1, 2, 0), -Vector3.UnitY, new SpotLightSettings()),
            Scene.CreateAreaLight("Panel", new(2, 2, 0), Quaternion.Identity, new AreaLightSettings { Size = new(2, 1) }),
        ];

        public override void Update(Time time)
        {
            foreach (var lamp in _lamps) Step?.Invoke(App.GetLight(lamp)!);
        }
    }

    private static SpotLight Spot(Vector3 position, LightShadow shadow) =>
        new(position, -Vector3.UnitY, Vector3.One, 10, 0.4f, 0.6f) { Shadow = shadow };

    private static RectLight Rect(Vector3 position, LightShadow shadow) =>
        new(position, -Vector3.UnitX, Vector3.UnitY * 0.5f, Vector3.One, 1, 10) { Shadow = shadow };

    private static void AssertInside(ShadowTile tile)
    {
        Assert.InRange(tile.Layer, 0, ShadowAtlas.Layers - 1);
        Assert.InRange(tile.X, 0, ShadowAtlas.LayerSize - tile.Size);
        Assert.InRange(tile.Y, 0, ShadowAtlas.LayerSize - tile.Size);
    }

    private static bool Overlap(ShadowTile a, ShadowTile b) =>
        a.Layer == b.Layer && a.X < b.X + b.Size && b.X < a.X + a.Size && a.Y < b.Y + b.Size && b.Y < a.Y + a.Size;

    private static Vector3 Project(Vector3 point, Matrix4x4 matrix)
    {
        var clip = Vector4.Transform(new Vector4(point, 1), matrix);
        return new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
    }
}
