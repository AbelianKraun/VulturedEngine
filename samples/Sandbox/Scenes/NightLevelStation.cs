using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// 2D lights from script: a tile level at night. The moon tints every sorting layer, torches flicker, a lantern swings from
/// a chain, a window lets a barred patch of light in, and lava glows over its pool. Tiles cast shadows with their collision
/// shapes, and crates, a wheel and a crowned statue with the outline of their sprites. N shows the level or goes back, J
/// switches between soft and sharp shadows, I adds the scene's own lights to the 2D ones, K makes the statue and the wheel
/// shade themselves, R puts the torches out, and Y replaces the level with 64 lights among 2,000 casters.
/// </summary>
internal sealed class NightLevelStation : KeyScript
{
    private const int Cell = 16;
    private const int Stone = 1, Wall = 2, Beam = 3;
    private const int CrowdLights = 64, CrowdCasters = 2000;
    private static readonly Vector3 Place = new(-160, -4.5f, 0);

    private readonly Dictionary<string, Texture> _textures = [];
    private readonly List<Node> _torches = [];
    private Tileset _tileset = null!;
    private Node? _level, _crowd;
    private Node _statue = null!, _wheel = null!;
    private (Vector3 Position, float Size, SpriteLighting Lighting, float Bloom) _view;

    public override void Update(Time time)
    {
        if (Pressed(Key.N))
        {
            if (_level is null) Open();
            else Close();
        }
        if (_level is null) return;
        if (Pressed(Key.J))
        {
            var softness = App.GetLight2D(_torches[0])!.Settings.ShadowSoftness > 0 ? 0 : 0.18f;
            foreach (var light in Lights()) light.Settings = light.Settings with { ShadowSoftness = softness };
            Log.Info($"Night level: Behaviour set the lights' ShadowSoftness to {(softness > 0 ? "0.18" : "0")}.");
        }
        if (Pressed(Key.I))
        {
            Scene.Rendering.SpriteLighting = Scene.Rendering.SpriteLighting == SpriteLighting.Lights2DOnly ? SpriteLighting.SceneAndLights2D : SpriteLighting.Lights2DOnly;
            Log.Info($"Night level: Behaviour set SpriteLighting to {Scene.Rendering.SpriteLighting}.");
        }
        if (Pressed(Key.K))
        {
            foreach (var caster in new[] { _statue, _wheel }.Select(node => App.GetShadowCaster2D(node)!)) caster.Settings = caster.Settings with { SelfShadow = !caster.Settings.SelfShadow };
            Log.Info($"Night level: Behaviour set the statue's SelfShadow to {App.GetShadowCaster2D(_statue)!.Settings.SelfShadow}.");
        }
        if (Pressed(Key.R))
        {
            foreach (var torch in _torches) torch.Visible = !torch.Visible;
            Log.Info($"Night level: Behaviour {(_torches[0].Visible ? "lit the torches" : "put the torches out")}.");
        }
        if (Pressed(Key.Y)) ToggleCrowd();
    }

    public override void Stop()
    {
        foreach (var texture in _textures.Values) texture.Dispose();
    }

    private IEnumerable<Light2D> Lights() => Everything(_level!).Select(node => App.GetLight2D(node)).OfType<Light2D>().Where(light => light.Settings.CastShadows);

    private static IEnumerable<Node> Everything(Node node) => node.Children.SelectMany(Everything).Prepend(node);

