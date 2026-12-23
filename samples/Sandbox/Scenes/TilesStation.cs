using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

/// <summary>
/// Tilemaps from script: a side-view level on one Tilemap, with a tileset drawn in code. Earth picks its borders with a
/// 47-image rule and pipes theirs with a 16-image one, water is animated, planks are one-way platforms, and a character
/// walks over the colliders of the tiles. T shows the level or goes back, G digs where a ray from above lands, V hides the
/// layer in front, and M adds a map of 512 by 512 tiles, then zooms out to all of it, then removes it.
/// </summary>
internal sealed class TilesStation : KeyScript
{
    private const int Cell = 16, Slot = Cell + 2, Columns = 16;
    private const int Earth = 1, Water = 2, Plank = 3, SlopeUp = 4, SlopeDown = 5, Brick = 6, Flower = 7, Pipe = 8;
    private const int Back = 0, Ground = 1, Front = 2;
    private const int Large = 512;
    private static readonly Vector3 Place = new(-108, -4.5f, 0);

    private static readonly string[] Regions =
    [
        .. Enumerable.Range(0, 47).Select(slot => $"earth/{slot}"), "earth/46b", "earth/46c", "water/0", "water/1", "water/2", "water/3",
        "plank", "slope/up", "slope/down", "brick", "flower/0", "flower/1", "hero", .. Enumerable.Range(0, 16).Select(slot => $"pipe/{slot}"),
    ];

    private Texture? _colors, _normals;
    private Tileset _tileset = null!;
    private Node? _level, _hero, _large;
    private (Vector3 Position, float Size) _view;
    private float _direction = 1;

    public override void Update(Time time)
    {
        if (Pressed(Key.T))
        {
            if (_level is null) Open();
            else Close();
        }
        if (_level is null) return;
        Walk(time.Delta);
        if (Pressed(Key.G)) Dig();
        if (Pressed(Key.V))
        {
            var map = App.GetTilemap(_level)!;
            map.EditLayer(Front, layer => layer with { Visible = !layer.Visible });
            Log.Info($"Tile demo: Behaviour set the front layer's Visible to {map.Settings.Layers[Front].Visible}.");
        }
        if (Pressed(Key.M)) ToggleLarge();
    }

    public override void Stop()
    {
        _colors?.Dispose();
        _normals?.Dispose();
    }

    private void Open()
    {
        if (_colors is null) DrawTiles();
        _level = new Node("Tile level") { Transform = { Position = Place } };
        _level.Components = new() { Tilemap = new()
        {
            CellSize = new(0.5f),
            Layers =
            [
                new() { Name = "Back", SortingLayer = "Ground", Lit = true, Collision = false },
                new() { Name = "Ground" },
                new() { Name = "Front", OrderInLayer = 10, Collision = false },
            ],
        } };
        // Spawn also gives the tiles their colliders, which adding the node alone does not.
        App.Spawn(_level);
        var map = App.GetTilemap(_level)!;
        (map.Texture, map.NormalMap, map.Tileset) = (_colors, _normals, _tileset);

        map.Fill(Back, new(0, 0), new(31, 17), Brick);
        map.Fill(Ground, new(0, 0), new(31, 3), Earth);
        map.Fill(Ground, new(9, 4), new(12, 5), Earth);
        map.SetTiles(Ground, [(new(8, 4), SlopeUp), (new(9, 5), SlopeUp), (new(13, 4), SlopeDown), (new(12, 5), SlopeDown), (new(8, 5), 0)]);
        map.Fill(Ground, new(23, 2), new(27, 3), Water);
        map.Fill(Ground, new(15, 6), new(19, 6), Plank);
        map.Fill(Ground, new(20, 9), new(28, 12), Earth);
        map.Fill(Ground, new(23, 10), new(25, 11), 0);
        map.Fill(Front, new(2, 12), new(6, 12), Pipe);
        map.Fill(Front, new(4, 10), new(4, 15), Pipe);
        map.Fill(Front, new(6, 9), new(6, 12), Pipe);
        map.SetTiles(Front, Enumerable.Range(0, 32).Where(x => x % 3 != 1 && map.GetTile(Ground, x, 4) == 0 && map.GetTile(Ground, x, 3) == Earth).Select(x => (new TileCell(x, 4), Flower)));

        var lamp = _level.Add(new Node("Lamp") { Components = new() { PointLight = new() { Color = new(1, 0.72f, 0.4f), Intensity = 8, Range = 8 } } });
        lamp.Transform.Position = new(9, 5.5f, 1);

        // The node of a character is at its feet.
        _hero = App.Spawn(new Node("Tile hero") { Components = new() { Character = new() { Radius = 0.25f, Height = 0.55f, StepOffset = 0.1f, JumpSpeed = 6, SlopeLimit = 50, Keyboard = false } }, Transform = { Position = map.CellToWorld(new(1, 4)) } });
        var look = _hero.Add(new Node("Look") { Components = new() { Sprite = new() { Region = "hero", PixelsPerUnit = 20, OrderInLayer = 5 } } });
        App.GetSprite(look)!.Texture = _colors;

        _view = (Scene.MainCamera.Position, Scene.MainCamera.OrthographicSize);
        Scene.MainCamera.Position = Place + new Vector3(8, 4.5f, 10);
        Log.Info($"Tile demo: Behaviour built {map.Settings.Layers.Sum(layer => layer.Tiles.Count)} tiles in {map.Settings.Layers.Length} layers.");
    }

