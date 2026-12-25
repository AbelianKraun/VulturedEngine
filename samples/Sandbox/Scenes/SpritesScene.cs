using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// 2D games: a top-down clearing drawn only with Sprite components, seen by an orthographic camera. <see cref="SpriteStation"/>
/// builds it from script and owns its keys.
/// </summary>
internal sealed class SpritesScene : DemoScene
{
    private SceneRuntime? _runtime;

    public override string Name => "2d";
    public override string Description =>
        "Sprites from one atlas: sorting layers and sort by Y, tiled ground, a nine-slice panel, lit bricks with a normal map, and 10,000 sprites in one draw. W opens a level with an animated knight, a pixel-perfect 2D camera and parallax. T opens a tilemap level. E opens a yard with 2D physics: crates, a hinge bridge, a cart and a platformer character. N opens a tile level at night, with 2D lights and soft shadows. 1 opens a puppet with 2D bones: it waves, and its other arm follows a firefly.";
    public override bool FreeCamera => false;

    protected override void OnLoad()
    {
        var camera = Scene.MainCamera;
        camera.Projection = ProjectionMode.Orthographic;
        camera.OrthographicSize = 4.5f;
        camera.Position = new(0, 0, 10);
        camera.LookAt(Vector3.Zero);
        var rendering = Scene.Rendering;
        // Exposure 1 and the neutral curve keep the authored colours; the lens effects are for perspective views.
        (rendering.Exposure, rendering.BloomStrength, rendering.SpriteSort) = (1, 0, SpriteSortMode.Y);
        var post = rendering.PostProcessing;
        (post.Fxaa, post.DepthOfField, post.MotionBlur, post.ToneMapping) = (false, false, false, ToneMapping.Neutral);

        _runtime = new SceneRuntime(App, Scene, assets: new() { ReadPcm = SurfaceSounds.Read });
        _runtime.App.AddBehaviour<SpriteStation>(Scene.Root.Add(new Node("Sprite station")));
        _runtime.App.AddBehaviour<SpriteLevel>(Scene.Root.Add(new Node("Sprite level")));
        _runtime.App.AddBehaviour<TilesStation>(Scene.Root.Add(new Node("Tiles station")));
        _runtime.App.AddBehaviour<Physics2DStation>(Scene.Root.Add(new Node("2D physics station")));
        _runtime.App.AddBehaviour<NightLevelStation>(Scene.Root.Add(new Node("Night level station")));
        _runtime.App.AddBehaviour<PuppetStation>(Scene.Root.Add(new Node("Puppet station")));
    }

    public override void Update(float deltaSeconds) => _runtime!.Update(Time);

    protected override void OnUnload() => _runtime?.Dispose();
}

/// <summary>
/// Sprites from script: a texture drawn in code and cut into named regions, sorting layers, animation by region name, and
/// sprites added, changed and removed while the scene runs. O switches sorting between Y and depth, L switches the bricks
/// between lit and unlit, X flips the slimes, P widens the panel, B adds or removes 10,000 sprites.
/// </summary>
internal sealed class SpriteStation : KeyScript
{
    private const int Cell = 16;
    private const int Crowd = 10_000;

    // Cells of the atlas, one letter per texel; see Color for the palette.
    private static readonly (string Name, string[] Rows)[] Art =
    [
        ("slime/0",
        [
            "................", "................", ".....kkkkkk.....", "...kkgggggGkk...", "..kggwwggggGGk..", "..kgwwggggggGk..",
            ".kggwgggggggGGk.", ".kgggkkggkkgGGk.", ".kgggwkggwkgGGk.", ".kgggkkggkkgGGk.", ".kggpggggggpGGk.", ".kgggggkkgggGGk.",
            ".kGgggggggGGGGk.", "..kGGGGGGGGGGk..", "...kkkkkkkkkk...", "................",
        ]),
        ("slime/1",
        [
            "................", "................", "................", "................", "....kkkkkkkk....", "..kkggggggGGkk..",
            ".kggwwgggggGGGk.", ".kgwwggggggggGk.", "kggwgkkggkkggGGk", "kggggwkggwkggGGk", "kggggkkggkkggGGk", "kggpggggggggpGGk",
            "kgggggkkkkgggGGk", "kGggggggggGGGGGk", ".kkkkkkkkkkkkkk.", "................",
        ]),
        ("bush",
        [
            "................", ".....kkkk.......", "...kkGgggkkk....", "..kGggggGgggk...", ".kGgggGggggGGk..", ".kgggggggGgggGk.",
            "kGggGgggggggGGk.", "kGggggggGggggGGk", "kGGgggGggggGgGGk", ".kGGggggggggGGk.", ".kGGGGgggGGGGGk.", "..kkGGGGGGGGkk..",
            "....kknnnnkk....", "......knnk......", "......knnk......", "......kkkk......",
        ]),
        ("grass",
        [
            "ffffffffffffffff", "ffffffffffffffff", "fffFffffffffffff", "ffFfFfffffffffff", "fffffffffffFffff", "ffffffffffFfFfff",
            "ffffffffffffffff", "ffffffffffffffff", "fffffFffffffffff", "ffffFfFfffffffff", "ffffffffffffffff", "fffffffffffffFff",
            "FffffffffffffffF", "ffffffffffffffff", "ffffffffFfffffff", "fffffffFfFffffff",
        ]),
        ("panel",
        [
            ".kkkkkkkkkkkkkk.", "kyyyyyyyyyyyyyyk", "kyooooooooooooyk", "kyokkkkkkkkkkoyk", "kyokmmmmmmmmkoyk", "kyokmmmmmmmmkoyk",
            "kyokmmmmmmmmkoyk", "kyokmmmmmmmmkoyk", "kyokmmmmmmmmkoyk", "kyokmmmmmmmmkoyk", "kyokmmmmmmmmkoyk", "kyokmmmmmmmmkoyk",
            "kyokkkkkkkkkkoyk", "kyooooooooooooyk", "kyyyyyyyyyyyyyyk", ".kkkkkkkkkkkkkk.",
        ]),
    ];

