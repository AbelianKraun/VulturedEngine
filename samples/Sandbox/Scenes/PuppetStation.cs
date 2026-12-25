using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// Sprites with bones: a character made in code from drawings, meshes and weights. It breathes, blinks and waves with a clip,
/// its other arm follows a firefly by two-bone IK, its feet stay where they are, a chain of bones carries the scarf, and a
/// flipbook turns the pinwheel in its hand. The wall behind shows its bending shadow. 1 shows it or goes back, 2 changes the
/// hat, 3 the face, 4 cheers, 5 lets go of the firefly, and 6 brings 200 more.
/// </summary>
internal sealed class PuppetStation : KeyScript
{
    private const int Crowd = 200;
    private static readonly Vector3 Place = new(-320, 0, 0);
    private static readonly string?[] Hats = ["cap", "crown", null];
    private static readonly string?[] Faces = [null, "happy", "surprised"];

    private readonly List<Texture> _textures = [];
    private SpriteRigAsset? _rig;
    private Texture _atlas = null!, _normals = null!, _wall = null!;
    private Node? _stage, _crowd;
    private Node _puppet = null!, _firefly = null!, _breeze = null!;
    private int _hat, _face;
    private float _time;
    private (Vector3 Position, float Size, SpriteLighting Lighting) _view;

    public override void Update(Time time)
    {
        if (Pressed(Key.Number1))
        {
            if (_stage is null) Open();
            else Close();
        }
        if (_stage is null) return;
        _time += time.Delta;
        _firefly.Transform.Position = new(-1.25f + 0.35f * MathF.Sin(_time * 1.3f), 2.3f + 0.55f * MathF.Sin(_time * 2.1f), 0);
        _breeze.Transform.Position = new(-1.1f, 2 + 0.22f * MathF.Sin(_time * 3), 0);

        var rig = App.GetSpriteRig(_puppet)!;
        if (Pressed(Key.Number2))
        {
            rig.SetSprite("Hat", Hats[_hat = (_hat + 1) % Hats.Length]);
            Log.Info($"Puppet: Behaviour gave it {(Hats[_hat] is { } hat ? $"the {hat}" : "no hat")}.");
        }
        if (Pressed(Key.Number3))
        {
            // Without a face of its own the clip shows one, and blinks.
            if (Faces[_face = (_face + 1) % Faces.Length] is { } face) rig.SetSprite("Face", face);
            else rig.ResetPart("Face");
            Log.Info($"Puppet: Behaviour made it look {Faces[_face] ?? "as the clip has it"}.");
        }
        var animator = App.GetAnimator(_puppet)!;
        if (Pressed(Key.Number4))
        {
            animator.Play(animator.ClipIndex == 0 ? "Cheer" : "Wave", 0.25f);
            Log.Info($"Puppet: Behaviour plays {animator.Model.Clips[animator.ClipIndex].Name}.");
        }
        if (Pressed(Key.Number5))
        {
            var reach = animator.FindConstraint<TwoBoneIk>("Reach")!;
            reach.Weight = 1 - reach.Weight;
            Log.Info($"Puppet: Behaviour set the weight of the reaching arm to {reach.Weight}.");
        }
        if (Pressed(Key.Number6)) ToggleCrowd();
    }

    public override void Stop()
    {
        foreach (var texture in _textures) texture.Dispose();
    }