    private void Close()
    {
        Remove(ref _large);
        Remove(ref _hero);
        Remove(ref _level);
        (Scene.MainCamera.Position, Scene.MainCamera.OrthographicSize) = _view;
        Log.Info("Tile demo: Behaviour removed the level.");
    }

    /// <summary>Walks to and fro, and jumps where the map has a wall ahead or a one-way platform above.</summary>
    private void Walk(float delta)
    {
        if (App.GetCharacter(_hero!) is not { } character) return;
        var map = App.GetTilemap(_level!)!;
        var x = character.FootPosition.X - Place.X;
        if (x > 11) _direction = -1;
        if (x < 0.7f) _direction = 1;
        var ahead = map.WorldToCell(character.FootPosition + new Vector3(_direction * 0.5f, 0.2f, 0));
        if (character.IsGrounded && (map.GetDefinition(Ground, ahead) is { Collision: TileCollision.Full }
            || map.GetDefinition(Ground, ahead + new TileCell(0, 2)) is { OneWay: true })) character.Jump();
        character.Move(new(_direction * 2.5f, 0, 0), delta);
    }

    private void Dig()
    {
        var map = App.GetTilemap(_level!)!;
        var above = map.CellToWorld(new(24, 17));
        if (!App.Physics.Raycast(new Ray(above, -Vector3.UnitY), 20, out var hit)) return;
        var cell = map.WorldToCell(hit.Point - hit.Normal * 0.1f);
        var tile = map.GetDefinition(Ground, cell)!;
        map.Fill(Ground, cell, cell + new TileCell(1, -3), 0);
        Log.Info($"Tile demo: Behaviour dug {tile.Name}, which sounds like {tile.Property("sound")}, at {cell.X}, {cell.Y}.");
    }

    private void ToggleLarge()
    {
        var camera = Scene.MainCamera;
        if (_large is null)
        {
            var grid = TileGrid.Empty.With(Enumerable.Range(0, Large * Large).Select(i => (Cell: new TileCell(i % Large, i / Large), i))
                .Select(at => (at.Cell, MathF.Sin(at.Cell.X * 0.13f) + MathF.Sin(at.Cell.Y * 0.17f + at.Cell.X * 0.05f) > -0.3f ? Earth : Water)));
            _large = Scene.CreateTilemap("Large map", new(-600, -128, 0), new() { CellSize = new(0.5f), Layers = [new() { Tiles = grid, Collision = false }] });
            var map = App.GetTilemap(_large)!;
            (map.Texture, map.Tileset) = (_colors, _tileset);
            camera.Position = new(-472, 0, 10);
            Log.Info($"Tile demo: Behaviour added a map of {grid.Count} tiles.");
        }
        else if (camera.OrthographicSize < 100) camera.OrthographicSize = 128;
        else
        {
            Remove(ref _large);
            (camera.OrthographicSize, camera.Position) = (_view.Size, Place + new Vector3(8, 4.5f, 10));
            Log.Info("Tile demo: Behaviour removed the large map.");
        }
    }

    private static void Remove(ref Node? node)
    {
        node?.Parent?.Remove(node);
        node = null;
    }

