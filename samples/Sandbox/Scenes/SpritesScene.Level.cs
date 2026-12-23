using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// A side-scrolling level built, shown and removed by script: a knight with a Sprite animator walks under a Camera 2D that
/// follows it, stays inside the level and draws pixel art, in front of three parallax layers. W opens and closes the level,
/// U switches between drawing at art resolution and at screen resolution, C lets the camera leave the level, H has the
/// knight strike, and Q shakes the camera.
/// </summary>
internal sealed class SpriteLevel : KeyScript
{
    private const int Cell = 16;
    private const float Left = 100, Right = 140, Bottom = -5, Top = 9, Ground = -2;

    /// <summary>Drawn the first time the level opens and shared by every time after.</summary>
    private readonly Dictionary<string, Texture> _textures = [];
    private Node? _level, _clearing;
    private Node _camera = null!, _knight = null!;

    public override void Update(Time time)
    {
        if (Pressed(Key.W))
        {
            if (_level is null) Open();
            else Close();
        }
        if (_level is null) return;

        var camera = App.GetCamera2D(_camera)!;
        if (Pressed(Key.U))
        {
            camera.Settings = camera.Settings with { Upscale = !camera.Settings.Upscale };
            Log.Info($"Sprite level: Behaviour draws at {(camera.Settings.Upscale ? "art" : "screen")} resolution, {camera.PixelScale} screen pixels to one of the art.");
        }
        if (Pressed(Key.C))
        {
            camera.Settings = camera.Settings with { Confine = !camera.Settings.Confine };
            Log.Info($"Sprite level: Behaviour set Confine to {camera.Settings.Confine}.");
        }
        if (Pressed(Key.H)) App.GetBehaviour<WalkingKnight>(_knight)!.Strike();
        if (Pressed(Key.Q)) camera.Shake(0.5f, 0.6f);
    }

    public override void Stop()
    {
        foreach (var texture in _textures.Values) texture.Dispose();
    }

    private void Close()
    {
        _level!.Parent?.Remove(_level);
        _level = null;
        Look(_clearing, true);
        Log.Info("Sprite level: Behaviour removed the level and its camera.");
    }