    private void Open()
    {
        if (_rig is null)
        {
            (_atlas, _normals) = (Upload(PuppetArt.Draw(normals: false)), Upload(PuppetArt.Draw(normals: true), srgb: false));
            _atlas.Sprites = _normals.Sprites = PuppetArt.Sheet;
            _wall = Upload(PuppetArt.Wall(), TextureWrap.Repeat);
            _rig = PuppetArt.Rig(_atlas);
            Log.Info($"Puppet: Behaviour made {_rig.Bones.Length} bones and {_rig.Parts.Sum(part => part.Sprites.Sum(sprite => sprite.Mesh?.Vertices.Length ?? 0))} vertices.");
        }
        _stage = Node.Add(new Node("Puppet stage") { Transform = { Position = Place } });
        var wall = _stage.Add(new Node("Wall") { Transform = { Position = new(0, 1.8f, 0) } });
        wall.Components = new() { Sprite = new() { Lit = true, Mode = SpriteDrawMode.Tiled, Size = new(14, 8), PixelsPerUnit = 48, SortingLayer = "Ground" } };
        App.GetSprite(wall)!.Texture = _wall;
        Light("Dusk", default, new() { Type = Light2DType.Global, Color = new(0.6f, 0.68f, 1), Intensity = 0.42f });
        Light("Lamp", new(2.6f, 3.9f, 0), new() { Color = new(1, 0.86f, 0.66f), Intensity = 1, Radius = 8, InnerRadius = 1, ShadowSoftness = 0.12f, Height = 1.5f });
        _firefly = Light("Firefly", new(-1.25f, 2.3f, 0), new() { Color = new(0.8f, 1, 0.45f), Intensity = 0.8f, Radius = 2.6f, ShadowSoftness = 0.05f, Height = 0.5f });
        Flipbook(_firefly, "Wings", default, "firefly/", 2, 12, new() { PixelsPerUnit = PuppetArt.Scale, OrderInLayer = 5, Emission = new(0.6f) });
        _breeze = _stage.Add(new Node("Breeze"));

        _puppet = Puppet(_stage, "Puppet", default, lit: true);
        _puppet.Components = _puppet.Components! with { ShadowCaster2D = new() { Tolerance = 1.5f } };
        var animator = App.GetAnimator(_puppet)!;
        animator.AddConstraint(new TwoBoneIk("Reach", "HandL") { Target = _firefly, Bend = -Vector3.UnitY });
        animator.AddConstraint(new ChainIk("Scarf", "Scarf5", 4) { Target = _breeze, Bend = Vector3.UnitY });
        foreach (var (side, x) in new[] { ("L", -1), ("R", 1) })
        {
            // The body sinks as it breathes out, and the knees give way.
            var stand = _puppet.Add(new Node($"Stand {side}") { Transform = { Position = new(x * 0.2f, 0.2f, 0) } });
            animator.AddConstraint(new TwoBoneIk($"Stand {side}", $"Foot{side}") { Target = stand, Bend = new(x, 0, 0), MatchRotation = 1 });
        }
        // A bone is a node: what hangs from the hand goes where it goes.
        Flipbook(App.GetSpriteRig(_puppet)!.FindBone("HandR")!, "Pinwheel", new(0.2f, 0.12f, 0), "pinwheel/", 4, 14, new() { PixelsPerUnit = PuppetArt.Scale, OrderInLayer = 1 });
        animator.EventRaised += marker => Log.Info($"Puppet: the clip raised '{marker.Name}'.");
        (_hat, _face) = (0, 0);

        var (camera, rendering) = (Scene.MainCamera, Scene.Rendering);
        _view = (camera.Position, camera.OrthographicSize, rendering.SpriteLighting);
        (camera.Position, camera.OrthographicSize, rendering.SpriteLighting) = (Place + new Vector3(0, 1.75f, 10), 2.3f, SpriteLighting.Lights2DOnly);
        _time = 0;
    }

    private void Close()
    {
        if (_crowd is not null) ToggleCrowd();
        App.Destroy(_stage!);
        _stage = null;
        var (camera, rendering) = (Scene.MainCamera, Scene.Rendering);
        (camera.Position, camera.OrthographicSize, rendering.SpriteLighting) = _view;
        Log.Info("Puppet: Behaviour removed the puppet.");
    }

    private Node Puppet(Node parent, string name, Vector3 position, bool lit)
    {
        var node = Scene.NewSpriteRig(name, new() { Lit = lit }, _rig, _atlas);
        App.GetSpriteRig(node)!.NormalMap = _normals;
        node.Transform.Position = position;
        return App.Spawn(node, parent);
    }