    private void DrawTiles()
    {
        // Each region has a copy of its edge pixels around it, as the Extrude import setting makes.
        var (width, height) = (Slot * Columns, Slot * ((Regions.Length + Columns - 1) / Columns));
        var colors = new byte[width * height * 4];
        var normals = new byte[colors.Length];
        for (var i = 0; i < width * height; i++)
        {
            var (px, py) = (i % width, i / width);
            var region = py / Slot * Columns + px / Slot;
            if (region >= Regions.Length) continue;
            var (x, y) = (Math.Clamp(px % Slot - 1, 0, Cell - 1), Math.Clamp(py % Slot - 1, 0, Cell - 1));
            Texel(Regions[region], x, y).CopyTo(colors, i * 4);
            var normal = Vector3.Normalize(Regions[region] == "brick" && !Mortar(x, y) ? new(x % 8 == 1 ? -0.8f : x % 8 == 7 ? 0.8f : 0, y % 8 == 1 ? 0.8f : y % 8 == 7 ? -0.8f : 0, 1) : Vector3.UnitZ);
            for (var axis = 0; axis < 3; axis++) normals[i * 4 + axis] = (byte)MathF.Round((normal[axis] * 0.5f + 0.5f) * 255);
            normals[i * 4 + 3] = 255;
        }
        var sampling = new TextureSampling(TextureFilter.Point, TextureWrap.Clamp, Mipmaps: false);
        _colors = new Texture(App.Graphics, width, height, colors, sampling: sampling)
        {
            Sprites = new SpriteSheet(width, height, Regions.Select((name, index) =>
                new SpriteRegion(name, index % Columns * Slot + 1, index / Columns * Slot + 1, Cell, Cell) { Pivot = new(0.5f, 0) })),
        };
        _normals = new Texture(App.Graphics, width, height, normals, srgb: false, sampling: sampling);

        var stone = new Dictionary<string, string> { ["sound"] = "stone" };
        _tileset = new()
        {
            Tiles =
            [
                new()
                {
                    Id = Earth, Name = "Earth", Collision = TileCollision.Full, Properties = new() { ["sound"] = "earth" },
                    Rule = new()
                    {
                        Kind = TileRuleKind.Blob47, Regions = [.. Enumerable.Range(0, 47).Select(slot => $"earth/{slot}")],
                        Variants = [new(46, "earth/46b", 0.3f), new(46, "earth/46c", 0.15f)], ConnectsTo = [SlopeUp, SlopeDown, Water],
                    },
                },
                new() { Id = Water, Name = "Water", Frames = ["water/0", "water/1", "water/2", "water/3"], FrameRate = 6 },
                new() { Id = Plank, Name = "Plank", Region = "plank", Collision = TileCollision.Polygon, Polygon = [new(0, 0.7f), new(1, 0.7f), new(1, 1), new(0, 1)], OneWay = true, Properties = stone },
                new() { Id = SlopeUp, Name = "Slope up", Region = "slope/up", Collision = TileCollision.Polygon, Polygon = [new(0, 0), new(1, 0), new(1, 1)] },
                new() { Id = SlopeDown, Name = "Slope down", Region = "slope/down", Collision = TileCollision.Polygon, Polygon = [new(0, 0), new(1, 0), new(0, 1)] },
                new() { Id = Brick, Name = "Brick", Region = "brick", Collision = TileCollision.Full, Properties = stone },
                new() { Id = Flower, Name = "Flower", Region = "flower/0", Variants = [new("flower/1", 0.7f)] },
                new() { Id = Pipe, Name = "Pipe", Rule = new() { Kind = TileRuleKind.Edge16, Regions = [.. Enumerable.Range(0, 16).Select(slot => $"pipe/{slot}")] } },
            ],
        };
    }

    private static bool Mortar(int x, int y) => y % 8 == 0 || (x + y / 8 * 4) % 8 == 0;

