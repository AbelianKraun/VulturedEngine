using System.Numerics;
using System.Text.Json;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Tilemaps changed by behaviours: their tiles, the images rules pick, what is drawn and what stops things.</summary>
public sealed class TilemapTests : IDisposable
{
    private const int Ground = 1, Grass = 2, Platform = 3, Slope = 4, Water = 5, Half = 6;

    private readonly DynamicTexture _atlas = new(160, 160) { Sprites = SpriteSheet.Grid(160, 160, 16, 16) };

    private static readonly Tileset Tiles = new()
    {
        Tiles =
        [
            new() { Id = Ground, Name = "ground", Region = "0", Collision = TileCollision.Full },
            new() { Id = Grass, Name = "grass", Region = "1", Variants = [new("2", 3)], Properties = { ["sound"] = "soft" } },
            new() { Id = Platform, Name = "platform", Region = "3", Collision = TileCollision.Full, OneWay = true },
            new() { Id = Slope, Name = "slope", Region = "4", Collision = TileCollision.Polygon, Polygon = [new(0, 0), new(1, 0), new(1, 1)] },
            new() { Id = Water, Name = "water", Frames = ["5", "6", "7"], FrameRate = 4 },
            new() { Id = Half, Name = "half", Region = "8", Collision = TileCollision.Polygon, Polygon = [new(0, 0), new(1, 0), new(1, 0.5f), new(0, 0.5f)] },
        ],
    };

    public void Dispose() => _atlas.Dispose();

    private sealed class Script(Action<Script> start, Action<Script>? update = null) : Behaviour
    {
        public Scene World => Scene;
        public AppServices Services => App;
        public override void Start() => start(this);
        public override void Update(Time time) => update?.Invoke(this);
    }

    private static TilemapSettings Map(params (TileCell From, TileCell To, int Tile)[] fills) => new()
    {
        Layers = [new() { Tiles = fills.Aggregate(TileGrid.Empty, (grid, fill) => grid.WithRectangle(fill.From, fill.To, fill.Tile)) }],
    };

    private Tilemap Add(Scene scene, TilemapSettings settings, Tileset? tileset = null)
    {
        var map = scene.CreateTilemap("Map", default, settings).Runtime.Tilemap!;
        (map.Tileset, map.Texture) = (tileset ?? Tiles, _atlas);
        return map;
    }

    private static SpriteBatcher Pack(Scene scene, float size = 10, Vector3 at = default, SpriteSortMode sort = SpriteSortMode.Depth, float pixelGrid = 0)
    {
        var camera = new Camera { Projection = ProjectionMode.Orthographic, OrthographicSize = size, Position = at + new Vector3(0, 0, 20), Far = 100, PixelGrid = pixelGrid };
        camera.LookAt(at);
        var (sprites, maps) = (new List<SpriteItem>(), new List<TilemapItem>());
        scene.CollectSprites(sprites);
        scene.CollectTilemaps(maps);
        var batcher = new SpriteBatcher();
        batcher.Prepare(camera, WebSceneRendering.ViewProjection(camera, 1), sprites.ToArray(), maps.ToArray(), uint.MaxValue, sort);
        return batcher;
    }

    /// <summary>The number of the 16-pixel region a drawn tile shows.</summary>
    private static int Region(in SpriteInstance tile) => (int)MathF.Round(tile.Uv.X * 10) + 10 * (int)MathF.Round(tile.Uv.W * 10);

    private static SpriteInstance At(Scene scene, int x, int y) =>
        Pack(scene).Batches.Where(batch => batch.Chunk is not null).SelectMany(batch => batch.Chunk!.Tiles)
            .Single(tile => tile.Origin.X == x && tile.Origin.Y == y);