    /// <summary>A crowd that shares the rig and the atlas, so that it is one draw.</summary>
    private void ToggleCrowd()
    {
        var camera = Scene.MainCamera;
        if (_crowd is not null)
        {
            App.Destroy(_crowd);
            _crowd = null;
            (camera.Position, camera.OrthographicSize) = (Place + new Vector3(0, 1.75f, 10), 2.3f);
            return;
        }
        _crowd = _stage!.Add(new Node("Puppet crowd") { Transform = { Position = new(0, -14, 0) } });
        for (var index = 0; index < Crowd; index++)
        {
            var node = Puppet(_crowd, $"Puppet {index}", new(index % 20 * 1.6f - 15.2f, 9 - index / 20 * 1.6f, 0), lit: false);
            node.Transform.Scale = new(index % 2 == 0 ? 0.5f : -0.5f, 0.5f, 0.5f);
            App.GetAnimator(node)!.Seek(index * 0.37f % 2);
            App.GetSpriteRig(node)!.SetTint("Torso", new(SharedAssets.HueToRgb(index / (float)Crowd), 1));
        }
        (camera.Position, camera.OrthographicSize) = (Place + new Vector3(0, -11, 10), 9);
        Log.Info($"Puppet: Behaviour added {Crowd} more.");
    }

    private Node Light(string name, Vector3 position, Light2DSettings settings) =>
        _stage!.Add(new Node(name) { Transform = { Position = position }, Components = new() { Light2D = settings } });

    private void Flipbook(Node parent, string name, Vector3 position, string prefix, int frames, float speed, SpriteSettings settings)
    {
        var node = parent.Add(new Node(name) { Transform = { Position = position } });
        node.Components = new() { Sprite = settings with { Region = prefix + "0" }, SpriteAnimator = new() { Clips = [SpriteClip.FromStrip("Turn", prefix, 0, frames, framesPerSecond: speed)], Clip = "Turn" } };
        App.GetSprite(node)!.Texture = _atlas;
    }

    private Texture Upload((int Width, int Height, byte[] Pixels) image, TextureWrap wrap = TextureWrap.Clamp, bool srgb = true)
    {
        var texture = new Texture(App.Graphics, image.Width, image.Height, image.Pixels, srgb, sampling: new(TextureFilter.Linear, wrap, Mipmaps: false));
        _textures.Add(texture);
        return texture;
    }
}

/// <summary>The drawings of the puppet, as shapes with soft edges and a dark line around, and its rig.</summary>
internal static class PuppetArt
{
    /// <summary>Pixels per world unit.</summary>
    public const int Scale = 96;
    private const float Line = 2.5f;

    private static readonly Vector3 Ink = Rgb(0x2B2440), Skin = Rgb(0xF2B98A), Shirt = Rgb(0x3E8FC9), Trousers = Rgb(0x4A4E7D), Leather = Rgb(0x8A5238),
        Wool = Rgb(0xD9503F), Gold = Rgb(0xF4C542), Hair = Rgb(0x6B3B2A), White = Vector3.One;

    /// <summary>One shape over those before it: its distance from the edge in pixels, negative inside.</summary>
    private readonly record struct Shape(Func<Vector2, float> Distance, Vector3 Color, bool Outlined = true);