    private readonly List<Node> _slimes = [];
    private readonly List<Texture> _textures = [];
    private Texture _atlas = null!;
    private Node _bricks = null!, _panel = null!;
    private Node? _crowd;
    private float _time;

    public override void Start()
    {
        App.SortingLayers.Set(["Ground", SortingLayers.Default, "Interface"]);

        // Each region has a copy of its edge pixels around it, as the Extrude import setting makes.
        const int slot = Cell + 2;
        _atlas = Draw(slot * Art.Length, slot, (x, y) => Color(Art[x / slot].Rows[Math.Clamp(y - 1, 0, Cell - 1)][Math.Clamp(x % slot - 1, 0, Cell - 1)]));
        _atlas.Sprites = new SpriteSheet(_atlas.Width, _atlas.Height, Art.Select((art, index) =>
            new SpriteRegion(art.Name, index * slot + 1, 1, Cell, Cell)
            {
                // Characters and bushes stand on the node, so sort by Y compares their feet.
                Pivot = art.Name is "grass" or "panel" ? new(0.5f) : new(0.5f, 0.1f),
                Borders = art.Name == "panel" ? new(4) : default,
            }));

        Add("Grass", Vector3.Zero, new() { Region = "grass", SortingLayer = "Ground", Mode = SpriteDrawMode.Tiled, Size = new(18, 10), PixelsPerUnit = Cell });
        for (var i = 0; i < 9; i++)
            Add($"Bush {i}", new(-6.4f + i * 1.05f, 0.6f * MathF.Sin(i * 1.7f) - 0.6f, 0), new() { Region = "bush", PixelsPerUnit = 12 });
        for (var i = 0; i < 5; i++)
            _slimes.Add(Add($"Slime {i}", default, new()
            {
                Region = "slime/0", PixelsPerUnit = 14, Tint = new(SharedAssets.HueToRgb(i / 5f) * 0.5f + new Vector3(0.5f), 1),
            }));

        // A lit wall: the lamp and the ambient light shade it through its normal map.
        var colors = Draw(Cell, Cell, (x, y) => Mortar(x, y) ? Color('m') : Color('b'), repeat: true);
        var normals = Draw(Cell, Cell, BrickNormal, repeat: true, srgb: false);
        _bricks = Node.Add(new Node("Bricks") { Components = new() { Sprite = new() { Lit = true, Mode = SpriteDrawMode.Tiled, Size = new(4, 5), PixelsPerUnit = Cell } } });
        _bricks.Transform.Position = new(5.4f, 0.4f, 0);
        (App.GetSprite(_bricks)!.Texture, App.GetSprite(_bricks)!.NormalMap) = (colors, normals);
        var lamp = Node.Add(new Node("Lamp") { Components = new() { PointLight = new() { Color = new(1, 0.72f, 0.4f), Intensity = 6, Range = 6 } } });
        lamp.Transform.Position = new(4.6f, 1.2f, 0.8f);

        _panel = Add("Panel", new(-4.6f, 3.3f, 0), new()
        {
            Region = "panel", SortingLayer = "Interface", Mode = SpriteDrawMode.Sliced, Size = new(5, 1.4f), PixelsPerUnit = Cell,
        });
        Log.Info($"Sprite demo: Behaviour built the clearing from {_atlas.Sprites.Regions.Count} regions.");
    }

