using System.Numerics;

namespace Vultured.Tests;

/// <summary>The Sprite component changed by behaviours, and what the desktop and web passes receive for it.</summary>
public sealed class SpriteTests : IDisposable
{
    private readonly DynamicTexture _atlas = new(64, 32)
    {
        Sprites = new SpriteSheet(64, 32,
        [
            new("walk/0", 0, 0, 16, 32) { Pivot = new(0.5f, 0) },
            new("walk/1", 16, 0, 16, 32) { Pivot = new(0.5f, 0) },
            new("panel", 32, 0, 32, 32) { Borders = new(4, 8, 4, 8) },
        ]),
    };
    private readonly DynamicTexture _other = new(16, 16);

    public void Dispose()
    {
        _atlas.Dispose();
        _other.Dispose();
    }

    private sealed class Script(Action<Script> start, Action<Script>? update = null) : Behaviour
    {
        public Scene World => Scene;
        public AppServices Services => App;
        public override void Start() => start(this);
        public override void Update(Time time) => update?.Invoke(this);
    }

    private static Camera Flat()
    {
        var camera = new Camera { Projection = ProjectionMode.Orthographic, OrthographicSize = 10, Position = new(0, 0, 20), Far = 100 };
        camera.LookAt(Vector3.Zero);
        return camera;
    }

    private static SpriteBatcher Pack(Scene scene, out int visible, uint layers = uint.MaxValue, Camera? camera = null)
    {
        var items = new List<SpriteItem>();
        scene.CollectSprites(items);
        camera ??= Flat();
        var batcher = new SpriteBatcher();
        visible = batcher.Prepare(camera, WebSceneRendering.ViewProjection(camera, 1), items.ToArray(), layers, scene.Rendering.SpriteSort);
        return batcher;
    }

    private Node Add(Scene scene, string name, Vector3 position, SpriteSettings settings, Texture? texture = null)
    {
        var node = scene.CreateSprite(name, position, settings);
        node.Runtime.Sprite!.Texture = texture ?? _atlas;
        return node;
    }

    [Fact]
    public void An_image_that_does_not_import_leaves_the_sprite_empty_and_the_game_running()
    {
        var scene = new Scene();
        var tries = new List<string>();
        Func<string, bool, Texture?> resolve = (key, normal) =>
        {
            tries.Add(key);
            return key.StartsWith("broken") ? throw new InvalidDataException("The folder has no images.") : normal ? _other : _atlas;
        };
        var node = scene.CreateSprite("Hero", default, new() { Texture = "broken.atlas", NormalMap = "broken-normal.png", Lit = true });
        var sprite = node.Runtime.Sprite!;
        var warnings = new List<string>();
        void Listen(LogLevel level, string message, LogContext context) { if (context.Node == node) warnings.Add(message); }
        Log.Traced += Listen;
        try
        {
            for (var frame = 0; frame < 3; frame++) Assert.False(sprite.Refresh(resolve));
        }
        finally { Log.Traced -= Listen; }
        Assert.Equal(["broken.atlas", "broken-normal.png"], tries);
        Assert.Contains(warnings, message => message.Contains("The folder has no images."));
        Assert.Equal(2, warnings.Count);

        sprite.Settings = sprite.Settings with { Texture = "good.png", NormalMap = "good-normal.png" };
        Assert.True(sprite.Refresh(resolve));
        Assert.Equal((_atlas, _other), (sprite.DrawnTexture, sprite.DrawnNormal));
    }

    [Fact]
    public void Clearing_a_scene_keeps_the_projects_sorting_layers()
    {
        var layers = new SortingLayers(["Back", "Default"]);
        var scene = new Scene { SortingLayers = layers };
        scene.Clear();
        Assert.Same(layers, scene.SortingLayers);
    }

    /// <summary>The red tint each sprite was given, in draw order.</summary>
    private static float[] Order(Scene scene, Camera? camera = null) => [.. Pack(scene, out _, camera: camera).Instances.ToArray().Select(item => item.Color.X)];

    private static Vector4 Red(float value) => new(value, 1, 1, 1);

