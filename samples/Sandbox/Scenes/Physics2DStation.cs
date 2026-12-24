using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics2D;

/// <summary>
/// 2D physics from script: a stack of crates, a bridge of hinged planks, a cart with driven wheels, a weight on a spring, one
/// on a rod, and a platformer character on a tile level. The ground, the planks and the crates name surface types,
/// so steps and knocks sound like them. E opens the yard or goes back; A, D and Space move the hero and S drops through a plank.
/// K throws a ball, F cuts the bridge or ties it again, and Z turns the scene's gravity over.
/// </summary>
internal sealed class Physics2DStation : KeyScript
{
    private const int Cell = 16;
    private const int Block = 1, SlopeUp = 2, Plank = 3;
    private const int Planks = 8;
    private const float Floor = 2;
    private static readonly Vector3 Place = new(300, -4.5f, 0);

    private Texture? _texture;
    private Node? _yard;
    private Node _hero = null!, _cut = null!;
    private Joint2DSettings? _tie;
    private (Vector3 Position, float Size) _view;

    public override void Update(Time time)
    {
        if (Pressed(Key.E))
        {
            if (_yard is null) Open();
            else Close();
        }
        if (_yard is null) return;
        if (Pressed(Key.K)) Throw();
        if (Pressed(Key.F)) CutOrTie();
        if (Pressed(Key.Z))
        {
            Scene.Gravity2D = -Scene.Gravity2D;
            Log.Info($"2D physics demo: Behaviour set the gravity to {(Scene.Gravity2D.Y > 0 ? "up" : "down")}.");
        }
    }

    public override void Stop() => _texture?.Dispose();

    private void Open()
    {
        _texture ??= DrawAtlas();
        foreach (var surface in new[] { "grass", "wood", "metal" })
            App.Surfaces.Types.Register(surface, new() { Footsteps = Sounds($"{surface}-step-1", $"{surface}-step-2"), Impacts = Sounds($"{surface}-hit-1", $"{surface}-hit-2") });
        _yard = Scene.Root.Add(new Node("2D physics yard") { Transform = { Position = Place } });
        _yard.Components = new() { Tilemap = new() { CellSize = new(0.5f), Layers = [new() { Name = "Ground" }] } };
        var map = App.GetTilemap(_yard)!;
        (map.Texture, map.Tileset) = (_texture, Tiles);
        map.Fill(0, new(0, 0), new(31, 3), Block);
        map.Fill(0, new(14, 1), new(21, 3), 0);
        map.SetTiles(0, [(new(25, 4), SlopeUp)]);
        map.Fill(0, new(26, 4), new(31, 4), Block);
        map.Fill(0, new(23, 8), new(26, 8), Plank);
        // The shelf of the cart, with a block at each end.
        map.Fill(0, new(0, 12), new(13, 12), Block);
        map.SetTiles(0, [(new(0, 13), Block), (new(13, 13), Block)]);

        for (var row = 0; row < 5; row++)
            for (var column = 0; column < 5 - row; column++)
                Add($"Crate {row}.{column}", new(0.8f + (column + row / 2f) * 0.52f, Floor + 0.25f + row * 0.5f), Body(1, new Collider2DSettings { Size = new(0.5f), Surface = "wood" }), "crate", new(0.5f));

        BuildBridge();
        BuildCart(new(3.5f, 7));

        var weight = Add("Weight", new(13, 6.6f), Body(4, new Collider2DSettings { Size = new(0.6f) }), "crate", new(0.6f));
        weight.Components = weight.Components! with { Joint2D = new() { Kind = Joint2DKind.Spring, ConnectedAnchor = World(new(13, 9)), Length = 1.6f, Frequency = 1.2f, DampingRatio = 0.1f } };
        App.AddBehaviour<Rope2D>(weight);
        var pendulum = Add("Pendulum", new(8.6f, 8.2f), Body(2, new Collider2DSettings { Shape = Collider2DShape.Circle, Radius = 0.3f }), "ball", new(0.6f));
        pendulum.Components = pendulum.Components! with { Joint2D = new() { Kind = Joint2DKind.Distance, ConnectedAnchor = World(new(10.5f, 9)) } };
        App.AddBehaviour<Rope2D>(pendulum);

        var coin = Add("Coin", new(12.25f, 5), new() { Motion = BodyMotion.Static, Colliders = [new() { Shape = Collider2DShape.Circle, Radius = 0.25f, IsTrigger = true }] }, "coin", new(0.5f));
        App.AddBehaviour<Coin2D>(coin);

        // The node of a character is at its feet.
        _hero = _yard.Add(new Node("2D hero") { Components = new() { Character2D = new() { Radius = 0.22f, Height = 0.6f, MoveSpeed = 4, JumpSpeed = 10.5f } } });
        _hero.Transform.Position = new(5, Floor, 0);
        var look = _hero.Add(new Node("Look") { Components = new() { Sprite = new() { Region = "hero", Mode = SpriteDrawMode.Sliced, Size = new(0.6f), OrderInLayer = 5 } } });
        look.Transform.Position = new(0, 0.3f, 0);
        App.GetSprite(look)!.Texture = _texture;
        App.AddBehaviour<Hero2D>(_hero);

        _view = (Scene.MainCamera.Position, Scene.MainCamera.OrthographicSize);
        Scene.MainCamera.Position = Place + new Vector3(8, 4.5f, 10);
        Log.Info($"2D physics demo: Behaviour built {App.Physics2D.Bodies.Count} bodies and {App.Physics2D.Joints.Count} joints.");
    }

