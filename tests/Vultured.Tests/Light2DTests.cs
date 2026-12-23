using System.Numerics;

namespace Vultured.Tests;

/// <summary>The 2D lights and shadow casters changed by behaviours, and what the desktop and web passes receive for them.</summary>
public sealed class Light2DTests
{
    private sealed class Script(Action<Script> start, Action<Script>? update = null) : Behaviour
    {
        public Scene World => Scene;
        public AppServices Services => App;
        public override void Start() => start(this);
        public override void Update(Time time) => update?.Invoke(this);
    }

    private static Camera Flat(float size = 10)
    {
        var camera = new Camera { Projection = ProjectionMode.Orthographic, OrthographicSize = size, Position = new(0, 0, 20), Far = 100 };
        camera.LookAt(Vector3.Zero);
        return camera;
    }

    private static Light2DPacker Pack(Scene scene, Camera? camera = null, uint layers = uint.MaxValue)
    {
        var frame = new Lights2DFrame();
        scene.CollectLights2D(frame);
        camera ??= Flat();
        var packer = new Light2DPacker();
        packer.Prepare(camera, WebSceneRendering.ViewProjection(camera, 1), frame, layers, _ => 3);
        return packer;
    }

    private static Node Box(Scene scene, Vector3 position, float half = 0.5f, bool selfShadow = false, string[]? layers = null) =>
        scene.Root.Add(new Node("Box")
        {
            Transform = { Position = position },
            Components = new()
            {
                ShadowCaster2D = new()
                {
                    Shape = ShadowCaster2DShape.Polygon, SelfShadow = selfShadow, SortingLayers = layers,
                    Points = [new(-half, -half), new(half, -half), new(half, half), new(-half, half)],
                },
            },
        });