    // Pixels from the lower left corner of the drawing.
    private static readonly (string Name, int Width, int Height, Shape[] Shapes)[] Art =
    [
        ("torso", 88, 112,
        [
            new(p => Smooth(Box(p, new(44, 38), new(20, 26), 14), Box(p, new(44, 82), new(24, 18), 14), 10), Shirt),
            new(p => MathF.Max(MathF.Abs(p.Y - 58) - 5, Smooth(Box(p, new(44, 38), new(20, 26), 14), Box(p, new(44, 82), new(24, 18), 14), 10) + 1), White * 0.92f, false),
            new(p => Box(p, new(44, 103), new(14, 2), 5), Wool),
        ]),
        ("head", 96, 100,
        [
            new(p => Circle(p, new(14, 46), 9), Skin), new(p => Circle(p, new(82, 46), 9), Skin), new(p => Oval(p, new(48, 47), new(36, 38)), Skin),
            new(p => MathF.Max(Oval(p, new(48, 50), new(39, 40)), 61 - p.Y + 6 * MathF.Sin(p.X * 0.22f)), Hair),
        ]),
        ("face/open", 56, 40,
        [
            new(p => Oval(p, new(14, 28), new(5, 7)), Ink, false), new(p => Oval(p, new(42, 28), new(5, 7)), Ink, false),
            new(p => Circle(p, new(16, 31), 1.8f), White, false), new(p => Circle(p, new(44, 31), 1.8f), White, false),
            new(p => MathF.Max(MathF.Abs(Circle(p, new(28, 16), 9)) - 1.4f, p.Y - 12), Ink, false),
        ]),
        ("face/blink", 56, 40,
        [
            new(p => Segment(p, new(9, 27), new(19, 27)) - 1.6f, Ink, false), new(p => Segment(p, new(37, 27), new(47, 27)) - 1.6f, Ink, false),
            new(p => MathF.Max(MathF.Abs(Circle(p, new(28, 16), 9)) - 1.4f, p.Y - 12), Ink, false),
        ]),
        ("face/happy", 56, 40,
        [
            new(p => MathF.Max(MathF.Abs(Circle(p, new(14, 24), 6)) - 1.7f, 25 - p.Y), Ink, false), new(p => MathF.Max(MathF.Abs(Circle(p, new(42, 24), 6)) - 1.7f, 25 - p.Y), Ink, false),
            new(p => MathF.Max(Circle(p, new(28, 17), 11), p.Y - 16), Rgb(0x8E2B3A)),
        ]),
        ("face/surprised", 56, 40,
        [
            new(p => Circle(p, new(14, 28), 7), White), new(p => Circle(p, new(42, 28), 7), White), new(p => Circle(p, new(14, 28), 2.5f), Ink, false),
            new(p => Circle(p, new(42, 28), 2.5f), Ink, false), new(p => Oval(p, new(28, 8), new(4, 5)), Rgb(0x8E2B3A)),
        ]),
        ("arm", 100, 32,
        [
            new(p => Segment(p, new(16, 16), new(86, 16)) - 8, Skin), new(p => MathF.Max(Segment(p, new(16, 16), new(60, 16)) - 11, p.X - 54), Shirt),
        ]),
        ("hand", 32, 32, [new(p => Segment(p, new(14, 14), new(17, 24)) - 4, Skin), new(p => Circle(p, new(16, 14), 10), Skin)]),
        ("leg", 104, 36, [new(p => Segment(p, new(18, 18), new(90, 18)) - 12, Trousers)]),
        ("boot", 52, 36, [new(p => Smooth(Box(p, new(18, 20), new(10, 12), 5), Box(p, new(26, 9), new(20, 5), 4), 4), Leather)]),
        ("scarf", 116, 28,
        [
            new(p => Segment(p, new(12, 14), new(104, 14)) - 9, Wool),
            new(p => MathF.Max(Segment(p, new(12, 14), new(104, 14)) - 8, MathF.Abs((p.X + 6) % 22 - 11) - 3), Gold, false),
        ]),
        ("cap", 96, 48, [new(p => MathF.Max(Oval(p, new(46, 10), new(36, 32)), 8 - p.Y), Wool), new(p => Box(p, new(56, 9), new(34, 3), 3), Wool * 0.8f), new(p => Circle(p, new(46, 41), 4), Gold)]),
        ("crown", 80, 44,
        [
            new(p => MathF.Max(Box(p, new(40, 20), new(32, 16), 1), p.Y - 16 - MathF.Abs((p.X - 8) % 21.4f - 10.7f) * 1.8f), Gold),
            new(p => Circle(p, new(40, 11), 4), Wool, false), new(p => Circle(p, new(20, 11), 3), Shirt, false), new(p => Circle(p, new(60, 11), 3), Shirt, false),
        ]),
        .. Enumerable.Range(0, 4).Select(frame => ($"pinwheel/{frame}", 60, 60, new Shape[]
        {
            new(p => Blades(p, frame, 0), Gold), new(p => Blades(p, frame, 1), Shirt), new(p => Circle(p, new(30), 4), White),
        })),
        .. Enumerable.Range(0, 2).Select(frame => ($"firefly/{frame}", 32, 32, new Shape[]
        {
            new(p => Oval(p, new(10, 20 - frame * 6), new(7, 3.5f + frame)), White * 0.85f), new(p => Oval(p, new(22, 20 - frame * 6), new(7, 3.5f + frame)), White * 0.85f),
            new(p => Oval(p, new(16, 14), new(4.5f, 7)), Rgb(0xE8FF6A)),
        })),
    ];

    public static SpriteSheet Sheet { get; } = Pack();

