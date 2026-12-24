using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

[Collection("Physics")]
public class TerrainHoleTests
{
    /// <summary>32 x 32 cells of 1 m around the origin.</summary>
    private static Heightfield Flat(float height = 0) => new([.. Enumerable.Repeat(height, 33 * 33)], 33, 1, new(-16));

    [Fact]
    public void Strokes_cut_whole_cells_and_fill_them_again()
    {
        var holes = Flat().Holes;
        List<TexelRect> changes = [];
        holes.Changed += changes.Add;

        Assert.Equal(4, holes.Cut(Vector2.Zero, 1)); // The four cells whose centres are 0.7 m away.
        Assert.Equal(4, holes.Count);
        Assert.Equal([new(15, 15, 2, 2)], changes);
        Assert.True(holes.Contains(0.9f, -0.9f));
        Assert.False(holes.Contains(1.1f, 0));

        Assert.Equal(0, holes.Cut(Vector2.Zero, 1));
        Assert.Single(changes);
        Assert.Equal(1, holes.Fill(new(0.5f), 0.1f)); // Smaller than a cell: the one under it.
        Assert.False(holes.Contains(0.5f, 0.5f));
        Assert.Equal(36, holes.Cut(new(10, 0), 3, square: true));
        holes.Clear();
        Assert.Equal(0, holes.Count);
        Assert.Equal(0, holes.Cut(new(500), 3)); // Off the terrain.
    }

    [Fact]
    public void A_list_of_strokes_replaces_the_holes_with_one_change()
    {
        var holes = Flat().Holes;
        holes.Cut(new(-10), 3);
        var changes = 0;
        holes.Changed += _ => changes++;
        holes.Replace([new(new(5), 3), new(new(5), 1, Fill: true)]);
        Assert.Equal(1, changes);
        Assert.False(holes.Contains(-10, -10));
        Assert.False(holes.Contains(5, 5));
        Assert.True(holes.Contains(5, 7.4f));
    }

    [Fact]
    public void Rays_pass_a_hole_and_hit_the_ground_around_it()
    {
        var field = Flat(2);
        field.Holes.Cut(Vector2.Zero, 2);

        Assert.False(field.Raycast(new(0, 10, 0), -Vector3.UnitY, 100, out _));
        Assert.True(field.Raycast(new(5, 10, 0), -Vector3.UnitY, 100, out var distance));
        Assert.Equal(8, distance, 1e-3f);
        Assert.True(field.Raycast(new(0, 10, 0), -Vector3.UnitY, 100, out distance, throughHoles: false));
        Assert.Equal(8, distance, 1e-3f);
        Assert.False(field.FindBelow(new(0, 3, 0), 5, out _, out _));
        Assert.True(field.FindBelow(new(5, 3, 0), 5, out _, out _));
        // From inside a cave up through the mouth.
        Assert.False(field.Raycast(new(0, -5, 0), Vector3.UnitY, 100, out _));
        Assert.False(field.HasGround(0, 0));
        Assert.True(field.HasGround(5, 0));
    }

    [Fact]
    public void A_ray_through_a_hole_can_come_out_and_meet_a_slope_from_above()
    {
        // Ground at 0 for x < 0, dropping to -8 beyond.
        var heights = new float[33 * 33];
        for (var i = 0; i < heights.Length; i++) heights[i] = i % 33 > 20 ? -8 : 0;
        var field = new Heightfield(heights, 33, 1, new(-16));
        field.Holes.Cut(Vector2.Zero, 2);
        Assert.True(field.Raycast(new(-2, 2, 0), Vector3.Normalize(new(1, -1, 0)), 100, out var distance));
        Assert.Equal(-8, 2 - distance / MathF.Sqrt(2), 0.01f);
    }

    [Fact]
    public void A_cut_chunk_loses_its_cells_and_the_skirts_that_would_show()
    {
        var field = Flat();
        var geometry = new TerrainGeometry(field, 16);
        field.Holes.Cut(new(-8, -8), 1.5f); // Inside the first chunk.
        Assert.True(geometry.IsCut(field.Holes, 0, 0));
        Assert.False(geometry.IsCut(field.Holes, 1, 1));
        var (indices, grid) = geometry.CutIndices(field.Holes, 0, 0);
        Assert.Equal((16 * 16 - field.Holes.Count) * 6, grid);
        Assert.Equal(geometry.Lods[0].TotalIndexCount - geometry.Lods[0].GridIndexCount, indices.Length - grid);

        // No drawn triangle covers the hole.
        for (var i = 0; i < grid; i += 3)
        {
            var middle = Enumerable.Range(i, 3).Aggregate(Vector3.Zero, (sum, at) => sum + geometry.Vertices[indices[at]].Position) / 3;
            Assert.False(field.Holes.Contains(middle.X, middle.Z));
        }

        field.Holes.Cut(new(0, -8), 1.5f); // Across the border of two chunks.
        Assert.True(geometry.IsCut(field.Holes, 1, 0));
        var (across, acrossGrid) = geometry.CutIndices(field.Holes, 0, 0);
        Assert.Equal(16 * 6, geometry.Lods[0].TotalIndexCount - geometry.Lods[0].GridIndexCount - (across.Length - acrossGrid));
    }