    private void Open()
    {
        if (_textures.Count == 0) DrawTextures();
        _level = Node.Add(new Node("Night level") { Transform = { Position = Place } });

        // The moon: a different ambient light for the wall behind and for what stands in front of it.
        Light("Moon on the wall", default, new() { Type = Light2DType.Global, Color = new(0.32f, 0.42f, 0.8f), Intensity = 0.09f, SortingLayers = ["Ground"] });
        Light("Moon", default, new() { Type = Light2DType.Global, Color = new(0.32f, 0.42f, 0.8f), Intensity = 0.2f, SortingLayers = [SortingLayers.Default] });

        var tiles = _level.Add(new Node("Night tiles")
        {
            Components = new()
            {
                Tilemap = new()
                {
                    CellSize = new(0.5f),
                    Layers = [new() { Name = "Wall", SortingLayer = "Ground", Lit = true, Collision = false }, new() { Name = "Stone", Lit = true }],
                },
                ShadowCaster2D = new() { Shape = ShadowCaster2DShape.Tilemap },
            },
        });
        var map = App.GetTilemap(tiles)!;
        (map.Texture, map.NormalMap, map.Tileset) = (_textures["tiles"], _textures["tiles normal"], _tileset);
        map.Fill(0, new(0, 0), new(31, 17), Wall);
        map.Fill(1, new(0, 0), new(31, 2), Stone);
        map.Fill(1, new(22, 1), new(26, 2), 0);
        map.Fill(1, new(0, 17), new(31, 17), Stone);
        map.Fill(1, new(0, 3), new(0, 16), Stone);
        map.Fill(1, new(31, 3), new(31, 16), Stone);
        map.Fill(1, new(1, 3), new(4, 4), Stone);
        map.Fill(1, new(5, 9), new(9, 9), Beam);
        map.Fill(1, new(18, 8), new(22, 8), Beam);
        map.Fill(1, new(27, 3), new(30, 6), Stone);
        map.Fill(1, new(14, 13), new(15, 16), Stone);

        _torches.Clear();
        Torch("Torch left", new(3.7f, 5.9f, 0), 0);
        Torch("Torch right", new(10.2f, 5.3f, 0), 2.1f);
        Torch("Torch low", new(1.25f, 3.3f, 0), 4.4f);

        // The lantern hangs from its pivot, so turning the pivot swings the sprite and the light together.
        var pivot = _level.Add(new Node("Lantern pivot") { Transform = { Position = new(7.4f, 6.5f, 0) } });
        Sprite(pivot, "Chain", new(0, -0.6f, 0), "chain", new() { Lit = true, PixelsPerUnit = 20 });
        Sprite(pivot, "Lantern", new(0, -1.35f, 0), "lantern", new() { PixelsPerUnit = 32, Emission = new(1.5f, 1.2f, 0.7f), OrderInLayer = 3 });
        pivot.Add(new Node("Lantern light")
        {
            Transform = { Position = new(0, -1.35f, 0) },
            Components = new() { Light2D = new() { Color = new(1, 0.86f, 0.55f), Intensity = 1.5f, Radius = 6, InnerRadius = 0.3f, ShadowSoftness = 0.18f, Height = 0.8f } },
        });
        App.AddBehaviour<SwingingLantern>(pivot);

        // The window's light is an image with the shadow of its bars, laid askew over the wall and the floor.
        Light("Window", new(12.9f, 4.4f, 0), new()
        {
            Type = Light2DType.Sprite, Color = new(0.55f, 0.72f, 1), Intensity = 0.8f, PixelsPerUnit = 14, CastShadows = false,
        }, "window").Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.35f);

        // Lava: a glowing sprite, light that fades out of its pool, and a haze over everything near it.
        Sprite(_level, "Lava", new(12.25f, 0.95f, 0), "lava", new() { Mode = SpriteDrawMode.Tiled, Size = new(2.5f, 0.9f), PixelsPerUnit = 24, Emission = new(1.6f), OrderInLayer = -1 });
        Vector2[] pool = [new(-1.2f, -0.4f), new(1.2f, -0.4f), new(1.2f, 0.4f), new(-1.2f, 0.4f)];
        Light("Lava light", new(12.25f, 0.95f, 0), new() { Type = Light2DType.Freeform, Points = pool, Radius = 2.6f, Color = new(1, 0.32f, 0.08f), Intensity = 1.2f, Falloff = 2.5f, CastShadows = false });
        Light("Lava haze", new(12.25f, 1.1f, 0), new() { Type = Light2DType.Freeform, Points = pool, Radius = 1.6f, Color = new(1, 0.25f, 0.05f), Intensity = 0.06f, Blend = Light2DBlend.Additive, CastShadows = false });

