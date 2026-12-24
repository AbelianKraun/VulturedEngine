using System.Numerics;
using Vultured.Player;

namespace Vultured.Tests;

public class TerrainLayerTests
{
    [Fact]
    public void Sixteen_layers_can_be_painted_and_read_back()
    {
        var map = new SplatMap(128, Vector2.Zero, 128, 16);
        for (var layer = 0; layer < 16; layer++) map.Paint(layer, new(4 + layer * 8, 64), 3, 1, 0);

        for (var layer = 0; layer < 16; layer++)
        {
            Assert.Equal(1, map.Sample(layer, 4 + layer * 8, 64), 1e-4f);
            Assert.Equal(layer, map.Sample(4 + layer * 8, 64).Dominant);
        }
        Assert.Equal(4, map.SliceCount);
    }

    [Fact]
    public void A_texel_keeps_its_four_strongest_layers_and_the_one_being_painted()
    {
        var map = new SplatMap(8, Vector2.Zero, 8, 8);
        for (var layer = 1; layer < 4; layer++) map.Paint(layer, new(4), 20, 0.4f, 0);
        map.Paint(7, new(4), 20, 0.05f, 0);

        var weights = map.Weights(4, 4);
        var present = Enumerable.Range(0, 8).Where(layer => map.Weights(4, 4)[layer] > 0).ToArray();
        Assert.Equal([0, 2, 3, 7], present);
        Assert.Equal(1, present.Sum(layer => map.Weights(4, 4)[layer]), 1e-5f);
        Assert.Equal(3, weights.Dominant);
        Assert.Equal(255, Enumerable.Range(0, 2).Sum(slice => map.Slice(slice).Slice((4 * 8 + 4) * 4, 4).ToArray().Sum(value => value)));
    }

    [Fact]
    public void A_patch_lists_the_layers_a_pixel_in_it_can_read()
    {
        var map = new SplatMap(64, Vector2.Zero, 64, 6);
        map.Paint(5, new(16.5f, 4.5f), 0.4f, 1, 0); // The first texel of the third patch.

        Assert.Equal(1 << 0 | 1 << 5, map.Patches[2]);
        Assert.Equal(1 << 0 | 1 << 5, map.Patches[1]); // Its last column filters across the border.
        Assert.Equal(1 << 0, map.Patches[0]);
        Assert.Equal(1 << 0, map.Patches[3]);

        map.Paint(0, new(16.5f, 4.5f), 0.4f, 1, 0);
        Assert.Equal(1 << 0, map.Patches[2]);
    }

    [Fact]
    public void Coverage_follows_the_strokes()
    {
        var map = new SplatMap(64, Vector2.Zero, 64, 5);
        Assert.Equal(1, map.Coverage(0));
        map.Paint(4, new(0, 32), 1000, 0.25f, 0);
        Assert.Equal(0.25f, map.Coverage(4), 1e-4f);
        Assert.Equal(0.75f, map.Coverage(0), 1e-4f);
        map.Fill(2);
        Assert.Equal(1, map.Coverage(2), 1e-4f);
        Assert.Equal(0, map.Coverage(4), 1e-4f);
    }

    [Fact]
    public void Moving_a_layer_takes_its_ground_its_strokes_and_its_role_along()
    {
        var settings = new LandscapeSettings
        {
            Samples = 65, Options = new() { ChunkCells = 32, SplatResolution = 64 }, Grass = new GrassSettings { Layer = 0 },
            Brushes = [new(4, Vector2.Zero, 10, 1, 0), new(1, new(30), 10, 1, 0)],
        }.AddLayer(new("cobble.png", 0.5f, 0.8f) { Name = "Cobble" });
        var moved = settings.MoveLayer(4, 0);

        Assert.Equal(["Cobble", "Grass", "Dirt", "Rock", "Snow"], moved.Layers!.Select((layer, index) => layer.LabelAt(index)));
        Assert.Equal([0, 2], moved.Brushes!.Select(brush => brush.Layer));
        Assert.Equal(1, moved.Grass!.Layer);
        var (before, after) = (Splat(settings), Splat(moved));
        int[] from = [4, 0, 1, 2, 3];
        for (var x = -120; x < 120; x += 7)
        for (var layer = 0; layer < 5; layer++)
            Assert.Equal(before.Sample(from[layer], x, x * 0.7f), after.Sample(layer, x, x * 0.7f), 1e-5f);

        var removed = moved.RemoveLayer(0);
        Assert.Equal([null, null, null, null], removed.Layers!.Select(layer => layer.Role));
        Assert.Equal([1], removed.Brushes!.Select(brush => brush.Layer));
    }

    [Fact]
    public void Replacing_a_layer_keeps_where_it_grows()
    {
        var settings = new LandscapeSettings().MoveLayer(0, 3).ReplaceLayer(3, new("moss.png", 1, 1));
        Assert.Equal(TerrainLayerRole.Ground, settings.Layers![3].Role);
        Assert.Equal(3, settings.LayerWith(TerrainLayerRole.Ground));
        Assert.Throws<InvalidOperationException>(() => Enumerable.Range(0, 13).Aggregate(settings, (s, _) => s.AddLayer(new(null, 1, 1))));
    }