    private static byte[] Image(int width, int height, Func<int, int, bool> solid)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            rgba[(y * width + x) * 4 + 3] = (byte)(solid(x, y) ? 255 : 0);
        return rgba;
    }

    [Fact]
    public void A_behaviour_creates_changes_and_removes_a_light_and_its_shadows()
    {
        var scene = new Scene();
        var (lights, shadows, colours) = (new List<int>(), new List<int>(), new List<Vector4>());
        Node lamp = null!, box = null!;
        var step = 0;
        var app = new AppServices(null!, scene, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);
        using var session = new ScriptSession(scene, null!, app, null);
        session.Add(scene.Root, new Script(
            script =>
            {
                lamp = script.World.CreateLight2D("Lamp", default, new() { Color = new(1, 0.5f, 0), Intensity = 2, Radius = 4 });
                box = Box(script.World, new(2, 0, 0));
                Assert.Null(script.Services.GetLight2D(box));
                Assert.Null(script.Services.GetShadowCaster2D(lamp));
            },
            script =>
            {
                switch (++step)
                {
                    case 2: script.Services.GetLight2D(lamp)!.Settings = script.Services.GetLight2D(lamp)!.Settings with { Color = Vector3.UnitZ, CastShadows = false }; break;
                    case 3: box.Components = null; break;
                    case 4: lamp.Components = null; break;
                }
            }));
        for (var frame = 0; frame < 4; frame++)
        {
            session.Update(new Time());
            var packed = Pack(scene);
            lights.Add(packed.Lights.Length);
            shadows.Add(packed.Edges.Length);
            if (packed.Lights.Length > 0) colours.Add(packed.Lights[0].ColorBlend);
        }
        Assert.Equal([1, 1, 1, 0], lights);
        Assert.True(shadows[0] > 0);
        Assert.Equal([0, 0, 0], shadows[1..]);
        Assert.Equal(new Vector4(2, 1, 0, 0), colours[0]);
        Assert.Equal(new Vector4(0, 0, 2, 0), colours[1]);
    }

    [Fact]
    public void A_caster_blocks_with_its_far_side_and_shades_itself_with_its_near_side()
    {
        var scene = new Scene();
        scene.CreateLight2D("Lamp", default, new() { Radius = 6 });
        var node = Box(scene, new(3, 0, 0));
        // The lamp sees the box from the left: the right side, and the top and the bottom seen from inside, are its far sides.
        Assert.All(Pack(scene).Edges.ToArray(), edge => Assert.True(MathF.Max(edge.A.X, edge.B.X) == 3.5f));
        Assert.Equal(3, Pack(scene).Edges.Length);

        node.Runtime.ShadowCaster2D!.Settings = node.Runtime.ShadowCaster2D.Settings with { SelfShadow = true };
        var near = Assert.Single(Pack(scene).Edges.ToArray());
        Assert.Equal((2.5f, 2.5f, 6f), (near.A.X, near.B.X, near.Range));

        // Mirroring the node turns neither side round.
        node.Transform.Scale = new(-1, 1, 1);
        near = Assert.Single(Pack(scene).Edges.ToArray());
        Assert.Equal((2.5f, 2.5f), (near.A.X, near.B.X));
    }

    [Fact]
    public void A_light_inside_a_caster_shines_out_of_it()
    {
        var scene = new Scene();
        scene.CreateLight2D("Lamp", default, new() { Radius = 6 });
        Box(scene, default, 1);
        Assert.Equal(0, Pack(scene).Edges.Length);
        Assert.Equal(-1, Pack(scene).Lights[0].Shadow.X);
    }

    [Fact]
    public void Lights_and_shadows_reach_the_sorting_layers_they_name()
    {
        var scene = new Scene();
        scene.SortingLayers.Set(["Back", "Default", "Front"]);
        scene.CreateLight2D("All", default, new() { Radius = 6 });
        scene.CreateLight2D("Front only", default, new() { Radius = 6, SortingLayers = ["Front", "Gone"] });
        scene.CreateLight2D("None", default, new() { Radius = 6, SortingLayers = [] });
        Box(scene, new(3, 0, 0), layers: ["Default", "Front"]);
        Box(scene, new(-3, 0, 0), layers: ["Front"]);
        var packed = Pack(scene);

        Assert.Equal(2, packed.Lights.Length);
        int Group(int layer) => packed.LayerCodes[layer] % 32;
        int Row(int layer) => packed.LayerCodes[layer] / 32 - 1;
        bool Reaches(int light, int layer) => ((int)packed.Lights[light].Outline.W >> Group(layer) & 1) != 0;
        Assert.Equal([true, true, true], Enumerable.Range(0, 3).Select(layer => Reaches(0, layer)));
        Assert.Equal([false, false, true], Enumerable.Range(0, 3).Select(layer => Reaches(1, layer)));

        // The back layer has no shadows, the middle one those of a box, the front one both.
        Assert.Equal(-1, Row(0));
        int Edges(int light, int layer)
        {
            var row = packed.Lights[light].Shadow.X + Row(layer);
            return packed.Edges.ToArray().Count(edge => edge.Row == row);
        }
        Assert.Equal((3, 6, 6), (Edges(0, 1), Edges(0, 2), Edges(1, 2)));
        Assert.Equal(4, packed.Rows);

        // A light that no layer with a box takes costs no shadow edges.
        scene.SortingLayers.Set(["Back", "Default"]);
        Assert.Equal(1, Pack(scene).Lights.Length);
    }

    [Fact]
    public void Light_kinds_pack_their_shapes()
    {
        var scene = new Scene();
        var spot = scene.CreateLight2D("Spot", new(1, 2, 0), new() { Type = Light2DType.Spot, Radius = 3, InnerRadius = 1, InnerAngle = 0.2f, OuterAngle = 0.5f, Height = 2 });
        spot.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        scene.CreateLight2D("Room", new(0, 1, 0), new() { Type = Light2DType.Freeform, Radius = 0.5f });
        scene.CreateLight2D("Night", new(500, 0, 0), new() { Type = Light2DType.Global, Blend = Light2DBlend.Additive });
        using var cookie = new DynamicTexture(200, 100);
        var window = scene.CreateLight2D("Window", default, new() { Type = Light2DType.Sprite, PixelsPerUnit = 100 });
        Assert.Equal(3, Pack(scene).Lights.Length); // The window has no image yet.
        window.Runtime.Light2D!.Cookie = cookie;
        var packed = Pack(scene);
        var lights = packed.Lights;

        Assert.Equal(new Vector4(1, 2, 2, 1), lights[0].PositionType);
        Assert.Equal((0f, 1f), (MathF.Round(lights[0].Cone.X, 5), lights[0].Cone.Y));
        Assert.Equal((4, 0f, 4f), (packed.Points.Length, lights[1].Outline.X, lights[1].Outline.Y));
        Assert.Equal(new Vector4(-1, 0, 1, 0), packed.Points[0]);
        Assert.Equal((2f, 1f), (lights[2].PositionType.W, lights[2].ColorBlend.W));

        // The image spans 2 by 1 units around the node, with its top row up.
        Assert.Equal(3, lights[3].Outline.Z);
        Vector2 At(float x, float y)
        {
            var at = new Vector4(x, y, 1, 0);
            var light = Pack(scene).Lights[3];
            return new(Vector4.Dot(light.CookieU, at), Vector4.Dot(light.CookieV, at));
        }
        Assert.Equal(new Vector2(0, 0), At(-1, 0.5f));
        Assert.Equal(new Vector2(1, 1), At(1, -0.5f));
    }

    [Fact]
    public void Lights_out_of_the_view_are_left_out()
    {
        var scene = new Scene();
        scene.CreateLight2D("Near", new(6, 0, 0), new() { Radius = 2 });
        scene.CreateLight2D("Far", new(20, 0, 0), new() { Radius = 2 });
        scene.CreateLight2D("Off", default, new() { Enabled = false });
        scene.CreateLight2D("Hidden", default, new()).Visible = false;
        scene.CreateLight2D("Other view", default, new()).LayerMask = 2;
        Assert.Equal(6, Assert.Single(Pack(scene, layers: 1).Lights.ToArray()).PositionType.X);
    }

    [Fact]
    public void More_lights_than_the_limits_shine_without_shadows_or_not_at_all()
    {
        var scene = new Scene();
        Box(scene, new(1, 0, 0));
        for (var index = 0; index < Light2DPacker.MaxLights + 5; index++) scene.CreateLight2D("Lamp", default, new() { Radius = 3 });
        var packed = Pack(scene);
        Assert.Equal((Light2DPacker.MaxLights, Light2DPacker.ShadowRows), (packed.Lights.Length, packed.Rows));
    }

    [Fact]
    public void A_sprites_outline_follows_its_opaque_pixels()
    {
        // An L with a hole in its foot, and a speck.
        var mask = AlphaMask.FromRgba(32, 32, Image(32, 32, (x, y) =>
            x is >= 4 and < 12 && y is >= 4 and < 28 || x is >= 12 and < 28 && y is >= 16 and < 28 && !(x is >= 16 and < 24 && y is >= 20 and < 24) || (x, y) == (30, 1)));
        var loops = SpriteOutline.Trace(mask, 0, 0, 32, 32, 0.5f, 0.5f);
        Assert.Equal([-32f, 8 * 24 + 16 * 12], loops.Select(SpriteOutline.Area).Order());
        var outer = loops.Single(loop => SpriteOutline.Area(loop) > 0);
        // From the lower left corner with Y up, one corner for each of the L's.
        Assert.Equal([new(4, 4), new(4, 28), new(12, 16), new(12, 28), new(28, 4), new(28, 16)], outer.OrderBy(at => at.X).ThenBy(at => at.Y));
    }

    [Fact]
    public void A_round_image_gets_few_corners_close_to_its_edge()
    {
        var mask = AlphaMask.FromRgba(64, 64, Image(64, 64, (x, y) => Vector2.Distance(new(x + 0.5f, y + 0.5f), new(32)) < 24));
        var loop = Assert.Single(SpriteOutline.Trace(mask, 0, 0, 64, 64, 0.5f, 1.5f));
        Assert.InRange(loop.Length, 8, 24);
        Assert.All(loop, corner => Assert.InRange(Vector2.Distance(corner, new(32)), 22.5f, 25.5f));
    }

    [Fact]
    public void Pixels_that_touch_at_a_corner_are_outlined_apart()
    {
        var mask = AlphaMask.FromRgba(8, 8, Image(8, 8, (x, y) => x < 4 == y < 4));
        var loops = SpriteOutline.Trace(mask, 0, 0, 8, 8, 0.5f, 0);
        Assert.Equal([16f, 16f], loops.Select(SpriteOutline.Area));
    }

    [Fact]
    public void A_sprite_caster_follows_the_sprites_region_and_flip()
    {
        var scene = new Scene();
        scene.CreateLight2D("Lamp", new(-4, 0.5f, 0), new() { Radius = 20 });
        using var texture = new DynamicTexture(16, 8, Image(16, 8, (x, y) => x is >= 8 and < 12))
        {
            Sprites = new SpriteSheet(16, 8, [new("left", 0, 0, 8, 8), new("right", 8, 0, 8, 8) { Pivot = default }]),
        };
        var node = scene.CreateSprite("Post", default, new() { Region = "right", PixelsPerUnit = 8 });
        node.Runtime.Sprite!.Texture = texture;
        node.Components = node.Components! with { ShadowCaster2D = new() { Tolerance = 0 } };
        var caster = node.Runtime.ShadowCaster2D!;
        (float, float) Span()
        {
            Pack(scene);
            var corners = caster.Outline.SelectMany(loop => loop).ToArray();
            return corners.Length == 0 ? default : (corners.Min(at => at.X), corners.Max(at => at.X));
        }
        Assert.Equal((0f, 0.5f), Span());
        Assert.True(SpriteOutline.Area(caster.Outline[0]) > 0);

        // A new colour keeps the outline, a flip and another region make a new one.
        var outline = caster.Outline;
        node.Components = node.Components with { Sprite = node.Components.Sprite! with { Tint = new(1, 0, 0, 1) } };
        Span();
        Assert.Same(outline, caster.Outline);
        node.Components = node.Components with { Sprite = node.Components.Sprite! with { FlipX = true } };
        Assert.Equal((-0.5f, 0f), Span());
        Assert.True(SpriteOutline.Area(caster.Outline[0]) > 0);
        node.Components = node.Components with { Sprite = node.Components.Sprite! with { Region = "left" } };
        Assert.Equal(default, Span());

        // Drawing on the texture shows after a refresh.
        texture.SetPixels(new(0, 0, 8, 8), Image(8, 8, (_, _) => true));
        Assert.Equal(default, Span());
        caster.Refresh();
        Assert.Equal((-0.5f, 0.5f), Span());
    }

    [Fact]
    public void An_arm_of_a_sprite_does_not_shade_the_rest_of_it()
    {
        // Two posts side by side: seen from the left, light leaves the first and meets the second.
        var scene = new Scene();
        scene.CreateLight2D("Lamp", new(-4, 0, 0), new() { Radius = 20 });
        using var texture = new DynamicTexture(24, 8, Image(24, 8, (x, _) => x is < 8 or >= 16));
        var node = scene.CreateSprite("Gate", default, new() { PixelsPerUnit = 8 });
        node.Runtime.Sprite!.Texture = texture;
        node.Components = node.Components! with { ShadowCaster2D = new() };
        // The lamp is 4 from the middle. The right post ends at 5.5 and hides the end of the left one, at 3.5, but for its corners.
        var edges = Pack(scene).Edges.ToArray();
        Assert.DoesNotContain(edges, edge => edge.A.X == 3.5f && edge.B.X == 3.5f && edge.A.Y * edge.B.Y < 0);
        Assert.Contains(edges, edge => edge.A.X == 5.5f && edge.B.X == 5.5f && edge.A.Y * edge.B.Y < 0);
        node.Runtime.ShadowCaster2D!.Settings = new() { SelfShadow = true };
        Assert.Contains(Pack(scene).Edges.ToArray(), edge => edge.A.X == 2.5f && edge.B.X == 2.5f);
    }

    private static Tileset Blocks() => new()
    {
        Tiles =
        [
            new() { Id = 1, Collision = TileCollision.Full },
            new() { Id = 2, Collision = TileCollision.Polygon, Polygon = [new(0, 0), new(1, 0), new(1, 1)] },
            new() { Id = 3 },
        ],
    };

    [Fact]
    public void Tiles_share_no_edges_inside_and_join_them_along_a_row()
    {
        var tiles = TileGrid.Empty.WithRectangle(new(0, 0), new(39, 1), 1).With(new(40, 0), 2).With(new(5, 5), 3);
        var outline = new TileShadowOutline();
        outline.Update(new() { Layers = [new() { Tiles = tiles }] }, Blocks());
        var edges = outline.Chunks.SelectMany(chunk => chunk).ToArray();

        // A chunk ends at 32: bottom and top in two parts, the left side, the right side above the slope and the slope with its back.
        Assert.Contains(new SolidEdge(new(0, 0), new(32, 0)), edges);
        Assert.Contains(new SolidEdge(new(32, 0), new(41, 0)), edges);
        Assert.Contains(new SolidEdge(new(32, 2), new(0, 2)), edges);
        Assert.Contains(new SolidEdge(new(0, 2), new(0, 0)), edges);
        Assert.Contains(new SolidEdge(new(41, 1), new(40, 0)), edges);
        Assert.DoesNotContain(edges, edge => edge.A.X == 32 && edge.B.X == 32);
        Assert.Equal(8, edges.Length);

        Assert.True(outline.Contains(new(3.5f, 1.5f)));
        Assert.True(outline.Contains(new(40.8f, 0.2f)));
        Assert.False(outline.Contains(new(40.2f, 0.8f)));
        Assert.False(outline.Contains(new(5.5f, 5.5f)));
    }

    [Fact]
    public void A_changed_tile_changes_the_outline_of_its_chunk_and_of_the_neighbour_it_touches()
    {
        var scene = new Scene();
        scene.CreateLight2D("Lamp", new(32, 3, 0), new() { Radius = 200, CastShadows = true });
        var node = scene.CreateTilemap("Ground", default, new() { Layers = [new() { Tiles = TileGrid.Empty.WithRectangle(new(0, 0), new(31, 0), 1) }] });
        node.Runtime.Tilemap!.Tileset = Blocks();
        node.Components = node.Components! with { ShadowCaster2D = new() { Shape = ShadowCaster2DShape.Tilemap } };
        ShadowCasterPiece[] Pieces() => node.Runtime.ShadowCaster2D!.Pieces(scene);
        Assert.Equal(4, Assert.Single(Pieces()).Edges.Length);
        Assert.Same(Pieces(), Pieces());
        node.Runtime.Tilemap.SetTile(0, new(32, 0), 1);
        Assert.Equal([3, 3], Pieces().Select(piece => piece.Edges.Length));
        node.Transform.Position = new(0, 1, 0);
        Assert.Equal(1, Pieces()[0].Min.Y);
        node.Runtime.Tilemap.SetTile(0, new(32, 0), 0);
        Assert.Equal(4, Assert.Single(Pieces()).Edges.Length);
    }

    [Fact]
    public void Lights_casters_and_glow_survive_a_save()
    {
        var scene = new Scene();
        scene.Rendering.SpriteLighting = SpriteLighting.Lights2DOnly;
        scene.CreateLight2D("Room", new(1, 2, 0), new() { Type = Light2DType.Freeform, Points = [new(0, 0), new(2, 0), new(1, 3)], SortingLayers = ["Default"], Blend = Light2DBlend.Additive });
        var box = Box(scene, default, selfShadow: true);
        scene.CreateSprite("Rune", default, new() { Emission = new(2, 1, 0), EmissionMap = "rune.png", Blend = SpriteBlend.Additive });
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(SpriteLighting.Lights2DOnly, loaded.Rendering.SpriteLighting);
        var light = loaded.Root.Find("Room")!.Components!.Light2D!;
        Assert.Equal((Light2DType.Freeform, Light2DBlend.Additive, new Vector2(1, 3)), (light.Type, light.Blend, light.Points[2]));
        Assert.Equal(["Default"], light.SortingLayers!);
        var caster = loaded.Root.Find("Box")!.Components!.ShadowCaster2D!;
        Assert.Equal((true, ShadowCaster2DShape.Polygon), (caster.SelfShadow, caster.Shape));
        Assert.Equal(box.Components!.ShadowCaster2D!.Points, caster.Points);
        var sprite = loaded.Root.Find("Rune")!.Components!.Sprite!;
        Assert.Equal((new Vector3(2, 1, 0), "rune.png", SpriteBlend.Additive), (sprite.Emission, sprite.EmissionMap, sprite.Blend));
    }

    [Fact]
    public void A_glowing_or_additive_sprite_says_so_to_its_shader()
    {
        var scene = new Scene();
        scene.SortingLayers.Set(["Default", "Front"]);
        using var image = new DynamicTexture(4, 4);
        using var map = new DynamicTexture(4, 4);
        var plain = scene.CreateSprite("Plain", default, new() { Lit = true });
        var glowing = scene.CreateSprite("Glowing", default, new() { Lit = true, Emission = new(3, 2, 1), OrderInLayer = 1 });
        var halo = scene.CreateSprite("Halo", default, new() { Blend = SpriteBlend.Additive, SortingLayer = "Front" });
        foreach (var node in new[] { plain, glowing, halo }) node.Runtime.Sprite!.Texture = image;
        glowing.Runtime.Sprite!.EmissionMap = map;
        var items = new List<SpriteItem>();
        scene.CollectSprites(items);
        var batcher = new SpriteBatcher();
        batcher.Prepare(Flat(), WebSceneRendering.ViewProjection(Flat(), 1), items.ToArray(), [], uint.MaxValue, SpriteSortMode.Depth, [5, 38]);
        Assert.Equal([5, 5, 4096 + 38], batcher.Instances.ToArray().Select(instance => (int)instance.Glow.W));
        Assert.Equal(new Vector4(3, 2, 1, 5), batcher.Instances[1].Glow);
        // The plain sprite shares the batch, since its glow is zero.
        Assert.Equal([map, null], batcher.Batches.Select(batch => batch.Emission));
        Assert.Equal(SpriteBlend.Additive, batcher.Batches[1].Blend);
    }

    [Theory]
    [InlineData("intensity")]
    [InlineData("angle")]
    [InlineData("points")]
    public void The_editor_refuses_a_light_that_cannot_work(string what) => Assert.Throws<ArgumentException>(() => (what switch
    {
        "intensity" => new Light2DSettings { Intensity = -1 },
        "angle" => new Light2DSettings { InnerAngle = 1, OuterAngle = 0.5f },
        _ => new Light2DSettings { Points = [default, Vector2.One] },
    }).Validate());

    [Fact]
    public void The_frames_of_an_animated_sprite_read_the_pixels_once()
    {
        var scene = new Scene();
        scene.CreateLight2D("Lamp", new(-4, 0, 0), new() { Radius = 20 });
        using var atlas = new DynamicTexture(16, 8, Image(16, 8, (x, y) => x < 8 ? y < 4 : x < 12))
        {
            Sprites = new SpriteSheet(16, 8, [new("0", 0, 0, 8, 8), new("1", 8, 0, 8, 8)]),
        };
        var node = scene.CreateSprite("Runner", default, new() { Region = "0", PixelsPerUnit = 8 });
        node.Runtime.Sprite!.Texture = atlas;
        node.Components = node.Components! with { ShadowCaster2D = new() { Tolerance = 0 } };
        Pack(scene);
        var pixels = SpriteOutlines.Of(atlas);
        var first = node.Runtime.ShadowCaster2D!.Outline[0].Order(Comparer<Vector2>.Create((a, b) => (a.X, a.Y).CompareTo((b.X, b.Y)))).ToArray();
        Assert.Equal([new(-0.5f, 0), new(-0.5f, 0.5f), new(0.5f, 0), new(0.5f, 0.5f)], first);

        // The second frame is another outline of the same pixels, and a new stroke on them is read when a frame needs it.
        node.Components = node.Components with { Sprite = node.Components.Sprite! with { Region = "1" } };
        Pack(scene);
        Assert.Equal((-0.5f, 0f), (node.Runtime.ShadowCaster2D.Outline[0].Min(at => at.X), node.Runtime.ShadowCaster2D.Outline[0].Max(at => at.X)));
        Assert.Same(pixels, SpriteOutlines.Of(atlas));
        atlas.SetPixels(new(0, 0, 8, 8), Image(8, 8, (_, _) => true));
        node.Components = node.Components with { Sprite = node.Components.Sprite! with { Region = "0" } };
        Pack(scene);
        Assert.Equal(-0.5f, node.Runtime.ShadowCaster2D.Outline[0].Min(at => at.Y));
    }

    [Fact]
    public void Lights_among_concave_casters_make_no_garbage()
    {
        var scene = new Scene();
        using var texture = new DynamicTexture(24, 8, Image(24, 8, (x, _) => x is < 8 or >= 16));
        for (var index = 0; index < 8; index++)
        {
            scene.CreateLight2D("Lamp", new(index - 4, 2, 0), new() { Radius = 20 });
            var node = scene.CreateSprite("Gate", new(index * 2 - 8, 0, 0), new() { PixelsPerUnit = 8, Lit = true });
            node.Runtime.Sprite!.Texture = texture;
            node.Components = node.Components! with { ShadowCaster2D = new() };
        }
        var frame = new Lights2DFrame();
        scene.CollectLights2D(frame);
        var (camera, packer) = (Flat(), new Light2DPacker());
        var view = WebSceneRendering.ViewProjection(camera, 1);
        Func<Texture, int> layer = _ => 0;
        packer.Prepare(camera, view, frame, uint.MaxValue, layer);
        Assert.True(packer.Edges.Length > 0);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var pass = 0; pass < 10; pass++) packer.Prepare(camera, view, frame, uint.MaxValue, layer);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