    private void Open()
    {
        _level = Node.Add(new Node("Level"));

        // Parallax is the share of the camera's movement that a sprite takes part in: 0 stays on the screen, 1 is the level.
        Layer("Sky", 0, 0, 0, 64, 208, (x, y) => (y + (x + y) % 2 * 6) switch { < 90 => 'c', < 130 => 'C', _ => 'W' });
        Layer("Mountains", 1, 0.25f, 0.5f, 128, 96, (x, y) =>
            y > 58 - 40 * MathF.Abs(MathF.Sin(x * MathF.PI / 64)) - 6 * MathF.Abs(MathF.Sin(x * MathF.PI / 16)) ? y < 26 ? 'w' : 'b' : ' ');
        Layer("Trees", 2, 0.6f, -0.6f, 64, 64, (x, y) => new Vector2(x % 32 - 16, (y - 28) * 0.8f).Length() < 13 ? x % 32 + y < 42 ? 'g' : 'G'
            : y > 38 && x % 32 is > 13 and < 19 ? 'n' : y > 56 ? 'G' : ' ');

        static char Earth(int x, int y) => (x * 5 + y * 3) % 16 == 0 && (x + y) % 3 == 0 ? 'k' : 'n';
        var turf = Draw("Turf", Cell, Cell, (x, y) => y < 3 + x * 7 % 3 ? 'g' : y < 5 ? 'G' : Earth(x, y), repeat: true);
        Add("Turf", new((Left + Right) / 2, Ground - 0.5f, 0), turf, new() { Mode = SpriteDrawMode.Tiled, Size = new(Right - Left, 1) });
        Add("Earth", new((Left + Right) / 2, Ground - 2, 0), Draw("Earth", Cell, Cell, Earth, repeat: true), new() { Mode = SpriteDrawMode.Tiled, Size = new(Right - Left, 2) });

        // Its edges turn through every angle: drawn at art resolution they keep the art's pixels.
        var saw = Draw("Saw", 32, 32, (x, y) =>
        {
            var arm = new Vector2(x - 15.5f, y - 15.5f);
            var teeth = 12 + 3 * MathF.Abs(MathF.Sin(MathF.Atan2(arm.Y, arm.X) * 4));
            return arm.Length() > teeth ? ' ' : arm.Length() < 4 ? 'k' : arm.Length() > teeth - 2 ? 'w' : MathF.Abs(arm.X) < 2 ? 'm' : 'b';
        });
        App.AddBehaviour<SpinningSaw>(Add("Saw", new(Left + 11, Ground + 3.4f, 0), saw, new()));

        _knight = Add("Knight", new(Left + 5, Ground, 0), Knight(), new() { Region = "knight/0", OrderInLayer = 1 });
        _knight.Components = _knight.Components! with
        {
            SpriteAnimator = new()
            {
                Clips =
                [
                    new() { Name = "Idle", Frames = [new() { Region = "knight/0", Duration = 0.6f }, new() { Region = "knight/1", Duration = 0.3f }] },
                    new()
                    {
                        Name = "Walk",
                        Frames =
                        [
                            new() { Region = "knight/2", Duration = 0.12f, Event = "step" }, new() { Region = "knight/0", Duration = 0.08f },
                            new() { Region = "knight/3", Duration = 0.12f, Event = "step" }, new() { Region = "knight/0", Duration = 0.08f },
                        ],
                    },
                    new()
                    {
                        Name = "Strike", Loop = SpriteLoop.Once,
                        Frames = [new() { Region = "knight/4", Duration = 0.15f }, new() { Region = "knight/5", Duration = 0.25f, Event = "hit" }],
                    },
                ],
            },
        };
        var walk = App.AddBehaviour<WalkingKnight>(_knight);
        (walk.From, walk.To) = (Left + 1, Right - 1);

        // The scene shows its main camera: the clearing's until now.
        _clearing = Scene.MainCameraNode;
        Look(_clearing, false);
        _camera = _level.Add(new Node("Level camera")
        {
            Components = new()
            {
                Camera = new() { Main = true, Projection = ProjectionMode.Orthographic },
                Camera2D = new()
                {
                    PixelPerfect = true, ReferenceWidth = 320, ReferenceHeight = 180, PixelsPerUnit = Cell, Upscale = true,
                    TargetNode = _knight.Id.ToString(), Offset = new(0, 1.5f), DeadZone = new(1.5f, 2), LookAhead = new(0.4f, 0),
                    Confine = true, BoundsMin = new(Left, Bottom), BoundsMax = new(Right, Top),
                },
            },
        });
        _camera.Transform.Position = new(Left, 0, 10);
        walk.Camera = App.GetCamera2D(_camera)!;
        Log.Info("Sprite level: Behaviour opened the level with a knight, a camera that follows it and three parallax layers.");
    }

    private static void Look(Node? node, bool main)
    {
        if (node?.Components is { Camera: { } camera } components) node.Components = components with { Camera = camera with { Main = main } };
    }

    /// <summary>A band of repeated art behind the level. A layer that stands at a point times its factor covers that point when the camera is there.</summary>
    private void Layer(string name, short order, float factor, float y, int width, int height, Func<int, int, char> art) =>
        Add(name, new((Left + Right) / 2 * factor, y * factor, -5), Draw(name, width, height, art, repeat: true), new()
        {
            SortingLayer = "Ground", OrderInLayer = order, Mode = SpriteDrawMode.Tiled, Size = new(Right - Left + 40, (float)height / Cell), Parallax = new(factor),
        });

    private Node Add(string name, Vector3 position, Texture texture, SpriteSettings settings)
    {
        var node = _level!.Add(new Node(name) { Components = new() { Sprite = settings with { PixelsPerUnit = Cell } } });
        node.Transform.Position = position;
        App.GetSprite(node)!.Texture = texture;
        return node;
    }