    /// <summary>The rig: bones, parts, meshes from the outlines, automatic weights, and two clips.</summary>
    public static SpriteRigAsset Rig(Texture atlas)
    {
        var rig = new SpriteRigAsset
        {
            PixelsPerUnit = Scale,
            Bones =
            [
                Bone("Hips", null, 0, 0.95f, 90, 0.4f), Bone("Chest", "Hips", 0.4f, 0, 0, 0.55f), Bone("Head", "Chest", 0.62f, 0, 0, 0.6f),
                Bone("UpperArmL", "Chest", 0.46f, 0.24f, 150, 0.36f), Bone("LowerArmL", "UpperArmL", 0.36f, 0, -12, 0.36f), Bone("HandL", "LowerArmL", 0.38f, 0, 0, 0.15f),
                Bone("UpperArmR", "Chest", 0.46f, -0.24f, 210, 0.36f), Bone("LowerArmR", "UpperArmR", 0.36f, 0, 12, 0.36f), Bone("HandR", "LowerArmR", 0.38f, 0, 0, 0.15f),
                Bone("ThighL", "Hips", 0, 0.17f, 177, 0.38f), Bone("ShinL", "ThighL", 0.38f, 0, 3, 0.37f), Bone("FootL", "ShinL", 0.37f, 0, 0, 0.1f),
                Bone("ThighR", "Hips", 0, -0.17f, 183, 0.38f), Bone("ShinR", "ThighR", 0.38f, 0, -3, 0.37f), Bone("FootR", "ShinR", 0.37f, 0, 0, 0.1f),
                Bone("Scarf1", "Chest", 0.54f, 0.1f, 100, 0.23f), .. Enumerable.Range(2, 4).Select(index => Bone($"Scarf{index}", $"Scarf{index - 1}", 0.23f, 0, 0, 0.23f)),
            ],
            Parts =
            [
                Part("Scarf", "Scarf1", "scarf", 0.46f, 0, 0), Part("LegL", "ThighL", "leg", 0.375f, 0, 0), Part("LegR", "ThighR", "leg", 0.375f, 0, 0),
                new() { Name = "BootL", Bone = "FootL", Sprite = "boot", Sprites = [new() { Region = "boot", Position = new(0.04f, -0.06f), Rotation = 90, Scale = new(-1, 1) }] },
                Part("BootR", "FootR", "boot", 0.04f, 0.06f, 90),
                Part("Torso", "Hips", "torso", 0.42f, 0, -90), Part("ArmL", "UpperArmL", "arm", 0.365f, 0, 0), Part("HandL", "HandL", "hand", 0.03f, 0, -90),
                Part("Head", "Head", "head", 0.36f, 0, -90),
                new()
                {
                    Name = "Face", Bone = "Head", Sprite = "open",
                    Sprites = [.. new[] { "open", "blink", "happy", "surprised" }.Select(face => new RigSprite2D { Name = face, Region = $"face/{face}", Position = new(0.29f, 0), Rotation = -90 })],
                },
                new()
                {
                    Name = "Hat", Bone = "Head", Sprite = "cap",
                    Sprites = [new() { Region = "cap", Position = new(0.76f, -0.02f), Rotation = -90 }, new() { Region = "crown", Position = new(0.83f, 0), Rotation = -90 }],
                },
                Part("ArmR", "UpperArmR", "arm", 0.365f, 0, 0), Part("HandR", "HandR", "hand", 0.03f, 0, -90),
            ],
            Clips =
            [
                new()
                {
                    Name = "Wave",
                    Bones =
                    [
                        Breath(0.03f), new() { Bone = "Chest", Ease = RigEase2D.Smooth, Scale = [new(0, 1, 1), new(1, 1.05f, 1.06f), new(2, 1, 1)] },
                        Turn("Head", (0, 3), (1, -3), (2, 3)), Turn("UpperArmR", (0, 296), (1, 302), (2, 296)),
                        Turn("LowerArmR", (0, 30), (0.5f, 75), (1, 30), (1.5f, 75), (2, 30)), Turn("HandR", (0, -15), (0.5f, 15), (1, -15), (1.5f, 15), (2, -15)),
                    ],
                    Parts = [new() { Part = "Face", Sprites = [new(0, "open"), new(0.7f, "blink"), new(0.8f, "open")] }],
                    Events = [new("Blinked", 0.7f)],
                },
                new()
                {
                    Name = "Cheer",
                    Bones =
                    [
                        Breath(0.12f, 0.5f), Turn("Head", (0, -6), (0.25f, 6), (0.5f, -6)), Turn("UpperArmL", (0, 45), (0.25f, 60), (0.5f, 45)), Turn("LowerArmL", (0, -40), (0.25f, -10), (0.5f, -40)),
                        Turn("UpperArmR", (0, 315), (0.25f, 300), (0.5f, 315)), Turn("LowerArmR", (0, 40), (0.25f, 10), (0.5f, 40)),
                    ],
                    // The left arm goes in front of the head.
                    Parts = [new() { Part = "Face", Sprites = [new(0, "happy")] }, new() { Part = "ArmL", Order = [new(0, 20)] }, new() { Part = "HandL", Order = [new(0, 21)] }],
                },
            ],
        };
        foreach (var (part, bones) in new (string, string[])[]
                 {
                     ("Scarf", [.. Enumerable.Range(1, 5).Select(index => $"Scarf{index}")]), ("LegL", ["ThighL", "ShinL"]), ("LegR", ["ThighR", "ShinR"]), ("Torso", ["Hips", "Chest"]),
                     ("ArmL", ["UpperArmL", "LowerArmL"]), ("ArmR", ["UpperArmR", "LowerArmR"]),
                 })
            rig = rig.WithMesh(part, RigMeshes.FromTexture(atlas, rig.FindPart(part)!.Sprite, spacing: 9)).AutoWeights(part, atlas.Sprites, bones: bones, falloff: part == "Scarf" ? 0.15f : 0.22f);
        return rig;

        static RigBone2D Bone(string name, string? parent, float x, float y, float turn, float length) => new() { Name = name, Parent = parent, Position = new(x, y), Rotation = turn, Length = length };
        static RigPart2D Part(string name, string bone, string region, float x, float y, float turn) =>
            new() { Name = name, Bone = bone, Sprite = region, Sprites = [new() { Region = region, Position = new(x, y), Rotation = turn }] };
        static RigBoneTrack2D Turn(string bone, params (float Time, float Angle)[] keys) =>
            new() { Bone = bone, Ease = RigEase2D.Smooth, Rotation = [.. keys.Select(key => new RigAngleKey2D(key.Time, key.Angle))] };
        static RigBoneTrack2D Breath(float depth, float length = 2) =>
            new() { Bone = "Hips", Ease = RigEase2D.Smooth, Position = [new(0, 0, 0.95f - depth), new(length / 2, 0, 0.95f), new(length, 0, 0.95f - depth)] };
    }