    private void Close()
    {
        Scene.Root.Remove(_yard!);
        (_yard, _tie) = (null, null);
        Scene.Gravity2D = new(0, -9.81f);
        (Scene.MainCamera.Position, Scene.MainCamera.OrthographicSize) = _view;
        Log.Info("2D physics demo: Behaviour removed the yard.");
    }

    /// <summary>Planks of half a metre across the gap from 7 to 11 m. Each hangs on the one before, the ends on the world.</summary>
    private void BuildBridge()
    {
        Node? last = null;
        for (var index = 0; index < Planks; index++)
        {
            var plank = Add($"Plank {index}", new(7.25f + index * 0.5f, Floor - 0.06f), Body(4, new Collider2DSettings { Size = new(0.5f, 0.12f), Surface = "wood" }) with { LinearDamping = 0.5f }, "plank", new(0.5f, 0.12f));
            plank.Components = plank.Components! with { Joint2D = new() { BodyB = last?.Id.ToString(), Anchor = new(-0.25f, 0) } };
            if (index == Planks / 2) _cut = plank;
            last = plank;
        }
        _yard!.Add(new Node("Bridge end") { Components = new() { Joint2D = new() { BodyA = last!.Id.ToString() } } }).Transform.Position = new(11, Floor - 0.06f, 0);
    }

    private void BuildCart(Vector2 at)
    {
        var cart = Add("Cart", at, Body(3, new Collider2DSettings { Size = new(1.2f, 0.3f) }), "plank", new(1.2f, 0.3f));
        foreach (var side in new[] { -1, 1 })
        {
            var wheel = Add($"Wheel {side}", at + new Vector2(side * 0.42f, -0.22f), Body(1, new Collider2DSettings { Shape = Collider2DShape.Circle, Radius = 0.22f, Friction = 1 }), "ball", new(0.44f), 2);
            wheel.Components = wheel.Components! with
            {
                Joint2D = new() { Kind = Joint2DKind.Wheel, BodyA = cart.Id.ToString(), BodyB = wheel.Id.ToString(), Frequency = 5, DampingRatio = 0.7f, Motor = true, MotorSpeed = -400, MaxMotorForce = 6 },
            };
        }
        App.AddBehaviour<Cart2D>(cart);
    }