    [Fact]
    public void A_behaviour_creates_paints_reads_and_removes_a_tilemap()
    {
        var scene = new Scene();
        var app = new AppServices(null!, scene, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);
        using var session = new ScriptSession(scene, null!, app, null);
        var frame = 0;
        Tilemap map = null!;
        session.Add(scene.Root, new Script(
            script =>
            {
                var node = script.World.CreateTilemap("Level", new(1, 2, 0), new() { CellSize = new(0.5f, 0.5f) });
                map = script.Services.GetTilemap(node)!;
                (map.Tileset, map.Texture) = (Tiles, _atlas);
                map.Fill(0, new(3, 1), new(-2, 0), Ground);
            },
            _ =>
            {
                frame++;
                if (frame == 2) map.SetTile(0, 0, 0, Tiles.Find("grass")!.Id);
                if (frame == 3) map.EditLayer(0, layer => layer with { Visible = false });
                if (frame == 4) map.Node.Components = map.Node.Components! with { Tilemap = null };
            }));

        session.Update(new Time());
        Assert.Equal((new TileCell(-2, 0), new TileCell(3, 1)), map.Bounds);
        Assert.Equal(12, Pack(scene).Batches.Sum(batch => batch.Count));
        Assert.Equal(new TileCell(-2, 1), map.WorldToCell(new(0.01f, 2.99f, 7)));
        Assert.Equal(new Vector3(0.25f, 2.75f, 0), map.CellToWorld(new(-2, 1)));
        Assert.Null(map.GetProperty(0, new(0, 0), "sound"));

        session.Update(new Time());
        Assert.Equal(("soft", Grass), (map.GetProperty(0, new(0, 0), "sound"), map.GetTile(0, 0, 0)));
        Assert.Null(map.GetDefinition(0, new(9, 9)));
        session.Update(new Time());
        Assert.Empty(Pack(scene).Batches);
        session.Update(new Time());
        Assert.Null(app.GetTilemap(scene.Root.Children[0]));
        Assert.Empty(Pack(scene).Batches);
    }