    private static byte[] Texel(string region, int x, int y)
    {
        var (name, slot) = region.Split('/') is [var kind, var number] ? (kind, number) : (region, "");
        return name switch
        {
            "earth" => slot switch
            {
                "46b" => new Vector2(x - 6.5f, y - 8.5f).Length() < 3.2f ? Gray(x + y) : Soil(x, y),
                "46c" => (x - y + 16) % 9 == 0 && x is > 2 and < 14 ? [222, 210, 180, 255] : Soil(x, y),
                _ => EarthTexel(TileRules.SlotMask(TileRuleKind.Blob47, int.Parse(slot, System.Globalization.CultureInfo.InvariantCulture)), x, y),
            },
            "water" => y < 2 ? [180, 226, 255, 255] : (x + y / 2 * 5 + int.Parse(slot, System.Globalization.CultureInfo.InvariantCulture) * 4) % 16 < 5 && y % 4 == 1 ? [110, 190, 240, 255] : [46, 110, 190, 255],
            "plank" => y > 4 ? new byte[4] : y is 0 or 4 || x % 8 == 0 ? [84, 48, 32, 255] : [190, 120, 66, 255],
            "slope" => Slope(slot == "up" ? x : 15 - x, x, y),
            "brick" => Mortar(x, y) ? [58, 68, 102, 255] : [139, 155, 180, 255],
            "flower" => FlowerTexel(slot == "0", x, y),
            "hero" => Hero(x, y),
            _ => PipeTexel(int.Parse(slot, System.Globalization.CultureInfo.InvariantCulture), x, y),
        };

        static byte[] Gray(int shade) => shade % 5 == 0 ? [150, 150, 160, 255] : [110, 112, 126, 255];
        static byte[] Soil(int x, int y) => (x * 7 + y * 11) % 23 == 0 ? [88, 50, 44, 255] : [130, 78, 60, 255];
        static byte[] Grass(int depth) => depth < 1 ? [38, 92, 66, 255] : depth < 4 ? [99, 199, 77, 255] : [62, 137, 72, 255];

        // The bits of a blob slot go clockwise from the top: a side that is off is a border, and a corner that is off between
        // two sides that are on is an inner corner.
        static byte[] EarthTexel(int mask, int x, int y)
        {
            var depth = 99;
            if ((mask & 1) == 0) depth = Math.Min(depth, y);
            if ((mask & 4) == 0) depth = Math.Min(depth, 15 - x);
            if ((mask & 16) == 0) depth = Math.Min(depth, 15 - y);
            if ((mask & 64) == 0) depth = Math.Min(depth, x);
            if ((mask & 5) == 0 && 15 - x + y < 3 || (mask & 20) == 0 && 30 - x - y < 3 || (mask & 80) == 0 && x + 15 - y < 3 || (mask & 65) == 0 && x + y < 3) return new byte[4];
            if ((mask & 7) == 5) depth = Math.Min(depth, Math.Max(15 - x, y));
            if ((mask & 28) == 20) depth = Math.Min(depth, Math.Max(15 - x, 15 - y));
            if ((mask & 112) == 80) depth = Math.Min(depth, Math.Max(x, 15 - y));
            if ((mask & 193) == 65) depth = Math.Min(depth, Math.Max(x, y));
            return depth < 5 ? Grass(depth) : Soil(x, y);
        }

        static byte[] Slope(int rise, int x, int y) => 15 - y > rise ? new byte[4] : rise - (15 - y) < 5 ? Grass(rise - (15 - y)) : Soil(x, y);

        static byte[] FlowerTexel(bool tall, int x, int y)
        {
            var middle = new Vector2(8, tall ? 6 : 10);
            var away = (new Vector2(x, y) - middle).Length();
            return away < 1.5f ? [254, 231, 97, 255] : away < 3.4f ? tall ? [246, 117, 122, 255] : [235, 235, 255, 255] : x == 8 && y > middle.Y ? [62, 137, 72, 255] : new byte[4];
        }

        static byte[] Hero(int x, int y)
        {
            if (y > 14 || new Vector2(x - 7.5f, (y - 9) * (y > 9 ? 0.9f : 1)).Length() > 6.4f) return new byte[4];
            if (y is > 6 and < 10 && x is 6 or 10) return [24, 20, 37, 255];
            return new Vector2(x - 7.5f, (y - 9) * (y > 9 ? 0.9f : 1)).Length() > 5.4f ? [24, 20, 37, 255] : y < 6 ? [255, 190, 90, 255] : [247, 118, 34, 255];
        }

        // The bits of an Edge16 slot: 1 up, 2 right, 4 down, 8 left.
        static byte[] PipeTexel(int mask, int x, int y)
        {
            var across = Math.Min(Math.Abs(2 * x - 15), 99);
            var along = Math.Abs(2 * y - 15);
            var inside = across < 6 && along < 6 || (mask & 1) != 0 && across < 6 && y < 8 || (mask & 4) != 0 && across < 6 && y > 7
                || (mask & 2) != 0 && along < 6 && x > 7 || (mask & 8) != 0 && along < 6 && x < 8;
            if (!inside) return across < 9 && along < 9 && mask is not (5 or 10) ? [24, 20, 37, 255] : new byte[4];
            return (x + y) % 16 < 3 ? [210, 236, 240, 255] : [90, 150, 170, 255];
        }
    }
}