    /// <summary>A body made while the scene runs, thrown over the hero's head at the crates.</summary>
    private void Throw()
    {
        var hero = _hero.Transform.Position;
        var ball = Add("Ball", new(hero.X - 0.6f, hero.Y + 1), Body(3, new Collider2DSettings { Shape = Collider2DShape.Circle, Radius = 0.2f, Bounce = 0.5f, Surface = "metal" }) with { Continuous = true }, "ball", new(0.4f));
        App.GetBody2D(ball)!.LinearVelocity = new(-14, 2);
        Log.Info("2D physics demo: Behaviour threw a ball.");
    }

    private void CutOrTie()
    {
        var components = _cut.Components!;
        if (_tie is null)
        {
            (_tie, _cut.Components) = (components.Joint2D, components with { Joint2D = null });
            Log.Info("2D physics demo: Behaviour cut the bridge.");
            return;
        }
        // The half that hangs comes back to where the other one ends, and is tied there.
        var other = Scene.AuthoredNodes(_yard!).First(node => node.Name == $"Plank {Planks / 2 - 1}");
        _cut.Transform.Position = other.Transform.Position + Vector3.Transform(new(0.25f, 0, 0), other.Transform.Rotation) + Vector3.Transform(new(0.25f, 0, 0), _cut.Transform.Rotation);
        (_cut.Components, _tie) = (components with { Joint2D = _tie }, null);
        Log.Info("2D physics demo: Behaviour tied the bridge again.");
    }

    private static SurfaceSoundSet Sounds(params string[] clips) => new() { Clips = clips };

    private static RigidBody2DSettings Body(float mass, params Collider2DSettings[] colliders) => new() { Mass = mass, Colliders = colliders };

    private static Vector2 World(Vector2 inYard) => new Vector2(Place.X, Place.Y) + inYard;

    private Node Add(string name, Vector2 position, RigidBody2DSettings body, string region, Vector2 size, short order = 1)
    {
        var node = _yard!.Add(new Node(name) { Components = new() { RigidBody2D = body, Sprite = new() { Region = region, Mode = SpriteDrawMode.Sliced, Size = size, OrderInLayer = order } } });
        node.Transform.Position = new(position, 0);
        App.GetSprite(node)!.Texture = _texture;
        return node;
    }

    private static readonly Tileset Tiles = new()
    {
        Tiles =
        [
            new() { Id = Block, Name = "Block", Region = "block", Collision = TileCollision.Full, Surface = "grass" },
            new() { Id = SlopeUp, Name = "Slope up", Region = "slope", Surface = "grass", Collision = TileCollision.Polygon, Polygon = [new(0, 0), new(1, 0), new(1, 1)] },
            new() { Id = Plank, Name = "Plank", Region = "ledge", Surface = "wood", Collision = TileCollision.Polygon, Polygon = [new(0, 0.7f), new(1, 0.7f), new(1, 1), new(0, 1)], OneWay = true },
        ],
    };

    private Texture DrawAtlas()
    {
        string[] regions = ["block", "slope", "ledge", "crate", "plank", "ball", "coin", "hero"];
        var pixels = new byte[Cell * regions.Length * Cell * 4];
        for (var i = 0; i < Cell * regions.Length * Cell; i++)
        {
            var (x, y) = (i % (Cell * regions.Length), i / (Cell * regions.Length));
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = SpriteStation.Color(Texel(regions[x / Cell], x % Cell, y));
        }
        return new(App.Graphics, Cell * regions.Length, Cell, pixels, sampling: new(TextureFilter.Point, TextureWrap.Clamp, Mipmaps: false))
        {
            Sprites = new SpriteSheet(Cell * regions.Length, Cell, regions.Select((name, index) => new SpriteRegion(name, index * Cell, 0, Cell, Cell))),
        };
    }