    /// <summary>Six poses in cells of 24 by 16: two standing, two of a stride and two of a sword stroke.</summary>
    private Texture Knight()
    {
        const int width = 24;
        string[] body =
        [
            "................", ".....kkkkkk.....", "....kbbbbwbk....", "....kbbbbbbk....", "....kkkkkkkk....", "....kbkykykk....",
            "....kbbbbbbk....", ".....kkkkkk.....", "....koooooyk....", "....kooooooyk...", "....kooooook....", "....kmmmmmmk....",
        ];
        string[] stand = ["....kmmkkmmk....", "....kmk..kmk....", "....kmk..kmk....", "....kkkk.kkkk..."];
        string[] stride = ["...kmmkkkmmk....", "..kmmk...kmmk...", ".kmmk.....kmmk..", ".kkk......kkkk.."];
        string[] pass = ["....kmmmmmmk....", ".....kmmmmk.....", ".....kmkkmk.....", ".....kkkkkkk...."];
        string[][] legs = [stand, stand, stride, pass, stand, stride];
        var texture = Draw("Knight", width * legs.Length, Cell, (x, y) =>
        {
            var pose = x / width;
            x = x % width - 4;
            var blade = pose switch
            {
                4 => x == 10 && y < 8 ? y == 7 ? 'y' : 'w' : ' ',
                5 => y == 9 && x > 11 ? x == 12 ? 'y' : 'w' : ' ',
                _ => x == 13 && y is > 2 and < 11 ? y == 10 ? 'y' : 'w' : ' ',
            };
            if (blade != ' ') return blade;
            if (x is < 0 or >= Cell) return ' ';
            // The second standing pose breathes in: the body sinks by one pixel.
            return y >= body.Length ? legs[pose][y - body.Length][x] : body[pose == 1 ? Math.Max(0, y - 1) : y][x];
        });
        texture.Sprites = new SpriteSheet(texture.Width, texture.Height, [.. Enumerable.Range(0, legs.Length)
            .Select(pose => new SpriteRegion($"knight/{pose}", pose * width, 0, width, Cell) { Pivot = new(0.5f, 0) })]);
        return texture;
    }

    private Texture Draw(string name, int width, int height, Func<int, int, char> art, bool repeat = false)
    {
        if (_textures.TryGetValue(name, out var drawn)) return drawn;
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = Texel(art(i % width, i / width));
        var texture = new Texture(App.Graphics, width, height, pixels, sampling: new(TextureFilter.Point, repeat ? TextureWrap.Repeat : TextureWrap.Clamp, Mipmaps: false));
        _textures.Add(name, texture);
        return texture;

        static (byte, byte, byte, byte) Texel(char letter) => letter switch
        {
            'c' => (99, 155, 255, 255), 'C' => (139, 190, 255, 255), 'W' => (190, 220, 255, 255), _ => SpriteStation.Color(letter),
        };
    }
}

/// <summary>
/// Walks from one end of the level to the other and rests at each. It plays the clips by name every frame, turns the
/// sprite, and hears the events of the frames: the steps of the walk and the hit of the stroke.
/// </summary>
internal sealed class WalkingKnight : Behaviour
{
    private const float Speed = 5;
    private float _rest = 0.3f;
    private float _direction = 1;
    private int _steps;

    public float From { get; set; }
    public float To { get; set; }
    public Camera2D? Camera { get; set; }

    public void Strike() => App.GetSpriteAnimator(Node)!.Play("Strike", restart: true);

    public override void Update(Time time)
    {
        var animator = App.GetSpriteAnimator(Node)!;
        if (animator is { Clip: "Strike", Finished: false }) return;
        if ((_rest -= time.Delta) > 0)
        {
            animator.Play("Idle");
            return;
        }
        animator.Play("Walk");
        animator.FlipX = _direction < 0;
        Node.Transform.Position += new Vector3(_direction * Speed * time.Delta, 0, 0);
        if ((Node.Transform.Position.X - (_direction > 0 ? To : From)) * _direction < 0) return;
        (_direction, _rest) = (-_direction, 1);
    }

    public override void OnAnimationEvent(AnimationEvent marker)
    {
        if (marker.Name == "step" && ++_steps == 4) Log.Info("Sprite level: the walk raised its fourth step.");
        if (marker.Name != "hit") return;
        Camera?.Shake(0.25f, 0.3f);
        Log.Info("Sprite level: the stroke hit and shook the camera.");
    }
}

/// <summary>Turns its node by a third of a turn every second.</summary>
internal sealed class SpinningSaw : Behaviour
{
    public override void Update(Time time) => Node.Transform.Rotation *= Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -time.Delta * MathF.Tau / 3);
}
