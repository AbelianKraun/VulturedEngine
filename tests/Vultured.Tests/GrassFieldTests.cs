using System.Numerics;

namespace Vultured.Tests;

public sealed class GrassFieldTests
{
    [Fact]
    public void Tile_range_clamps_to_partial_edges_and_handles_cameras_outside()
    {
        var field = new Heightfield(new float[100], 10, 2, new(-9));
        Assert.Equal(new GrassFieldMath.TileRange(0, 0, 3, 3), GrassFieldMath.Tiles(field, Vector3.Zero, 12, 3));
        Assert.Equal(new GrassFieldMath.TileRange(2, 2, 1, 1), GrassFieldMath.Tiles(field, new(8, 1, 8), 0.3f, 3));
        Assert.Equal(0, GrassFieldMath.Tiles(field, new(60, 1, 0), 5, 3).Width);
    }

    [Fact]
    public void Tile_height_bounds_include_samples_of_cells_crossing_tile_boundaries()
    {
        var heights = new float[25];
        heights[2] = -3;
        heights[3] = 12;
        var field = new Heightfield(heights, 5, 3, Vector2.Zero);
        Assert.Equal((-3f, 12f), GrassFieldMath.HeightBounds(field, 0, 0));
        Assert.Equal((-3f, 12f), GrassFieldMath.HeightBounds(field, 1, 0));
    }

    [Fact]
    public void Recovery_composes_across_simulation_steps()
    {
        Assert.Equal(1, GrassFieldMath.Recovery(0, 2));
        Assert.Equal(0.5f, GrassFieldMath.Recovery(2, 2));
        Assert.Equal(GrassFieldMath.Recovery(2, 2), MathF.Pow(GrassFieldMath.Recovery(0.25f, 2), 8), 5);
    }

    [Fact]
    public void Behaviour_edits_persisted_grass_and_can_remove_its_runtime_source()
    {
        var scene = new Scene { Landscape = new LandscapeSettings() };
        var node = scene.Root.Add(new Node("Character"));
        var behaviour = new GrassScript { Scene = scene, Node = node };
        behaviour.Start();
        behaviour.Update(new Time());
        Assert.True(scene.Landscape.Grass!.GpuDriven);
        Assert.Equal(64, scene.Grass!.Density);
        Assert.Equal(0, scene.Grass.WindStrength);
        Assert.Equal(0.8f, scene.Grass.Flowers.Weight);
        Assert.Equal(new GrassInteraction(1.5f), scene.GrassInteractions[node]);

        var copy = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(scene.Grass with { FieldMap = null }, copy.Grass! with { FieldMap = null });
        Assert.Equal(scene.Grass.FieldMap!.Species, copy.Grass!.FieldMap!.Species);
        Assert.Empty(copy.GrassInteractions);

        behaviour.Stop();
        Assert.Empty(scene.GrassInteractions);
        Assert.Null(scene.Landscape.Grass);
    }

    [Fact]
    public void Map_validation_rejects_mismatched_channels_and_unknown_species()
    {
        Assert.Throws<ArgumentException>(() => GrassFieldMath.ValidateMap(new(2) { ColorRgb = new byte[4] }));
        Assert.Throws<ArgumentException>(() => GrassFieldMath.ValidateMap(new(1) { Species = [4] }));
        GrassFieldMath.ValidateMap(new(2) { Density = [0, 17, 127, 255], Species = [0, 1, 2, 3] });
    }

    private sealed class GrassScript : Behaviour
    {
        public override void Start()
        {
            Scene.Grass = new GrassSettings { GpuDriven = true, FieldMap = new(1) { Species = [3] } };
            Scene.GrassInteractions.Add(Node, new GrassInteraction(1.5f));
        }

        public override void Update(Time time)
        {
            var grass = Scene.Grass!;
            Scene.Grass = grass with { Density = 64, WindStrength = 0, Flowers = grass.Flowers with { Weight = 0.8f } };
        }

        public override void Stop()
        {
            Scene.GrassInteractions.Remove(Node);
            Scene.Grass = null;
        }
    }
}