    [Fact]
    public void Layers_and_holes_survive_saving_and_four_plain_layers_write_nothing_new()
    {
        var scene = new Scene { Landscape = new LandscapeSettings { Layers = [.. Enumerable.Range(0, 9).Select(i => new LandscapeLayer($"l{i}.png", 0.5f, 0.5f)
            { NormalMap = "n.png", Role = i == 8 ? TerrainLayerRole.Ground : null, Tint = new(1, 0.5f, 0.25f), Triplanar = true })],
            Holes = [new(new(3, 4), 2), new(new(3, 4), 1, Fill: true, Square: true)] } };
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null).Landscape!;
        Assert.Equal(scene.Landscape.Layers, loaded.Layers);
        Assert.Equal(scene.Landscape.Holes, loaded.Holes);

        scene.Landscape = new LandscapeSettings { Layers = [new("a.png", 1, 1), new(null, 1, 1), new(null, 1, 1), new(null, 1, 1)] };
        var text = SceneSerializer.Save(scene);
        Assert.DoesNotContain("normalMap", text[text.IndexOf("\"landscape\"", StringComparison.Ordinal)..]);
        Assert.DoesNotContain("\"holes\"", text);
        Assert.DoesNotContain("\"role\"", text);
    }

    [Fact]
    public void Layer_images_meet_at_one_size()
    {
        byte[] checker = [255, 255, 255, 255, 0, 0, 0, 0, 0, 0, 0, 0, 255, 255, 255, 255];
        var half = TerrainLayerImages.Resize(checker, 2, 1, srgb: true);
        Assert.Equal(188, half[0]); // Half the light, in sRGB.
        Assert.Equal(128, half[3]);
        Assert.Equal(4 * 8 * 8, TerrainLayerImages.Resize(checker, 2, 8, srgb: true).Length);

        var layer = new TerrainLayer("a", checker, 2, 1, 1) { RoughnessMap = checker, OcclusionMap = checker };
        Assert.Equal([128, 128, 0, 0], TerrainLayerImages.Detail(layer, 2)[4..8]);
        Assert.Throws<ArgumentException>(() => TerrainLayerImages.Color(layer with { Size = 4 }, 4));
    }

    [Fact]
    public void A_script_paints_the_ground_and_cuts_a_hole_and_the_landscape_remembers()
    {
        var field = new Heightfield(new float[33 * 33], 33, 1, new(-16));
        var ground = new FakeGround(field, new SplatMap(32, new(-16), 32, 5));
        var scene = new Scene { Landscape = new LandscapeSettings().AddLayer(new(null, 1, 1) { Name = "Mud" }) };
        var applied = 0;
        var terrain = new SceneTerrain(scene, () => ground, () => applied++);

        terrain.Paint(terrain.FindLayer("mud"), new(2, 3), 4, 0.5f, 0);
        terrain.CutHole(new(5, 5), 2);
        terrain.FillHole(new(5, 5), 1);
        Assert.Equal([new(4, new(2, 3), 4, 0.5f, 0)], scene.Landscape.Brushes!);
        Assert.Equal([new(new(5, 5), 2), new(new(5, 5), 1, Fill: true)], scene.Landscape.Holes!);
        Assert.Equal(3, applied);

        // A host that draws its own terrain changes it directly.
        var direct = new SceneTerrain(new Scene(), () => ground, null);
        direct.Paint(4, new(2, 3), 4, 1, 0);
        direct.CutHole(new(5, 5), 2);
        Assert.Equal(1, direct.GetWeight(4, 2, 3), 1e-4f);
        Assert.True(direct.GetCoverage(4) > 0);
        Assert.False(direct.HasGround(5, 5));
        Assert.True(direct.HasGround(0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => direct.Paint(5, default, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => direct.CutHole(new(float.NaN, 0), 1));
        Assert.Throws<InvalidOperationException>(() => new SceneTerrain(new Scene(), () => null, null).CutHole(default, 1));
    }

    private static SplatMap Splat(LandscapeSettings settings) => settings.BuildSplat(Heightfield.FromNormalized(
        HeightmapGenerator.Fbm(settings.Samples, 3), settings.Samples, settings.Size, settings.Height, settings.BaseHeight));

    internal sealed record FakeGround(Heightfield Heightfield, SplatMap Splat) : ITerrainGround
    {
        public IReadOnlyList<string> LayerNames => ["Grass", "Dirt", "Rock", "Snow", "Mud"];
        public void Paint(int layer, Vector2 center, float radius, float strength, float falloff) => Splat.Paint(layer, center, radius, strength, falloff);
    }

    [Fact]
    public void An_added_layer_shows_nowhere_until_it_is_painted_whatever_place_it_gets()
    {
        // On a hill, where the first four places would grow by height and slope.
        var settings = new LandscapeSettings { Samples = 65, Options = new() { ChunkCells = 32, SplatResolution = 64 } }.RemoveLayer(3).RemoveLayer(2);
        var added = settings.AddLayer(new("cobble.png", 0.5f, 0.8f)).AddLayer(new("moss.png", 0.5f, 0.8f));
        var splat = Splat(added);
        Assert.Equal((0f, 0f), (splat.Coverage(2), splat.Coverage(3)));
        Assert.Equal(TerrainLayerRole.Cliff, settings.AddLayer(new("cliff.png", 0.5f, 0.8f) { Role = TerrainLayerRole.Cliff }).Layers![2].Role);
    }
}