    public static (int, int, byte[]) Draw(bool normals)
    {
        var pixels = new byte[Sheet.Width * Sheet.Height * 4];
        if (normals)
            for (var index = 0; index < pixels.Length; index += 4) (pixels[index], pixels[index + 1], pixels[index + 2], pixels[index + 3]) = (128, 128, 255, 255);
        foreach (var (name, width, height, shapes) in Art)
        {
            var region = Sheet.Find(name)!;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var at = ((region.Y + height - 1 - y) * Sheet.Width + region.X + x) * 4;
                var point = new Vector2(x + 0.5f, y + 0.5f);
                if (normals) Normal(point).CopyTo(pixels, at);
                else Color(point).CopyTo(pixels, at);
            }

            byte[] Color(Vector2 point)
            {
                var (color, alpha) = (Ink, 0f);
                foreach (var shape in shapes)
                {
                    var distance = shape.Distance(point);
                    if (shape.Outlined) (color, alpha) = Over(color, alpha, Ink, Math.Clamp(0.5f - distance, 0, 1));
                    (color, alpha) = Over(color, alpha, shape.Color, Math.Clamp(0.5f - distance - (shape.Outlined ? Line : 0), 0, 1));
                }
                return [Byte(color.X), Byte(color.Y), Byte(color.Z), Byte(alpha)];
            }

            // Rounded near the edge of all the shapes together. Green points up the image.
            byte[] Normal(Vector2 point)
            {
                float Edge(Vector2 at) => shapes.Where(shape => shape.Outlined).Select(shape => shape.Distance(at)).DefaultIfEmpty(-99).Min();
                var slope = new Vector2(Edge(point + Vector2.UnitX) - Edge(point - Vector2.UnitX), Edge(point + Vector2.UnitY) - Edge(point - Vector2.UnitY)) / 2;
                var lean = slope * Math.Clamp(1 + Edge(point) / 12, 0, 1) * 0.8f;
                var normal = Vector3.Normalize(new(lean, 1));
                return [Byte(normal.X / 2 + 0.5f), Byte(normal.Y / 2 + 0.5f), Byte(normal.Z / 2 + 0.5f), 255];
            }
        }
        return (Sheet.Width, Sheet.Height, pixels);