        // A lit sprite and a caster that takes its outline.
        Crate("Crate", new(5.2f, 1.86f, 0), 0);
        Crate("Crate on top", new(5.35f, 2.58f, 0), 0.12f);
        Crate("Crate on the beam", new(10.4f, 4.86f, 0), 0);
        _statue = Sprite(_level, "Statue", new(8.6f, 2.58f, 0), "statue", new() { Lit = true, PixelsPerUnit = 20 });
        _wheel = Sprite(_level, "Wheel", new(3.1f, 3.05f, 0), "wheel", new() { Lit = true, PixelsPerUnit = 26 });
        foreach (var node in new[] { _statue, _wheel }) node.Components = node.Components! with { ShadowCaster2D = new() };
        App.AddBehaviour<TurningWheel>(_wheel);
        // A hand-drawn outline: a blade of the ceiling that no sprite shows.
        _level.Add(new Node("Spike")
        {
            Transform = { Position = new(10.7f, 8.5f, 0) },
            Components = new() { ShadowCaster2D = new() { Shape = ShadowCaster2DShape.Polygon, Points = [new(-0.3f, 0), new(0, -1), new(0.3f, 0)], SelfShadow = true } },
        });

        var (camera, rendering) = (Scene.MainCamera, Scene.Rendering);
        _view = (camera.Position, camera.OrthographicSize, rendering.SpriteLighting, rendering.BloomStrength);
        camera.Position = Place + new Vector3(8, 4.5f, 10);
        (rendering.SpriteLighting, rendering.BloomStrength) = (SpriteLighting.Lights2DOnly, 0.05f);
        Log.Info($"Night level: Behaviour built {Lights().Count()} lights with shadows.");
    }

    private void Close()
    {
        if (_crowd is not null) ToggleCrowd();
        _level!.Parent?.Remove(_level);
        _level = null;
        var (camera, rendering) = (Scene.MainCamera, Scene.Rendering);
        (camera.Position, camera.OrthographicSize, rendering.SpriteLighting, rendering.BloomStrength) = _view;
        Log.Info("Night level: Behaviour removed the level.");
    }

    private Node Light(string name, Vector3 position, Light2DSettings settings, string? cookie = null)
    {
        var node = _level!.Add(new Node(name) { Transform = { Position = position }, Components = new() { Light2D = settings } });
        if (cookie is not null) App.GetLight2D(node)!.Cookie = _textures[cookie];
        return node;
    }

    private Node Sprite(Node parent, string name, Vector3 position, string texture, SpriteSettings settings)
    {
        var node = parent.Add(new Node(name) { Transform = { Position = position }, Components = new() { Sprite = settings } });
        var sprite = App.GetSprite(node)!;
        sprite.Texture = _textures[texture];
        if (settings.Lit && _textures.TryGetValue(texture + " normal", out var normal)) sprite.NormalMap = normal;
        return node;
    }

    private void Crate(string name, Vector3 position, float turn)
    {
        var node = Sprite(_level!, name, position, "crate", new() { Lit = true, PixelsPerUnit = 22 });
        node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, turn);
        node.Components = node.Components! with { ShadowCaster2D = new() };
    }

    private void Torch(string name, Vector3 position, float phase)
    {
        Sprite(_level!, name + " holder", position + new Vector3(0, -0.35f, 0), "holder", new() { Lit = true, PixelsPerUnit = 32, OrderInLayer = 1 });
        var torch = Light(name, position, new() { Color = new(1, 0.6f, 0.25f), Intensity = 1.3f, Radius = 4.5f, InnerRadius = 0.2f, Height = 0.6f, ShadowSoftness = 0.18f });
        Sprite(torch, "Flame", default, "flame", new() { PixelsPerUnit = 28, Emission = new(2.2f, 1.4f, 0.8f), OrderInLayer = 2 });
        // A light sprite: it only adds to the picture.
        Sprite(torch, "Halo", default, "halo", new() { PixelsPerUnit = 40, Blend = SpriteBlend.Additive, Tint = new(1, 0.55f, 0.2f, 0.16f), OrderInLayer = 4 });
        App.AddBehaviour<FlickeringTorch>(torch, script => script.Phase = phase);
        _torches.Add(torch);
    }

    /// <summary>64 lights that move and 2,000 crates over a wall of four screens by four, all in view.</summary>
    private void ToggleCrowd()
    {
        var camera = Scene.MainCamera;
        if (_crowd is not null)
        {
            _crowd.Parent?.Remove(_crowd);
            _crowd = null;
            _level!.Visible = true;
            (camera.Position, camera.OrthographicSize) = (Place + new Vector3(8, 4.5f, 10), _view.Size);
            Log.Info("Night level: Behaviour removed the crowd.");
            return;
        }
        _level!.Visible = false;
        _crowd = Node.Add(new Node("Night crowd") { Transform = { Position = Place + new Vector3(8, 104.5f, 0) } });
        var random = new Random(11);
        Sprite(_crowd, "Wall", default, "wall", new() { Lit = true, Mode = SpriteDrawMode.Tiled, Size = new(64, 36), PixelsPerUnit = 16, OrderInLayer = -5 });
        Vector3 Anywhere() => new(random.NextSingle() * 63 - 31.5f, random.NextSingle() * 35 - 17.5f, 0);
        for (var index = 0; index < CrowdCasters; index++)
        {
            var crate = Sprite(_crowd, "Crate", Anywhere(), "crate", new() { Lit = true, PixelsPerUnit = 44 });
            crate.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, random.NextSingle() * MathF.Tau);
            crate.Components = crate.Components! with { ShadowCaster2D = new() };
        }
        for (var index = 0; index < CrowdLights; index++)
        {
            var light = _crowd.Add(new Node("Light")
            {
                Transform = { Position = Anywhere() },
                Components = new() { Light2D = new() { Color = SharedAssets.HueToRgb(index / (float)CrowdLights) * 0.6f + new Vector3(0.4f), Intensity = 1.2f, Radius = 7 } },
            });
            App.AddBehaviour<CirclingLight>(light);
        }
        (camera.Position, camera.OrthographicSize) = (_crowd.Transform.Position + new Vector3(0, 0, 10), 18);
        Log.Info($"Night level: Behaviour added {CrowdLights} lights and {CrowdCasters} casters.");
    }

    private void DrawTextures()
    {
        var sheet = new SpriteSheet(Cell * 3 + 6, Cell + 2, new[] { "stone", "wall", "beam" }.Select((name, index) => new SpriteRegion(name, index * (Cell + 2) + 1, 1, Cell, Cell)));
        Draw("tiles", sheet.Width, sheet.Height, (px, py) =>
        {
            var (x, y) = (Math.Clamp(px % (Cell + 2) - 1, 0, 15), Math.Clamp(py - 1, 0, 15));
            return (px / (Cell + 2)) switch { 0 => Grey(Joint(x, y, 16) ? 0.3f : 0.55f + Noise(x, y) * 0.1f), 1 => Brick(x, y), _ => Wood(x, y) };
        }).Sprites = sheet;
        Draw("tiles normal", sheet.Width, sheet.Height, (px, py) =>
        {
            var (x, y) = (Math.Clamp(px % (Cell + 2) - 1, 0, 15), Math.Clamp(py - 1, 0, 15));
            return (px / (Cell + 2)) switch { 0 => Bevel(x, y, 16, 16), 1 => BrickBevel(x, y), _ => Bevel(x % 8, y, 8, 16) };
        }, srgb: false);
        Draw("wall", 16, 16, Brick, repeat: true);
        Draw("wall normal", 16, 16, BrickBevel, repeat: true, srgb: false);
        Draw("crate", 16, 16, (x, y) => x is 0 or 15 || y is 0 or 15 ? [70, 42, 30, 255] : x is 1 or 2 or 13 or 14 || y is 1 or 2 or 13 or 14 || Math.Abs(x - y) < 2 ? [186, 122, 72, 255] : [140, 86, 54, 255]);
        Draw("crate normal", 16, 16, (x, y) => Bevel(x, y, 16, 16), srgb: false);
        Draw("chain", 6, 26, (x, y) => (y / 3 % 2 == 0 ? x is 2 or 3 : x is 1 or 4) ? [150, 150, 165, 255] : new byte[4]);
        Draw("lantern", 14, 18, (x, y) => y < 3 ? x is > 3 and < 10 ? [70, 60, 60, 255] : new byte[4] : y > 15 || x is 0 or 13 ? [70, 60, 60, 255] : [255, 226, 150, 255]);
        Draw("holder", 8, 18, (x, y) => y < 4 ? [90, 80, 84, 255] : x is > 1 and < 6 ? [112, 70, 46, 255] : new byte[4]);
        Draw("flame", 12, 18, (x, y) =>
        {
            var wide = y < 12 ? y / 12f * 5 : MathF.Sqrt(MathF.Max(0, 1 - (y - 12) * (y - 12) / 30f)) * 5;
            var off = MathF.Abs(x - 5.5f);
            return off > wide ? new byte[4] : off < wide * 0.45f && y > 7 ? [255, 244, 170, 255] : [255, 150, 40, 255];
        });
        Draw("halo", 64, 64, (x, y) =>
        {
            var glow = MathF.Max(0, 1 - new Vector2(x - 31.5f, y - 31.5f).Length() / 32);
            return [255, 255, 255, (byte)(glow * glow * 255)];
        }, point: false);
        Draw("lava", 24, 24, (x, y) => MathF.Sin(x * MathF.PI / 6 + y * 0.6f) + MathF.Sin(y * MathF.PI / 4 - x * MathF.PI / 12) > 0.7f ? [255, 214, 90, 255] : [230, 74, 20, 255], repeat: true);
        Draw("window", 48, 64, (x, y) => x % 24 is < 3 or > 21 || y % 21 is < 2 or > 19 ? [0, 0, 0, 255] : [255, 255, 255, 255], point: false);
        // A figure with a crown and with a gap between arm and body, which the light passes through.
        Draw("statue", 28, 44, (x, y) =>
        {
            var solid = new Vector2(x - 13.5f, y - 11).Length() < 6 || y is >= 2 and < 7 && x is >= 8 and < 20 && (y > 4 || x % 4 < 2)
                || y is >= 17 and < 36 && x is >= 9 and < 19 || y is >= 17 and < 21 && x is >= 3 and < 25 || x is >= 3 and < 6 or >= 22 and < 25 && y is >= 17 and < 32
                || y >= 36 && x >= 14 - (y - 26) / 1.5f && x < 14 + (y - 26) / 1.5f;
            return solid ? Grey(0.62f + Noise(x, y) * 0.12f) : new byte[4];
        });
        Draw("wheel", 40, 40, (x, y) =>
        {
            var arm = new Vector2(x - 19.5f, y - 19.5f);
            var (length, angle) = (arm.Length(), MathF.Atan2(arm.Y, arm.X));
            return length < 4 || length > 13 && length < 17 + 2.5f * MathF.Sign(MathF.Sin(angle * 8)) || length < 14 && MathF.Abs(MathF.Sin(angle * 2)) * length < 1.6f ? Grey(0.5f + Noise(x, y) * 0.1f) : new byte[4];
        });

        _tileset = new()
        {
            Tiles =
            [
                new() { Id = Stone, Name = "Stone", Region = "stone", Collision = TileCollision.Full },
                new() { Id = Wall, Name = "Wall", Region = "wall" },
                new() { Id = Beam, Name = "Beam", Region = "beam", Collision = TileCollision.Polygon, Polygon = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)] },
            ],
        };

        static byte[] Grey(float value) => [(byte)(value * 235), (byte)(value * 240), (byte)(value * 255), 255];
        static float Noise(int x, int y) => (x * 7 + y * 13 + x * y) % 11 / 11f;
        static bool Joint(int x, int y, int size) => x % size == 0 || y % size == 0;
        static byte[] Brick(int x, int y) => Joint(x + y / 8 * 8, y, 16) || y % 8 == 0 ? Grey(0.34f) : [(byte)(168 + Noise(x, y) * 20), (byte)(150 + Noise(x, y) * 18), 156, 255];
        static byte[] Wood(int x, int y) => y is 0 or 15 || x % 8 == 0 ? [84, 52, 36, 255] : (x * 3 + y * 5) % 17 < 3 ? [150, 96, 60, 255] : [172, 112, 70, 255];
        static byte[] BrickBevel(int x, int y) => Bevel((x + y / 8 * 8) % 16, y % 8, 16, 8);
        // The edges lean outwards. Green points up the image.
        static byte[] Bevel(int x, int y, int width, int height)
        {
            var normal = Vector3.Normalize(new(x < 2 ? -0.9f : x >= width - 2 ? 0.9f : 0, y < 2 ? 0.9f : y >= height - 2 ? -0.9f : 0, 1));
            return [Byte(normal.X), Byte(normal.Y), Byte(normal.Z), 255];
        }
        static byte Byte(float value) => (byte)MathF.Round((value * 0.5f + 0.5f) * 255);
    }

    private Texture Draw(string name, int width, int height, Func<int, int, byte[]> texel, bool repeat = false, bool srgb = true, bool point = true)
    {
        var pixels = new byte[width * height * 4];
        for (var index = 0; index < width * height; index++) texel(index % width, index / width).CopyTo(pixels, index * 4);
        return _textures[name] = new Texture(App.Graphics, width, height, pixels, srgb,
            sampling: new(point ? TextureFilter.Point : TextureFilter.Linear, repeat ? TextureWrap.Repeat : TextureWrap.Clamp, Mipmaps: false));
    }
}