    [Fact]
    public void A_behaviour_creates_changes_and_removes_a_sprite()
    {
        var scene = new Scene();
        var app = new AppServices(null!, scene, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);
        using var session = new ScriptSession(scene, null!, app, null);
        var frame = 0;
        Node node = null!;
        session.Add(scene.Root, new Script(
            script =>
            {
                node = script.World.CreateSprite("Hero", new(1, 2, 0), new() { Region = "walk/0", PixelsPerUnit = 16 });
                script.Services.GetSprite(node)!.Texture = _atlas;
            },
            script =>
            {
                frame++;
                if (frame == 2) script.Services.GetSprite(node)!.Region = "walk/1";
                if (frame == 3) script.Services.GetSprite(node)!.Settings = script.Services.GetSprite(node)!.Settings with { FlipX = true, Tint = new(1, 0, 0, 0.5f) };
                if (frame == 4) node.Components = node.Components! with { Sprite = null };
            }));

        session.Update(new Time());
        var first = Pack(scene, out var visible).Instances[0];
        Assert.Equal(1, visible);
        // 16x32 pixels at 16 per unit, standing on the node.
        Assert.Equal(new Vector3(0.5f, 2, 0), first.Origin.AsVector3());
        Assert.Equal((new Vector3(1, 0, 0), new Vector3(0, 2, 0)), (first.AxisX.AsVector3(), first.AxisY.AsVector3()));
        Assert.Equal(new Vector4(0, 1, 0.25f, 0), first.Uv);
        Assert.Equal(new Vector2(1, 2), app.GetSprite(node)!.Size);

        session.Update(new Time());
        Assert.Equal(new Vector4(0.25f, 1, 0.5f, 0), Pack(scene, out _).Instances[0].Uv);

        session.Update(new Time());
        var flipped = Pack(scene, out _).Instances[0];
        Assert.Equal((new Vector3(1.5f, 2, 0), new Vector3(-1, 0, 0)), (flipped.Origin.AsVector3(), flipped.AxisX.AsVector3()));
        Assert.Equal(new Vector4(1, 0, 0, 0.5f), flipped.Color);

        session.Update(new Time());
        Assert.Empty(Pack(scene, out visible).Batches);
        Assert.Equal(0, visible);
        Assert.Null(app.GetSprite(node));
    }

    [Fact]
    public void Sprites_sort_by_layer_then_order_then_depth()
    {
        var scene = new Scene { SortingLayers = new(["Back", "Default", "Front"]) };
        Add(scene, "Near", new(0, 0, 5), new() { Tint = Red(4) });
        Add(scene, "Far", new(0, 0, -5), new() { Tint = Red(3) });
        Add(scene, "Raised", new(0, 0, -9), new() { Tint = Red(5), OrderInLayer = 1 });
        Add(scene, "Lowered", new(0, 0, 9), new() { Tint = Red(2), OrderInLayer = -1 });
        Add(scene, "Front", new(0, 0, -9), new() { Tint = Red(6), SortingLayer = "Front", OrderInLayer = short.MinValue });
        Add(scene, "Back", new(0, 0, 9), new() { Tint = Red(1), SortingLayer = "Back", OrderInLayer = short.MaxValue });
        Assert.Equal([1f, 2, 3, 4, 5, 6], Order(scene));

        // Without the Front layer its sprites sort with Default.
        scene.SortingLayers.Remove("Front");
        Assert.Equal([1f, 6, 2, 3, 4, 5], Order(scene));
        scene.SortingLayers.Move("Back", 1);
        Assert.Equal([6f, 2, 3, 4, 5, 1], Order(scene));
    }