        static (Vector3, float) Over(Vector3 under, float alpha, Vector3 over, float cover) =>
            cover <= 0 ? (under, alpha) : (Vector3.Lerp(over, under, alpha * (1 - cover) / (cover + alpha * (1 - cover))), cover + alpha * (1 - cover));
    }

    /// <summary>Planks that repeat.</summary>
    public static (int, int, byte[]) Wall()
    {
        const int size = 96;
        var pixels = new byte[size * size * 4];
        for (var index = 0; index < size * size; index++)
        {
            var (x, y) = (index % size, index / size);
            var gap = y % 32 < 2 || (x + y / 32 * 40) % size < 2;
            var grain = 0.03f * MathF.Sin(y * 1.9f + 2 * MathF.Sin(x * MathF.Tau / size + y / 32));
            var color = Rgb(0xB79A86) * (gap ? 0.62f : 1 + grain);
            (pixels[index * 4], pixels[index * 4 + 1], pixels[index * 4 + 2], pixels[index * 4 + 3]) = (Byte(color.X), Byte(color.Y), Byte(color.Z), 255);
        }
        return (size, size, pixels);
    }

    /// <summary>Rows of regions with two clear pixels around each.</summary>
    private static SpriteSheet Pack()
    {
        const int width = 512;
        var regions = new List<SpriteRegion>();
        var (x, y, row) = (2, 2, 0);
        foreach (var (name, wide, high, _) in Art)
        {
            if (x + wide + 2 > width) (x, y, row) = (2, y + row + 4, 0);
            regions.Add(new(name, x, y, wide, high));
            (x, row) = (x + wide + 4, Math.Max(row, high));
        }
        return new(width, y + row + 2, regions);
    }

    private static Vector3 Rgb(int hex) => new((hex >> 16) / 255f, (hex >> 8 & 255) / 255f, (hex & 255) / 255f);
    private static byte Byte(float value) => (byte)MathF.Round(Math.Clamp(value, 0, 1) * 255);
    private static float Circle(Vector2 point, Vector2 center, float radius) => Vector2.Distance(point, center) - radius;
    private static float Oval(Vector2 point, Vector2 center, Vector2 radii)
    {
        var scaled = (point - center) / radii;
        var length = scaled.Length();
        return length < 1e-3f ? -MathF.Min(radii.X, radii.Y) : length * (length - 1) / (scaled / radii).Length();
    }
    private static float Box(Vector2 point, Vector2 center, Vector2 half, float round)
    {
        var away = Vector2.Abs(point - center) - half;
        return Vector2.Max(away, Vector2.Zero).Length() + MathF.Min(MathF.Max(away.X, away.Y), 0) - round;
    }
    private static float Segment(Vector2 point, Vector2 a, Vector2 b)
    {
        var (to, along) = (point - a, b - a);
        return (to - along * Math.Clamp(Vector2.Dot(to, along) / along.LengthSquared(), 0, 1)).Length();
    }
    private static float Smooth(float a, float b, float radius)
    {
        var blend = Math.Clamp(0.5f + 0.5f * (b - a) / radius, 0, 1);
        return float.Lerp(b, a, blend) - radius * blend * (1 - blend);
    }
    private static float Blades(Vector2 point, int frame, int color)
    {
        var nearest = 99f;
        for (var blade = 0; blade < 2; blade++)
        {
            var angle = (blade * 180 + color * 90 + frame * 22.5f) * (MathF.PI / 180);
            var (along, across) = (new Vector2(MathF.Cos(angle), MathF.Sin(angle)), new Vector2(-MathF.Sin(angle), MathF.Cos(angle)));
            var at = new Vector2(Vector2.Dot(point - new Vector2(30), along), Vector2.Dot(point - new Vector2(30), across));
            nearest = MathF.Min(nearest, MathF.Max(MathF.Max(-at.Y, at.Y - at.X * 0.6f), at.X - 25));
        }
        return nearest;
    }
}