/// <summary>Makes the 2D light of its node flicker like fire.</summary>
internal sealed class FlickeringTorch : Behaviour
{
    private float _intensity;

    public float Phase { get; set; }

    public override void Start() => _intensity = App.GetLight2D(Node)!.Settings.Intensity;

    public override void Update(Time time)
    {
        var at = (float)time.Total * 9 + Phase;
        var flicker = 1 + 0.08f * MathF.Sin(at) + 0.06f * MathF.Sin(at * 2.7f) + 0.04f * MathF.Sin(at * 6.1f);
        var light = App.GetLight2D(Node)!;
        light.Settings = light.Settings with { Intensity = _intensity * flicker };
    }
}

/// <summary>Swings its node, and the light under it, from side to side.</summary>
internal sealed class SwingingLantern : Behaviour
{
    public override void Update(Time time) => Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.6f * MathF.Sin((float)time.Total * 1.6f));
}

/// <summary>Turns its node, whose shadow turns with it.</summary>
internal sealed class TurningWheel : Behaviour
{
    public override void Update(Time time) => Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)time.Total * 0.5f);
}

/// <summary>Moves its node on a small circle around where it starts.</summary>
internal sealed class CirclingLight : Behaviour
{
    private Vector3 _middle;

    public override void Start() => _middle = Node.Transform.Position;

    public override void Update(Time time)
    {
        var angle = (float)time.Total + _middle.X;
        Node.Transform.Position = _middle + new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0) * 1.5f;
    }
}