    [Fact]
    public void Nothing_grows_in_a_hole()
    {
        var field = Flat();
        var splat = new SplatMap(32, field.Origin, field.WorldSize);
        field.Holes.Cut(Vector2.Zero, 6);
        var blades = GrassScatter.Generate(field, splat, new GrassSettings { Density = 10 }, field.Origin, 32, 0);
        Assert.NotEmpty(blades);
        Assert.DoesNotContain(blades, blade => field.Holes.Contains(blade.Position.X, blade.Position.Z));

        var scene = new Scene { Landscape = new LandscapeSettings { Scatter = new ScatterBrush(1, 0.5f, 1, 90, 1, 1, false) } };
        var plants = scene.PaintScatter(field, Vector2.Zero, 10, "Bush", () => new Node("Bush"));
        Assert.NotEmpty(plants);
        Assert.DoesNotContain(plants, node => field.Holes.Contains(node.Transform.Position.X, node.Transform.Position.Z));
    }

    [Fact]
    public void Navigation_walks_the_terrain_around_a_hole_when_asked_to()
    {
        var field = Flat();
        field.Holes.Cut(Vector2.Zero, 4, square: true);
        var scene = new Scene();
        Assert.Empty(BakeGeometry.Capture(scene, field).Navigation);

        scene.Baking = scene.Baking with { Navigation = new(CellSize: 0.5f) { Terrain = true } };
        scene.Navigation.Mesh = NavMeshBaker.Bake(BakeGeometry.Capture(scene, field).Navigation, scene.Baking.Navigation);
        var path = scene.Navigation.FindPath(new(-10, 0, 0), new(10, 0, 0));
        Assert.NotEmpty(path);
        for (var i = 1; i < path.Length; i++)
            for (var t = 0f; t <= 1; t += 0.05f)
            {
                var point = Vector3.Lerp(path[i - 1], path[i], t);
                Assert.False(MathF.Abs(point.X) < 3.9f && MathF.Abs(point.Z) < 3.9f, $"The path crosses the hole at {point}.");
            }
    }

    [PhysXFact]
    public void A_ball_falls_through_a_hole_cut_under_it_and_lands_once_it_is_filled()
    {
        using var world = new PhysicsWorld();
        var field = Flat();
        var body = world.CreateHeightfield(field);
        var ball = world.CreateDynamic(new ColliderShape.Sphere(0.4f), new(0, 0.4f, 0));
        for (var i = 0; i < 300; i++) world.Advance(1 / 60f);
        Assert.Equal(0.4f, ball.Position.Y, 0.05f);

        field.Holes.Cut(Vector2.Zero, 2); // The ball has gone to sleep and has to wake.
        Assert.False(world.Raycast(new(0.5f, 5, 0.5f), -Vector3.UnitY, 50, out _));
        Assert.False(world.SphereCast(new(0.5f, 5, 0.5f), 0.3f, -Vector3.UnitY, 50, out _));
        Assert.True(world.Raycast(new(4, 5, 4), -Vector3.UnitY, 50, out _));
        for (var i = 0; i < 60; i++) world.Advance(1 / 60f);
        Assert.True(ball.Position.Y < -2, $"The ball is at {ball.Position}.");

        field.Holes.Clear();
        Assert.True(world.Raycast(new(0.5f, 5, 0.5f), -Vector3.UnitY, 50, out var hit));
        Assert.Equal(0, hit.Point.Y, 0.01f);
        Assert.Same(body, hit.Body);

        // A destroyed body stops following the field.
        body.Destroy();
        field.Holes.Cut(Vector2.Zero, 2);
        Assert.False(world.Raycast(new(4, 5, 4), -Vector3.UnitY, 50, out _));
    }

    [PhysXFact]
    public void A_hole_keeps_the_shape_of_the_ground_next_to_it()
    {
        var field = Heightfield.FromNormalized(HeightmapGenerator.Fbm(65, 11), 65, 64, 20);
        using var world = new PhysicsWorld();
        world.CreateHeightfield(field);
        field.Holes.Cut(new(-7, 11), 5);
        var random = new Random(3);
        for (var i = 0; i < 2000; i++)
        {
            var (x, z) = ((random.NextSingle() - 0.5f) * 63, (random.NextSingle() - 0.5f) * 63);
            var hit = world.Raycast(new(x, 100, z), -Vector3.UnitY, 200, out var ground);
            Assert.Equal(field.HasGround(x, z), hit);
            if (hit) Assert.Equal(field.GetHeight(x, z), ground.Point.Y, 0.3f);
        }
    }

    [PhysXFact]
    public void A_character_falls_into_a_hole()
    {
        using var world = new PhysicsWorld();
        var field = Flat();
        world.CreateHeightfield(field);
        var walker = world.CreateCharacter(footPosition: new(0, 0.1f, 0));
        for (var i = 0; i < 30; i++) walker.Move(new(0, -0.1f, 0), 1 / 60f);
        Assert.Equal(0, walker.FootPosition.Y, 0.15f);
        field.Holes.Cut(Vector2.Zero, 3);
        for (var i = 0; i < 30; i++) walker.Move(new(0, -0.1f, 0), 1 / 60f);
        Assert.True(walker.FootPosition.Y < -1);
    }
}
