using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// The texture mapping station of the materials scene, built and driven from a Behaviour. One brick texture with an F on
/// every tile, so stretching, mirroring and rotation show, covers a wall tiled through <see cref="Material.Uv"/>, a
/// scrolling belt, and three rocks that share a material projected from three sides. A tiled cutout fence casts its
/// holes. U changes the wall's transform and J the rocks' projection.
/// </summary>
internal sealed class TextureMappingScript : KeyScript
{
    private const int Size = 128;
    private static readonly (string Label, UvTransform Uv, UvTransform? Normal)[] Walls =
    [
        ("1 x 1", UvTransform.Identity, null),
        ("3 x 3, turned 30 degrees", new() { Tiling = new(3, 3), Rotation = float.DegreesToRadians(30) }, null),
        ("1 x 1, normal map 4 x 4", UvTransform.Identity, new UvTransform { Tiling = new(4, 4) }),
    ];

    private Material _wall = null!, _belt = null!, _rock = null!, _fence = null!;
    private Mesh _cube = null!, _sphere = null!;
    private Node _turning = null!;
    private int _state;

    public string WallLabel => Walls[_state].Label;
    public string RockLabel => _rock.Projection switch
    {
        TextureProjection.Uv => "MESH UV",
        TextureProjection.TriplanarWorld => "TRIPLANAR, WORLD AXES",
        _ => "TRIPLANAR, OBJECT AXES",
    };

    public override void Start()
    {
        _cube = App.CreateMesh(MeshData.Cube());
        _sphere = App.CreateMesh(MeshData.Sphere());
        var color = Tile(Brick);
        var normal = Tile(BrickNormal, srgb: false);

        _wall = Bricks(color, normal);
        Place("Tiled wall", _cube, _wall, new(-4.6f, 1.1f, -0.6f), new(2.2f, 2.2f, 0.25f));

        _belt = Bricks(color, normal);
        _belt.Uv = new() { Tiling = new(1, 3), Scroll = new(0, 0.5f) };
        Place("Scrolling belt", _cube, _belt, new(-4.6f, 0.15f, 1.7f), new(1.2f, 0.3f, 3));

        _rock = Bricks(color, normal);
        _rock.Projection = TextureProjection.TriplanarObject;
        _rock.TriplanarScale = 0.8f;
        _rock.TriplanarSharpness = 6;
        Place("Stretched box", _cube, _rock, new(-0.4f, 0.45f, 1.6f), new(3.6f, 0.9f, 0.9f));
        Place("Boulder", _sphere, _rock, new(-1.2f, 1.1f, -0.7f), new(2.2f));
        _turning = Place("Turning box", _cube, _rock, new(1.5f, 1.2f, -0.6f), new(1.3f));

        _fence = App.CreateMaterial(new(0.75f, 0.52f, 0.2f, 1), Tile(Lattice));
        _fence.AlphaMode = AlphaMode.Mask;
        _fence.Roughness = 0.6f;
        _fence.Uv = new() { Tiling = new(5, 4), Rotation = float.DegreesToRadians(45) };
        Place("Cutout fence", _cube, _fence, new(4.7f, 1, 0.4f), new(2.6f, 2, 0.04f));
    }

    public override void Update(Time time)
    {
        _turning.Transform.Rotation = Quaternion.CreateFromYawPitchRoll((float)time.Total * 0.4f, 0.5f, 0);
        if (Pressed(Key.U))
        {
            _state = (_state + 1) % Walls.Length;
            _wall.Uv = Walls[_state].Uv;
            _wall.NormalUv = Walls[_state].Normal;
            Log.Info($"Texture mapping demo: wall {WallLabel}.");
        }
        if (Pressed(Key.J))
        {
            _rock.Projection = (TextureProjection)(((int)_rock.Projection + 1) % 3);
            Log.Info($"Texture mapping demo: projection {_rock.Projection}.");
        }
    }

    private Material Bricks(Texture color, Texture normal)
    {
        var material = App.CreateMaterial(Vector4.One, color, normal);
        material.Roughness = 0.75f;
        return material;
    }

    private Node Place(string name, Mesh mesh, Material material, Vector3 position, Vector3 scale)
    {
        var node = Node.Add(new Node(name, mesh, material));
        node.Transform.Position = position;
        node.Transform.Scale = scale;
        return node;
    }

    /// <summary>A repeating texture; a <see cref="DynamicTexture"/> clamps at its edges, so tiling would stretch its border.</summary>
    private Texture Tile(Func<int, int, Vector4> texel, bool srgb = true)
    {
        var pixels = new byte[Size * Size * 4];
        for (var y = 0; y < Size; y++)
        for (var x = 0; x < Size; x++)
        {
            var value = Vector4.Clamp(texel(x, y), Vector4.Zero, Vector4.One) * 255;
            for (var channel = 0; channel < 4; channel++) pixels[(y * Size + x) * 4 + channel] = (byte)MathF.Round(value[channel]);
        }
        return App.Own(new Texture(App.Graphics, Size, Size, pixels, srgb));
    }

    private static bool Letter(int x, int y) => x is >= 48 and < 58 && y is >= 36 and < 92
        || x is >= 48 and < 82 && y is >= 36 and < 46 || x is >= 48 and < 74 && y is >= 58 and < 68;

    /// <summary>0 in the mortar, 1 on a brick, with a bevel between them; the F stands out of the bricks.</summary>
    private static float Height(int x, int y)
    {
        (x, y) = ((x + Size) % Size, (y + Size) % Size);
        if (Letter(x, y)) return 1.4f;
        var row = y / 32;
        var along = (x + row % 2 * 32) % 64;
        var edge = Math.Min(Math.Min(along, 63 - along), Math.Min(y % 32, 31 - y % 32));
        return Math.Clamp((edge - 1) / 3f, 0, 1);
    }

    private static Vector4 Brick(int x, int y)
    {
        if (Letter(x, y)) return new(0.95f, 0.87f, 0.62f, 1);
        var brick = new Vector4(0.62f, 0.3f + 0.05f * (y / 32), 0.2f, 1);
        return Vector4.Lerp(new(0.6f, 0.6f, 0.57f, 1), brick, Height(x, y));
    }

    private static Vector4 BrickNormal(int x, int y)
    {
        // Green points up the image, towards decreasing V.
        var normal = Vector3.Normalize(new Vector3(Height(x - 1, y) - Height(x + 1, y), Height(x, y + 1) - Height(x, y - 1), 1.2f));
        return new(normal * 0.5f + new Vector3(0.5f), 1);
    }

    private static Vector4 Lattice(int x, int y) => new(1, 1, 1, x < 28 || y < 28 ? 1 : 0);
}