    public override void Update(Time time)
    {
        _time += time.Delta;
        for (var i = 0; i < _slimes.Count; i++)
        {
            var angle = _time * 0.5f + i * MathF.Tau / _slimes.Count;
            _slimes[i].Transform.Position = new(-2.2f + MathF.Cos(angle) * 3.4f, -0.8f + MathF.Sin(angle) * 1.1f, 0);
            App.GetSprite(_slimes[i])!.Region = (int)(_time * 4 + i) % 2 == 0 ? "slime/0" : "slime/1";
        }

        var rendering = Scene.Rendering;
        if (Pressed(Key.O))
        {
            rendering.SpriteSort = rendering.SpriteSort == SpriteSortMode.Y ? SpriteSortMode.Depth : SpriteSortMode.Y;
            Log.Info($"Sprite demo: Behaviour sorts by {rendering.SpriteSort}.");
        }
        if (Pressed(Key.L))
        {
            var wall = App.GetSprite(_bricks)!;
            wall.Settings = wall.Settings with { Lit = !wall.Settings.Lit };
            Log.Info($"Sprite demo: Behaviour set the bricks' Lit to {wall.Settings.Lit}.");
        }
        if (Pressed(Key.X))
            foreach (var slime in _slimes.Select(node => App.GetSprite(node)!)) slime.Settings = slime.Settings with { FlipX = !slime.Settings.FlipX };
        if (Pressed(Key.P))
        {
            var panel = App.GetSprite(_panel)!;
            panel.Settings = panel.Settings with { Size = new(panel.Settings.Size.X > 5 ? 5 : 6.4f, 1.4f) };
            Log.Info($"Sprite demo: Behaviour set the panel to {panel.Settings.Size.X.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} units.");
        }
        if (Pressed(Key.B)) ToggleCrowd();
    }

    public override void Stop()
    {
        foreach (var texture in _textures) texture.Dispose();
    }

    private void ToggleCrowd()
    {
        if (_crowd is not null)
        {
            _crowd.Parent?.Remove(_crowd);
            _crowd = null;
            Log.Info("Sprite demo: Behaviour removed the crowd.");
            return;
        }
        _crowd = Node.Add(new Node("Crowd"));
        var random = new Random(7);
        for (var i = 0; i < Crowd; i++)
        {
            var node = _crowd.Add(new Node($"Crowd {i}") { Components = new() { Sprite = new() { Region = "slime/0", PixelsPerUnit = 48 } } });
            node.Transform.Position = new(random.NextSingle() * 15 - 7.5f, random.NextSingle() * 8 - 4, 0);
            App.GetSprite(node)!.Texture = _atlas;
        }
        Log.Info($"Sprite demo: Behaviour added {Crowd} sprites.");
    }

    private Node Add(string name, Vector3 position, SpriteSettings settings)
    {
        var node = Scene.CreateSprite(name, position, settings);
        App.GetSprite(node)!.Texture = _atlas;
        return node;
    }

    private Texture Draw(int width, int height, Func<int, int, (byte R, byte G, byte B, byte A)> texel, bool repeat = false, bool srgb = true)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = texel(i % width, i / width);
        var texture = new Texture(App.Graphics, width, height, pixels, srgb: srgb,
            sampling: new(TextureFilter.Point, repeat ? TextureWrap.Repeat : TextureWrap.Clamp, Mipmaps: false));
        _textures.Add(texture);
        return texture;
    }

    private static bool Mortar(int x, int y) => y % 8 == 0 || (x + y / 8 * 8) % 16 == 0;

    /// <summary>Each brick's edge texels lean away from its middle. Green points up the image.</summary>
    private static (byte, byte, byte, byte) BrickNormal(int x, int y)
    {
        if (Mortar(x, y)) return (128, 128, 255, 255);
        var (column, row) = ((x + y / 8 * 8) % 16, y % 8);
        var normal = Vector3.Normalize(new(column <= 2 ? -0.8f : column >= 14 ? 0.8f : 0, row <= 2 ? 0.8f : row >= 6 ? -0.8f : 0, 1));
        return (Byte(normal.X), Byte(normal.Y), Byte(normal.Z), 255);

        static byte Byte(float value) => (byte)MathF.Round((value * 0.5f + 0.5f) * 255);
    }

    internal static (byte, byte, byte, byte) Color(char letter) => letter switch
    {
        'k' => (24, 20, 37, 255), 'g' => (99, 199, 77, 255), 'G' => (62, 137, 72, 255), 'w' => (255, 255, 255, 255),
        'p' => (246, 117, 122, 255), 'm' => (58, 68, 102, 255), 'b' => (139, 155, 180, 255), 'n' => (116, 63, 57, 255),
        'f' => (72, 138, 74, 255), 'F' => (99, 168, 84, 255), 'y' => (254, 231, 97, 255), 'o' => (247, 118, 34, 255), _ => default,
    };
}
