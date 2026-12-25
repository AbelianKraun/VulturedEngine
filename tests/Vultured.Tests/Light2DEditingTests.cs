using System.Numerics;
using System.Text.Json.Nodes;
using Vultured.Editor;

namespace Vultured.Tests;

public class Light2DEditingTests
{
    private static readonly ProjectAssets Assets = new(".");

    [Theory]
    [InlineData("Point", "enabled type color intensity blend radius innerRadius falloff height sortingLayers castShadows shadowSoftness shadowStrength")]
    [InlineData("Spot", "enabled type color intensity blend radius innerRadius falloff innerAngle outerAngle height sortingLayers castShadows shadowSoftness shadowStrength")]
    [InlineData("Global", "enabled type color intensity blend sortingLayers")]
    [InlineData("Freeform", "enabled type color intensity blend radius falloff height points sortingLayers castShadows shadowSoftness shadowStrength")]
    [InlineData("Sprite", "enabled type color intensity blend height cookie region pixelsPerUnit sortingLayers castShadows shadowSoftness shadowStrength")]
    public void The_light_card_shows_what_its_type_uses(string type, string fields)
    {
        var light = ComponentEditing.Find("light2D");
        var node = new Node("Torch");
        light.Set(node, new() { ["type"] = type }, Assets);
        var settings = light.Serialize(light.Get(node)!);

        Assert.Equal(fields.Split(' '), light.Fields.Select(field => field.Name).Where(name => EditorApp.ShowsField(node, light, name, settings)));
    }

    [Fact]
    public void A_refused_light_setting_leaves_the_component_as_it_was()
    {
        var light = ComponentEditing.Find("light2D");
        var node = new Node("Torch");
        light.Set(node, new() { ["radius"] = 3 }, Assets);

        Assert.Throws<ArgumentException>(() => light.Set(node, new() { ["radius"] = -1 }, Assets));
        Assert.Throws<ArgumentException>(() => light.Set(node, new() { ["points"] = new JsonArray(new JsonObject { ["x"] = 1, ["y"] = 1 }) }, Assets));
        Assert.Throws<FileNotFoundException>(() => light.Set(node, new() { ["cookie"] = "gone.png" }, Assets));

        Assert.Equal(3, node.Components!.Light2D!.Radius);
    }

    [Fact]
    public void A_new_caster_takes_the_outline_of_what_its_node_draws()
    {
        var caster = ComponentEditing.Find("shadowCaster2D");
        var sprite = new Node("Statue") { Components = new() { Sprite = new() } };
        var map = new Node("Level") { Components = new() { Tilemap = new() } };
        var bare = new Node("Wall");
        foreach (var node in new[] { sprite, map, bare }) ComponentEditing.AddDefault(node, caster, Assets);

        Assert.Equal([ShadowCaster2DShape.Sprite, ShadowCaster2DShape.Tilemap, ShadowCaster2DShape.Polygon],
            new[] { sprite, map, bare }.Select(node => node.Components!.ShadowCaster2D!.Shape));
        Assert.NotNull(Light2DEditing.Missing(bare, new() { Shape = ShadowCaster2DShape.Sprite }));
        Assert.Null(Light2DEditing.Missing(bare, bare.Components!.ShadowCaster2D!));
    }

    [Fact]
    public void Dragging_a_corner_moves_it_and_dragging_an_edge_adds_one()
    {
        Vector2[] square = [new(0, 0), new(10, 0), new(10, 10), new(0, 10)];

        Assert.Equal((2, false), Light2DEditing.Pick(square, new(9, 9), 3));
        Assert.Null(Light2DEditing.Pick(square, new(5, 5), 3));
        Assert.Equal([new(0, 0), new(10, 0), new(12, 11), new(0, 10)], Light2DEditing.Drag(square, (2, false), new(12, 11)));

        var edge = Light2DEditing.Pick(square, new(0.5f, 5), 3);
        Assert.Equal((4, true), edge);
        var wider = Light2DEditing.Drag(square, edge!.Value, new(-4, 5));
        Assert.Equal([.. square, new(-4, 5)], wider);
        Assert.Equal(square, Light2DEditing.Without(wider, 4));
        Assert.Equal(new(10, 10), square[2]);
    }

    [Fact]
    public void Ticking_layers_names_them_and_ticking_the_last_one_means_all()
    {
        string[] all = ["Back", "Default", "Front"];

        var two = Light2DEditing.Toggle(null, all, "Default");
        Assert.Equal(["Back", "Front"], two!);
        Assert.Null(Light2DEditing.Toggle(two, all, "Default"));
        // A layer the project no longer has stays until it is cleared.
        Assert.Equal(["Front", "Gone"], Light2DEditing.Toggle(["Gone"], all, "Front")!);
        Assert.Empty(Light2DEditing.Toggle(["Gone"], all, "Gone")!);
    }

    [Fact]
    public void A_traced_outline_becomes_a_polygon_that_casts_the_same_shadow()
    {
        var pixels = new byte[8 * 8 * 4];
        for (var i = 0; i < 64; i++) pixels[i * 4 + 3] = i % 8 >= 2 && i % 8 < 6 ? byte.MaxValue : (byte)0;
        using var image = new DynamicTexture(8, 8, pixels);
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Post") { Components = new() { Sprite = new() { PixelsPerUnit = 8 }, ShadowCaster2D = new() } });
        node.Runtime.Sprite!.Texture = image;
        var caster = node.Runtime.ShadowCaster2D!;
        var traced = Assert.Single(caster.Pieces(scene));

        node.Components = node.Components! with { ShadowCaster2D = Light2DEditing.ToPolygon(caster) };
        var drawn = Assert.Single(caster.Pieces(scene));

        Assert.Equal((new Vector2(-0.25f, -0.5f), new Vector2(0.25f, 0.5f)), (traced.Min, traced.Max));
        Assert.Equal((traced.Min, traced.Max, traced.Edges.Length), (drawn.Min, drawn.Max, drawn.Edges.Length));
    }

    [Fact]
    public void An_outline_with_too_many_corners_says_how_to_get_fewer()
    {
        // A comb with a hundred teeth, and a small square beside it that would fit.
        var pixels = new byte[256 * 16 * 4];
        for (var i = 0; i < 256 * 16; i++)
            if ((i % 256, i / 256) is var (x, y) && (x < 200 && (y >= 8 || x % 2 == 0) || x is >= 220 and < 224 && y < 4)) pixels[i * 4 + 3] = byte.MaxValue;
        using var image = new DynamicTexture(256, 16, pixels);
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Comb") { Components = new() { Sprite = new(), ShadowCaster2D = new() { Tolerance = 0 } } });
        node.Runtime.Sprite!.Texture = image;
        var caster = node.Runtime.ShadowCaster2D!;
        _ = caster.Pieces(scene).Count();
        Assert.Contains("Tolerance", Assert.Throws<InvalidOperationException>(() => Light2DEditing.ToPolygon(caster)).Message);
    }

    [Fact]
    public void Adding_a_2D_light_object_places_it_in_the_plane_of_the_sprites()
    {
        var scene = new Scene();
        var spot = SceneEditing.Add(scene, null, "2D spot light", null);
        Assert.Equal((Light2DType.Spot, Vector3.Zero), (spot.Components!.Light2D!.Type, spot.Transform.Position));
    }
}