    [Fact]
    public void Tiles_survive_the_scene_file_and_a_small_change_rewrites_one_chunk()
    {
        var random = new Random(1);
        var tiles = Enumerable.Range(0, 5000).Select(_ => (new TileCell(random.Next(-100, 100), random.Next(-100, 100)), random.Next(0, TileDefinition.MaxId + 1))).ToArray();
        var grid = TileGrid.Empty.With(tiles);
        var scene = new Scene();
        scene.CreateTilemap("Map", default, new() { Tileset = "world.tileset", Layers = [new() { Name = "Walls", Tiles = grid }] });
        var saved = SceneSerializer.Save(scene);
        var loaded = SceneSerializer.Load(saved, _ => null, _ => null).Root.Children[0].Components!.Tilemap!;

        Assert.Equal(("world.tileset", "Walls", grid.Count), (loaded.Tileset, loaded.Layers[0].Name, loaded.Layers[0].Tiles.Count));
        foreach (var (cell, _) in tiles) Assert.Equal(grid[cell], loaded.Layers[0].Tiles[cell]);

        string[] Chunks(TileGrid value) => [.. JsonSerializer.SerializeToElement(value).EnumerateArray().Select(chunk => chunk.GetRawText())];
        Assert.Single(Chunks(grid).Except(Chunks(grid.With(new(5, 5), 1).With(new(6, 5), 7))));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TileGrid>("""[{"x":0,"y":0,"tiles":"AAAA"}]"""));
        Assert.Throws<ArgumentOutOfRangeException>(() => grid.With(new(TileGrid.MaxCoordinate + 1, 0), 1));
        Assert.Same(grid, grid.With(new(5, 5), grid[5, 5]));
        Assert.Empty(grid.WithRectangle(new(-100, -100), new(100, 100), 0).Chunks);
    }

    [Fact]
    public void A_flood_fill_stops_at_other_tiles_and_at_the_edge_of_the_map()
    {
        var scene = new Scene();
        // A 5x5 ring, filled inside and then again with a gap in its upper side.
        var map = Add(scene, Map((new(0, 0), new(4, 4), Ground), (new(1, 1), new(3, 3), 0)));
        map.FloodFill(0, new(2, 2), Grass);
        Assert.Equal((9, 16), (Count(Grass), Count(Ground)));

        map.Fill(0, new(1, 1), new(3, 3), 0);
        map.SetTile(0, 2, 4, 0);
        map.SetTile(0, -1, 6, Water);
        map.FloodFill(0, new(-1, -1), Water);
        Assert.Equal(0, Count(Water) - 1);
        map.FloodFill(0, new(2, 2), Water);
        // The rectangle around the map is 6 by 7 cells, of which 15 are ground.
        Assert.Equal(6 * 7 - 15, Count(Water));

        int Count(int tile) => map.Settings.Layers[0].Tiles.Chunks.Values.Sum(chunk => chunk.Tiles.Count(tile));
    }

    [Fact]
    public void The_blob_has_47_slots_and_ignores_loose_corners()
    {
        Assert.Equal(47, TileRules.SlotCount(TileRuleKind.Blob47));
        Assert.Equal(Enumerable.Range(0, 47), Enumerable.Range(0, 47).Select(slot => TileRules.Slot(TileRuleKind.Blob47, TileRules.SlotMask(TileRuleKind.Blob47, slot))));
        Assert.Equal(0, TileRules.Slot(TileRuleKind.Blob47, TileRules.NE | TileRules.SE | TileRules.SW | TileRules.NW));
        Assert.Equal(46, TileRules.Slot(TileRuleKind.Blob47, 255));
        Assert.Equal(1 | 8, TileRules.Slot(TileRuleKind.Edge16, TileRules.N | TileRules.W | TileRules.SE));
        Assert.Equal(1, TileRules.Slot(TileRuleKind.Corner16, TileRules.N | TileRules.NE | TileRules.E | TileRules.S | TileRules.W));
    }

    [Theory]
    [InlineData(TileRuleKind.Blob47)]
    [InlineData(TileRuleKind.Edge16)]
    public void A_rule_tile_follows_its_neighbours_across_chunks(TileRuleKind kind)
    {
        var tileset = new Tileset
        {
            Tiles =
            [
                new() { Id = 1, Rule = new() { Kind = kind, Regions = [.. Enumerable.Range(0, TileRules.SlotCount(kind)).Select(slot => slot.ToString())], ConnectsTo = [2] } },
                new() { Id = 2, Region = "99" },
            ],
        };
        var scene = new Scene();
        // Cells -1 and 0 are in different chunks.
        var map = Add(scene, Map((new(-1, -1), new(0, 0), 1)), tileset);
        int Slot(int neighbours) => TileRules.Slot(kind, neighbours);
        Assert.Equal(Slot(TileRules.W | TileRules.SW | TileRules.S), Region(At(scene, 0, 0)));
        Assert.Equal(Slot(TileRules.E | TileRules.NE | TileRules.N), Region(At(scene, -1, -1)));

        map.SetTile(0, -1, -1, 0);
        Assert.Equal(Slot(TileRules.W | TileRules.S), Region(At(scene, 0, 0)));
        map.SetTile(0, 0, 1, 2);
        Assert.Equal(Slot(TileRules.W | TileRules.S | TileRules.N), Region(At(scene, 0, 0)));
        Assert.Equal(99, Region(At(scene, 0, 1)));
    }

    [Fact]
    public void Variants_show_as_often_as_their_weight_and_stay_when_the_map_changes()
    {
        var scene = new Scene();
        var map = Add(scene, Map((new(0, 0), new(99, 99), Grass)));
        int[] Look() => [.. Pack(scene, 200, new(50, 50, 0)).Batches.SelectMany(batch => batch.Chunk!.Tiles)
            .OrderBy(tile => tile.Origin.Y).ThenBy(tile => tile.Origin.X).Select(tile => Region(tile))];
        var before = Look();
        Assert.InRange(before.Count(region => region == 2) / 10_000f, 0.72f, 0.78f);
        map.SetTile(0, 0, 0, Ground);
        Assert.Equal(before[1..], Look()[1..]);
        map.Settings = map.Settings with { Seed = 5 };
        Assert.NotEqual(before[1..], Look()[1..]);
    }

    [Fact]
    public void Only_chunks_in_view_are_drawn_and_only_changed_ones_are_made_again()
    {
        var scene = new Scene();
        var map = Add(scene, Map((new(0, 0), new(511, 511), Ground)));
        var view = Pack(scene, 20, new(48, 48, 0));
        Assert.InRange(view.ChunkCount, 1, 9);
        var middle = Assert.Single(view.Batches, batch => batch.Chunk!.Tiles[0].Origin.AsVector3() == new Vector3(32, 32, 0)).Chunk;
        Assert.Equal(256, Pack(scene, 600, new(256, 256, 0)).ChunkCount);

        map.SetTile(0, 0, 0, Grass);
        map.Node.Transform.Position = new(1, 0, 0);
        map.EditLayer(0, layer => layer with { Tint = new(1, 0, 0, 1) });
        view = Pack(scene, 20, new(48, 48, 0));
        var again = Assert.Single(view.Batches, batch => batch.Chunk == middle);
        Assert.Equal((new Vector3(1, 0, 0), new Vector4(1, 0, 0, 1)), (view.Spaces[again.Space].World.Translation, view.Spaces[again.Space].Tint));
        map.SetTile(0, 40, 40, Grass);
        Assert.DoesNotContain(Pack(scene, 20, new(48, 48, 0)).Batches, batch => batch.Chunk == middle);
    }

    [Fact]
    public void Layers_sort_with_the_sprites()
    {
        var scene = new Scene { SortingLayers = new(["Back", "Default", "Front"]) };
        void Sprite(string layer, short order, float red) => scene.CreateSprite("Sprite", default, new() { SortingLayer = layer, OrderInLayer = order, Tint = new(red, 1, 1, 1) });
        Sprite("Default", 0, 1);
        Sprite("Front", 0, 3);
        Add(scene, new()
        {
            Layers =
            [
                new() { Name = "Leaves", SortingLayer = "Default", OrderInLayer = 1, Tiles = TileGrid.Empty.With(default, Ground) },
                new() { Name = "Floor", SortingLayer = "Default", Tiles = TileGrid.Empty.With(default, Ground) },
            ],
        });
        foreach (var sort in Enum.GetValues<SpriteSortMode>())
        {
            var view = Pack(scene, sort: sort);
            Assert.Equal(["tiles", "1", "tiles", "3"], view.Batches.Select(batch => batch.Chunk is null ? view.Instances[batch.First].Color.X.ToString() : "tiles"));
        }
    }

    [Fact]
    public void A_pixel_perfect_view_puts_the_map_on_whole_pixels()
    {
        var scene = new Scene();
        var map = Add(scene, Map((new(0, 0), new(1, 1), Ground)));
        map.Node.Transform.Position = new(0.13f, -0.3f, 0);

        Vector3 At(float grid) => Pack(scene, pixelGrid: grid).Spaces[Assert.Single(Pack(scene).Batches).Space].World.Translation;

        Assert.Equal(new(0.13f, -0.3f, 0), At(0));
        Assert.Equal(new(0.125f, -0.3125f, 0), At(16));
    }

    [Fact]
    public void Animated_tiles_follow_the_game_clock()
    {
        var scene = new Scene();
        using var session = new ScriptSession(scene, null!, null!, null);
        Add(scene, Map((new(0, 0), new(3, 0), Water)));
        (int Count, int Region) Drawn()
        {
            var draw = Assert.Single(Pack(scene).Batches);
            return (draw.Count, Region(draw.Chunk!.Tiles[draw.First + draw.Count - 1]));
        }
        Assert.Equal((4, 5), Drawn());
        var time = new Time();
        void Run(int frames)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                time.Advance(0.05f);
                session.Update(time);
            }
        }
        Run(6);
        Assert.Equal((4, 6), Drawn());
        time.Scale = 0;
        Run(20);
        Assert.Equal((4, 6), Drawn());
    }

    [Fact]
    public void A_missing_region_or_tileset_warns_once_and_the_game_goes_on()
    {
        var scene = new Scene();
        var warnings = new List<string>();
        void Listen(LogLevel level, string message, LogContext context) { if (level == LogLevel.Warning) warnings.Add(message); }
        Log.Traced += Listen;
        try
        {
            Add(scene, Map((new(0, 0), new(1, 0), 1)), new() { Tiles = [new() { Id = 1, Region = "gone" }] });
            scene.CreateTilemap("Broken", default, new() { Tileset = "bad.tileset" });
            scene.ResolveTileset = _ => throw new InvalidDataException("It is damaged.");
            for (var frame = 0; frame < 3; frame++) Assert.Single(Pack(scene).Batches);
        }
        finally { Log.Traced -= Listen; }
        Assert.Single(warnings, message => message.Contains("no region 'gone'"));
        Assert.Single(warnings, message => message.Contains("It is damaged."));
    }

    [Fact]
    public void Solid_tiles_join_into_few_colliders()
    {
        int Pieces(TilemapSettings settings) => TileColliders.Build(settings, Tiles, default).Count;
        Assert.Equal(1, Pieces(Map((new(0, 0), new(31, 31), Ground))));
        // A floor with two walls.
        Assert.Equal(3, Pieces(Map((new(0, 0), new(31, 1), Ground), (new(0, 2), new(0, 20), Ground), (new(31, 2), new(31, 20), Ground))));
        // One-way rows stay apart so that each keeps its top.
        Assert.Equal(2, Pieces(Map((new(0, 0), new(9, 1), Platform))));
        Assert.Equal(1, Pieces(Map((new(0, 0), new(9, 0), Half))));
        Assert.Equal(3, Pieces(Map((new(0, 0), new(2, 0), Slope))));
        Assert.Equal(0, Pieces(Map((new(0, 0), new(9, 9), Grass))));

        // Two layers that overlap make one floor, and a layer without collision adds nothing.
        var first = Map((new(0, 0), new(9, 0), Ground)).Layers[0];
        var second = Map((new(5, 0), new(19, 0), Ground)).Layers[0];
        Assert.Equal(1, Pieces(new() { Layers = [first, second] }));
        Assert.Equal(20, TileColliders.Build(new() { Layers = [first, second] }, Tiles, default)[0].Max.X);
        Assert.Equal(10, TileColliders.Build(new() { Layers = [first, second with { Collision = false }] }, Tiles, default)[0].Max.X);
    }

    [Fact]
    public void Bodies_and_rays_meet_the_tiles_a_script_changes()
    {
        using var stage = new ForceStage();
        var node = stage.Add("Map", new() { Tilemap = Map((new(-40, -1), new(40, -1), Ground)) with { CollisionLayer = 3 } });
        var map = stage.App.GetTilemap(node)!;
        map.Tileset = Tiles;
        var crate = stage.Crate(new(0.5f, 2, 0));
        stage.Run(2);
        Assert.Equal(0.5f, crate.Transform.Position.Y, 0.02f);
        // Five chunks along the floor, one box each.
        var bodies = stage.App.Physics.Bodies.Where(body => body.Tag == node).ToArray();
        Assert.Equal((4, 4), (bodies.Length, bodies.Sum(body => body.Colliders.Count)));
        Assert.True(stage.App.Physics.Raycast(new Ray(new(20, 5, 0), -Vector3.UnitY), 10, out var hit));
        Assert.Equal((node, 3, 0f), (hit.Body.Tag, hit.Body.Layer, MathF.Round(hit.Point.Y, 3)));

        // A hole under the crate; the chunks that kept their tiles keep their bodies.
        map.Fill(0, new(-3, -1), new(3, -1), 0);
        stage.Run(1);
        Assert.True(crate.Transform.Position.Y < -2);
        Assert.Equal(2, stage.App.Physics.Bodies.Intersect(bodies).Count());

        node.Transform.Position = new(0, 3, 0);
        stage.Run(0.1f);
        Assert.True(stage.App.Physics.Raycast(new Ray(new(20, 9, 0), -Vector3.UnitY), 10, out hit));
        Assert.Equal(3, hit.Point.Y, 3);
        node.Components = null;
        stage.Run(0.1f);
        Assert.DoesNotContain(stage.App.Physics.Bodies, body => body.Tag == node);
    }

    /// <summary>A map that pops in from nothing: no colliders while its scale is 0 or its transform sheared, and no exception.</summary>
    [Fact]
    public void A_map_without_a_usable_pose_waits_for_one()
    {
        var scene = new Scene();
        var node = scene.CreateTilemap("Map", default, Map((new(0, 0), new(3, 0), Ground)));
        node.Runtime.Tilemap!.Tileset = Tiles;
        using var world = new PhysicsWorld();
        var bodies = new TilemapBodies(node);

        node.Transform.Scale = Vector3.Zero;
        bodies.Sync(scene, () => world);
        Assert.Empty(bodies.Bodies);
        node.Transform.Scale = Vector3.One;
        bodies.Sync(scene, () => world);
        Assert.Single(bodies.Bodies);
        node.Transform.Scale = new(1, 0, 1);
        bodies.Sync(scene, () => world);
        Assert.Empty(bodies.Bodies);

        node.Transform.Scale = Vector3.One;
        scene.Root.Transform.Scale = new(3, 1, 1);
        node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.6f);
        bodies.Sync(scene, () => world);
        Assert.Empty(bodies.Bodies);
        node.Transform.Rotation = Quaternion.Identity;
        bodies.Sync(scene, () => world);
        Assert.Single(bodies.Bodies);
    }

    [Fact]
    public void A_crouching_character_stays_down_when_a_platform_hides_a_solid_ceiling()
    {
        var scene = new Scene();
        var node = scene.CreateTilemap("Map", default, Map((new(-5, -1), new(5, -1), Ground), (new(-5, 2), new(5, 2), Platform), (new(-5, 3), new(5, 3), Ground)));
        node.Runtime.Tilemap!.Tileset = Tiles;
        node.Transform.Scale = new(1, 0.6f, 1);
        using var world = new PhysicsWorld();
        var bodies = new TilemapBodies(node);
        bodies.Sync(scene, () => world);
        var character = world.CreateCharacter(new CharacterOptions { Radius = 0.3f, Height = 2, CrouchingHeight = 1 }, new(0, 0.05f, 0));
        character.Crouch();
        for (var step = 0; step < 30; step++) character.Move(default, 1 / 60f);

        Assert.False(character.TryStand());
        node.Runtime.Tilemap.Fill(0, new(-5, 3), new(5, 3), 0);
        bodies.Sync(scene, () => world);
        Assert.True(character.TryStand());
    }

    [Theory]
    [InlineData(TileGrid.MaxCoordinate)]
    [InlineData(-TileGrid.MaxCoordinate)]
    public void Tiles_at_the_edge_of_the_grid_load_again(int edge)
    {
        var grid = TileGrid.Empty.With(new(edge, edge), 7);
        Assert.Equal(7, JsonSerializer.Deserialize<TileGrid>(JsonSerializer.Serialize(grid))![edge, edge]);
    }

    [Fact]
    public void Only_a_neighbour_tile_that_rules_read_rebuilds_a_chunk()
    {
        var images = new TileImages(new() { Tiles = [new() { Id = 1, Rule = new() { Kind = TileRuleKind.Edge16, Regions = [.. Enumerable.Range(0, 16).Select(slot => $"{slot}")] } }] }, _atlas, _ => { });
        var grid = TileGrid.Empty.WithRectangle(new(0, 0), new(63, 31), 1);
        var mesh = new TileChunkMesh(grid, new(0, 0), images, Vector2.One, 0);

        grid = grid.With(new(40, 9), 0);
        Assert.True(mesh.Matches(grid, new(0, 0)));
        Assert.False(mesh.Matches(grid.With(new(32, 9), 0), new(0, 0)));
        Assert.False(mesh.Matches(grid.With(new(9, 9), 0), new(0, 0)));
    }

    /// <summary>A character that jumps under a one-way platform two cells up, walks off a floor, and climbs a slope.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_character_jumps_through_a_platform_and_stands_on_it(bool browser)
    {
        var settings = Map((new(-5, -1), new(15, -1), Ground), (new(-2, 2), new(2, 2), Platform), (new(-5, 0), new(-5, 6), Ground),
            (new(8, 0), new(8, 0), Slope), (new(9, 0), new(12, 0), Ground));
        var character = new CharacterSettings { Radius = 0.3f, Height = 1, JumpSpeed = 9, StepOffset = 0.2f, SlopeLimit = 50 };
        var scene = new Scene();
        var node = scene.CreateTilemap("Map", default, settings);
        node.Runtime.Tilemap!.Tileset = Tiles;
        using var world = new PhysicsWorld();
        var bodies = new TilemapBodies(node);
        bodies.Sync(scene, () => world);
        var desktop = world.CreateCharacter(CharacterOptions.From(character), new(0, 0.05f, 0));
        var walker = scene.Root.Add(new Node("Walker") { Components = new() { Character = character } });
        walker.Transform.Position = new(0, 0.05f, 0);
        var web = new WebCharacter(walker, new WebPhysics(() => [scene]));

        var highest = Go(60, 0, jump: false);
        Assert.Equal((true, 0f), (Grounded(), MathF.Round(Feet().Y, 1)));
        highest = Go(1, 0, jump: true);
        highest = MathF.Max(highest, Go(90, 0, jump: false));
        Assert.True(highest > 3.1f, $"The platform stopped the jump at {highest}.");
        Assert.True(Grounded());
        Assert.Equal(3, Feet().Y, 0.06f);

        // Off the platform's end and down to the floor, then up the slope to the ground at 1. The browser's controller does
        // not climb a slope this steep, tile or not.
        Go(150, 2, jump: false);
        Assert.Equal((true, 0f), (Grounded(), MathF.Round(Feet().Y, 1)));
        if (browser) return;
        Go(180, 2, jump: false);
        Assert.InRange(Feet().X, 9, 13);
        Assert.Equal(1, Feet().Y, 0.06f);
        Go(900, -2, jump: false);
        Assert.InRange(Feet().X, -4, -3.6f);

        float Go(int frames, float speed, bool jump)
        {
            var top = float.NegativeInfinity;
            for (var frame = 0; frame < frames; frame++)
            {
                if (browser) web.Move(new(speed, 0, 0), 1 / 60f, jump);
                else
                {
                    if (jump) desktop.Jump();
                    desktop.Move(new(speed, 0, 0), 1 / 60f);
                }
                top = MathF.Max(top, Feet().Y);
            }
            return top;
        }

        Vector3 Feet() => browser ? walker.Transform.Position : desktop.FootPosition;
        bool Grounded() => browser ? web.Grounded : desktop.IsGrounded;
    }

    [Fact]
    public void Browser_queries_match_the_desktop()
    {
        var scene = new Scene();
        var node = scene.CreateTilemap("Map", new(1, 2, 0), Map((new(0, 0), new(40, 2), Ground), (new(3, 3), new(3, 3), Slope), (new(6, 4), new(9, 4), Platform), (new(10, 3), new(12, 3), Half)));
        node.Transform.Scale = new(0.5f, 1.5f, 1);
        node.Runtime.Tilemap!.Tileset = Tiles;
        using var world = new PhysicsWorld();
        new TilemapBodies(node).Sync(scene, () => world);
        var web = new WebPhysics(() => [scene]);
        var random = new Random(3);
        var hits = 0;
        for (var index = 0; index < 2000; index++)
        {
            var from = new Vector3(random.NextSingle() * 24 - 1, random.NextSingle() * 10 + 1, random.NextSingle() * 2 - 1);
            var ray = Ray.Create(from, new(random.NextSingle() - 0.5f, random.NextSingle() - 0.7f, random.NextSingle() * 0.2f - 0.1f));
            if (world.CheckSphere(from, 0.01f)) continue;
            var found = world.Raycast(ray, 30, out var expected);
            var actual = web.Raycast(ray, 30);
            Assert.Equal(found, actual is not null);
            if (actual is not { } hit) continue;
            hits++;
            Assert.Equal(expected.Distance, hit.Distance, 0.01f);
            Assert.True(Vector3.Dot(expected.Normal, hit.Normal) > 0.99f, $"{ray} {expected.Point} {expected.Normal} {hit.Normal}");
            Assert.Same(node, hit.Node);
        }
        Assert.True(hits > 100);
    }

    [Fact]
    public void A_tileset_reads_back_and_refuses_what_it_cannot_draw()
    {
        var read = Tileset.Parse(Tiles.ToJson());
        Assert.Equal(Tiles.Tiles[3].Polygon, read.Find(Slope)!.Polygon);
        Assert.Equal(("soft", 3f, 4f), (read.Find("grass")!.Property("sound"), read.Find("grass")!.Variants[0].Weight, read.Find(Water)!.FrameRate));
        Assert.True((read with { Tiles = [read.Tiles[0]] }).Find(Grass) is null);

        void Refuses(TileDefinition tile) => Assert.Throws<ArgumentException>(() => new Tileset { Tiles = [tile] }.Validate());
        Refuses(new());
        Refuses(new() { Id = TileDefinition.MaxId + 1 });
        Refuses(new() { Id = 1, Collision = TileCollision.Polygon, Polygon = [new(0, 0), new(1, 0), new(0.5f, 0.2f), new(0.5f, 1)] });
        Refuses(new() { Id = 1, Rule = new() { Kind = TileRuleKind.Edge16, Regions = new string[17] } });
        Assert.Throws<ArgumentException>(() => new Tileset { Tiles = [new() { Id = 1 }, new() { Id = 1 }] }.Validate());
        Assert.Throws<InvalidDataException>(() => Tileset.Parse("{"));
    }
}