    private static char Texel(string region, int x, int y)
    {
        var away = new Vector2(x - 7.5f, y - 7.5f).Length();
        var border = x is 0 or 15 || y is 0 or 15;
        return region switch
        {
            "block" => border ? 'm' : (x * 7 + y * 11) % 23 == 0 ? 'm' : 'b',
            "slope" => x + y < 15 ? ' ' : x + y < 17 ? 'm' : 'b',
            "ledge" => y > 4 ? ' ' : y is 0 or 4 || x % 8 == 0 ? 'k' : 'o',
            "crate" => border || x == y || x == 15 - y ? 'n' : 'o',
            "plank" => y is < 2 or > 13 || x is 0 or 15 ? 'k' : 'n',
            // The bar across it shows that it turns.
            "ball" => away > 7.9f ? ' ' : away > 6.4f ? 'k' : x is 7 or 8 ? 'w' : 'p',
            "coin" => away > 6 ? ' ' : away > 4.6f ? 'o' : 'y',
            _ => border && (x + y) % 15 == 0 ? ' ' : border ? 'k' : y is > 4 and < 8 && x is 8 or 12 ? 'k' : y < 9 ? 'g' : 'G',
        };
    }
}

/// <summary>Reads the running character: it turns the sprite the way it walks, takes its steps, and tells when it lands and what it meets.</summary>
internal sealed class Hero2D : Behaviour
{
    private const float Stride = 0.55f;
    private bool _grounded = true;
    private float _walked;
    private string? _on;

    public override void Update(Time time)
    {
        var character = App.GetCharacter2D(Node)!;
        if (character.DesiredSpeed != 0)
        {
            var look = Node.Children[0];
            look.Components = look.Components! with { Sprite = look.Components!.Sprite! with { FlipX = character.DesiredSpeed < 0 } };
        }
        _walked = character.IsGrounded ? _walked + MathF.Abs(character.Velocity.X) * time.Delta : 0;
        if (_walked > Stride)
        {
            _walked = 0;
            if (App.Surfaces.Footstep(Node)?.Surface?.Key is { } surface && surface != _on) Log.Info($"2D physics demo: the hero steps on {_on = surface}.");
        }
        if (character.IsGrounded && !_grounded && character.Ground is { OneWay: true }) Log.Info("2D physics demo: the hero landed on a one-way platform.");
        _grounded = character.IsGrounded;
    }

    public override void OnCollisionEnter(Collision collision)
    {
        if (collision.Other?.Name == "Plank 0") Log.Info("2D physics demo: the hero stepped on the bridge.");
    }
}

/// <summary>A trigger that goes when the hero touches it.</summary>
internal sealed class Coin2D : Behaviour
{
    public override void OnTriggerEnter(Node other)
    {
        if (App.GetCharacter2D(other) is null) return;
        Log.Info("2D physics demo: the hero took the coin.");
        Node.Parent?.Remove(Node);
    }
}

/// <summary>Draws the running joint of its node as a line.</summary>
internal sealed class Rope2D : Behaviour
{
    public override void LateUpdate(Time time)
    {
        if (App.GetJoint2D(Node) is { } joint) DebugDraw.Line(new(joint.AnchorA, 0), new(joint.AnchorB, 0), new Vector4(0.1f, 0.08f, 0.14f, 1));
    }
}

/// <summary>Turns the motors of its two wheels round when the cart comes to an end of its shelf, by changing their Joint 2D.</summary>
internal sealed class Cart2D : Behaviour
{
    private bool _left;

    public override void FixedUpdate(Time time)
    {
        var x = Node.Transform.Position.X;
        if (_left ? x > 1.6f : x < 5.4f) return;
        _left = !_left;
        foreach (var wheel in Node.Parent!.Children.Where(node => node.Components?.Joint2D?.BodyA == Node.Id.ToString()))
            wheel.Components = wheel.Components! with { Joint2D = wheel.Components!.Joint2D! with { MotorSpeed = _left ? 400 : -400 } };
    }
}