    [Fact]
    public void A_script_sorts_a_top_down_scene_by_height()
    {
        var scene = new Scene();
        Add(scene, "Low", new(0, -2, -5), new() { Tint = Red(3) });
        Add(scene, "High", new(0, 2, 5), new() { Tint = Red(1) });
        Add(scene, "Middle", new(0, 0, 0), new() { Tint = Red(2) });
        Assert.Equal([3f, 2, 1], Order(scene));
        using var session = new ScriptSession(scene, null!, null!, null);
        session.Add(scene.Root, new Script(script => script.World.Rendering.SpriteSort = SpriteSortMode.Y));
        session.Update(new Time());
        Assert.Equal([1f, 2, 3], Order(scene));

        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(SpriteSortMode.Y, loaded.Rendering.SpriteSort);
        Assert.DoesNotContain("spriteSort", SceneSerializer.Save(new Scene()), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Equal_sprites_keep_the_order_of_the_scene_tree()
    {
        var scene = new Scene();
        for (var i = 0; i < 300; i++) Add(scene, $"Sprite {i}", new(i % 7 * 0.1f, 0, 0), new() { Tint = Red(i) });
        Assert.Equal(Enumerable.Range(0, 300).Select(i => (float)i), Order(scene));
    }

    [Fact]
    public void Sprites_that_share_textures_and_lighting_draw_in_one_call()
    {
        var scene = new Scene();
        for (var i = 0; i < 10_000; i++) Add(scene, $"Sprite {i}", new(i % 100 * 0.05f, i / 100 * 0.05f, 0), new() { Region = i % 2 == 0 ? "walk/0" : "walk/1" });
        var batch = Assert.Single(Pack(scene, out var visible).Batches);
        Assert.Equal((10_000, 10_000), (visible, batch.Count));
        Assert.Same(_atlas, batch.Texture);

        // A change of texture or lighting in the middle of the order splits the run.
        Add(scene, "Other", Vector3.Zero, new() { OrderInLayer = 1 }, _other);
        Add(scene, "Lit", Vector3.Zero, new() { OrderInLayer = 2, Lit = true });
        Add(scene, "Lit too", Vector3.Zero, new() { OrderInLayer = 3, Lit = true });
        Assert.Equal([10_000, 1, 2], Pack(scene, out _).Batches.Select(item => item.Count));
    }

    [Fact]
    public void Sprites_out_of_view_hidden_or_on_other_layers_are_left_out()
    {
        var scene = new Scene();
        Add(scene, "Shown", Vector3.Zero, new());
        Add(scene, "Away", new(50, 0, 0), new());
        Add(scene, "Transparent", Vector3.Zero, new() { Tint = new(1, 1, 1, 0) });
        Add(scene, "Disabled", Vector3.Zero, new() { Enabled = false });
        Add(scene, "Hidden", Vector3.Zero, new()).Visible = false;
        Pack(scene, out var visible);
        Assert.Equal(1, visible);
        Pack(scene, out visible, layers: 0);
        Assert.Equal(0, visible);
    }

    [Fact]
    public void A_sliced_sprite_keeps_its_corners_and_a_tiled_one_repeats()
    {
        var scene = new Scene();
        var node = Add(scene, "Panel", Vector3.Zero, new() { Region = "panel", PixelsPerUnit = 16, Mode = SpriteDrawMode.Sliced, Size = new(6, 4) });
        var pieces = Pack(scene, out _).Instances.ToArray();
        Assert.Equal(9, pieces.Length);
        // The first piece is the lower left corner: 4x8 pixels, from the bottom of the region.
        Assert.Equal(new Vector3(-3, -2, 0), pieces[0].Origin.AsVector3());
        Assert.Equal((0.25f, 0.5f), (pieces[0].AxisX.X, pieces[0].AxisY.Y));
        Assert.Equal(new Vector4(0.5f, 1, 36 / 64f, 24 / 32f), pieces[0].Uv);
        Assert.Equal((5.5f, 3f), (pieces[4].AxisX.X, pieces[4].AxisY.Y));
        Assert.All(pieces, piece => Assert.Equal((1f, 1f), (piece.AxisX.W, piece.AxisY.W)));

        var sprite = node.Runtime.Sprite!;
        sprite.Settings = sprite.Settings with { Mode = SpriteDrawMode.Tiled };
        pieces = Pack(scene, out _).Instances.ToArray();
        // The centre is 24x16 pixels, 1.5x1 units.
        Assert.Equal((5.5f / 1.5f, 3f), (pieces[4].AxisX.W, pieces[4].AxisY.W));
        Assert.Equal((1f, 1f), (pieces[0].AxisX.W, pieces[0].AxisY.W));

        sprite.Settings = sprite.Settings with { Borders = Vector4.Zero };
        var whole = Assert.Single(Pack(scene, out _).Instances.ToArray());
        Assert.Equal((3f, 2f), (whole.AxisX.W, whole.AxisY.W));
    }

    [Fact]
    public void Samples_stay_half_a_texel_inside_the_region()
    {
        var scene = new Scene();
        Add(scene, "Hero", Vector3.Zero, new() { Region = "walk/1" });
        Assert.Equal(new Vector4(16.5f / 64, 0.5f / 32, 31.5f / 64, 31.5f / 32), Pack(scene, out _).Instances[0].Clamp);
    }

    [Fact]
    public void A_scene_file_keeps_every_sprite_setting()
    {
        var settings = new SpriteSettings
        {
            Texture = "hero.atlas", Region = "walk/0", NormalMap = "hero_n.atlas", Tint = new(1, 0.5f, 0.25f, 0.75f), FlipX = true, FlipY = true,
            Pivot = new(0.25f, 0), PixelsPerUnit = 16, SortingLayer = "Front", OrderInLayer = -3, Lit = true, NormalStrength = 0.5f,
            Mode = SpriteDrawMode.Tiled, Size = new(3, 4), Borders = new(1, 2, 3, 4),
        };
        var scene = new Scene();
        scene.CreateSprite("Hero", Vector3.Zero, settings);
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(settings, Assert.Single(loaded.Root.Children).Components!.Sprite);
    }

    [Fact]
    public void Invalid_settings_and_layers_are_refused()
    {
        foreach (var settings in (SpriteSettings[])[new() { PixelsPerUnit = 0 }, new() { Size = new(-1, 0) }, new() { Borders = new(-1, 0, 0, 0) },
            new() { SortingLayer = "" }, new() { Mode = (SpriteDrawMode)7 }, new() { Tint = new(1, 1, 1, 2) }])
            Assert.Throws<ArgumentException>(settings.Validate);
        var layers = new SortingLayers();
        layers.Add("Front");
        layers.Add("Back", 0);
        Assert.Equal(["Back", "Default", "Front"], layers.Names);
        Assert.Throws<ArgumentException>(() => layers.Add("Front"));
        Assert.Throws<ArgumentException>(() => layers.Remove(SortingLayers.Default));
        Assert.Throws<ArgumentException>(() => layers.Set(["Front"]));
        Assert.False(layers.Remove("Nothing"));
        Assert.Equal(1, layers.IndexOf("Nothing"));
    }
}
