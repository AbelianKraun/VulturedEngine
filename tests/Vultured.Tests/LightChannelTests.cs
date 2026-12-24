using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;

namespace Vultured.Tests;

public class LightChannelTests
{
    [Fact]
    public void A_renderer_follows_its_node_layers_until_it_has_channels_of_its_own()
    {
        using var stage = new ForceStage();
        var node = stage.Add("Box", new() { MeshRenderer = new() { Mesh = "builtin:Cube" } });
        Assert.Equal(node.LayerMask, LightChannels.Of(node));
        node.LayerMask = 4;
        Assert.Equal(4u, LightChannels.Of(node));
        var lamp = stage.Add("Lamp", new() { PointLight = new() });
        var script = stage.App.AddBehaviour<Split>(node);
        script.Apart(lamp);
        Assert.Equal(1u << 8, LightChannels.Of(node));

        var gathered = new LightGather();
        gathered.Add(stage.Scene, sun: true);
        Assert.Equal((1u << 8, 1u << 9), (gathered.Points[0].Channels, gathered.Points[0].ShadowChannels));
        var gpu = LightPacking.Point(gathered.Points[0], -1);
        Assert.Equal((1u << 8, 1u << 9), (gpu.Channels, gpu.ShadowChannels));

        script.Together(lamp);
        Assert.Equal(4u, LightChannels.Of(node));
        Assert.Equal(LightChannels.All, stage.App.GetLight(lamp)!.Channels);
    }

    private sealed class Split : Behaviour
    {
        public void Apart(Node lamp)
        {
            Node.MeshRenderer!.LightChannels = 1u << 8;
            (App.GetLight(lamp)!.Channels, App.GetLight(lamp)!.ShadowChannels) = (1u << 8, 1u << 9);
        }

        public void Together(Node lamp)
        {
            Node.MeshRenderer!.LightChannels = null;
            (App.GetLight(lamp)!.Channels, App.GetLight(lamp)!.ShadowChannels) = (LightChannels.All, LightChannels.All);
        }
    }

    [Fact]
    public void Every_kind_of_light_and_the_fog_keep_their_channels_in_a_scene_file()
    {
        var scene = new Scene();
        scene.Root.Add(new Node("Sun") { Components = new() { DirectionalLight = new() { Channels = 1, ShadowChannels = 2 } } });
        scene.Root.Add(new Node("Point") { Components = new() { PointLight = new() { Channels = 3, ShadowChannels = 4, Profile = "builtin:ShadedBulb" } } });
        scene.Root.Add(new Node("Spot") { Components = new() { SpotLight = new() { Channels = 5, ShadowChannels = 6, UseProfileIntensity = true } } });
        scene.Root.Add(new Node("Area") { Components = new() { AreaLight = new() { Channels = 7, ShadowChannels = 8 } } });
        scene.Root.Add(new Node("Mesh") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube", LightChannels = 9 } } });
        scene.Rendering.Fog.LightChannels = 10;
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(scene.Root.Children.Select(node => node.Components), loaded.Root.Children.Select(node => node.Components));
        Assert.Equal(10u, loaded.Rendering.Fog.LightChannels);
    }

    [Fact]
    public void A_scene_saved_before_channels_lights_everything()
    {
        var scene = new Scene();
        scene.Root.Add(new Node("Sun") { Components = new() { DirectionalLight = new() } });
        scene.Root.Add(new Node("Point") { Components = new() { PointLight = new() } });
        scene.Root.Add(new Node("Mesh") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" } } });
        var json = JsonNode.Parse(SceneSerializer.Save(scene))!;
        Strip(json);
        var text = json.ToJsonString();
        Assert.DoesNotContain("hannels", text);
        var loaded = SceneSerializer.Load(text, _ => null, _ => null);
        Assert.Equal(LightChannels.All, loaded.Root.Children[0].Components!.DirectionalLight!.Channels);
        Assert.Equal(LightChannels.All, loaded.Root.Children[1].Components!.PointLight!.ShadowChannels);
        Assert.Null(loaded.Root.Children[1].Components!.PointLight!.Profile);
        Assert.Null(loaded.Root.Children[2].Components!.MeshRenderer!.LightChannels);
        Assert.Equal(LightChannels.Default, loaded.Rendering.Fog.LightChannels);

        static void Strip(JsonNode? node)
        {
            if (node is JsonArray array) foreach (var item in array) Strip(item);
            if (node is not JsonObject obj) return;
            foreach (var name in obj.Select(entry => entry.Key).ToArray())
                if (name.Contains("channels", StringComparison.OrdinalIgnoreCase) || name.Contains("profile", StringComparison.OrdinalIgnoreCase)) obj.Remove(name);
                else Strip(obj[name]);
        }
    }

    [Fact]
    public void A_baked_light_shines_only_on_its_channels_and_only_the_casters_it_names_shade_it()
    {
        var settings = new LightmapBakeSettings(32, 1, 1);
        var floor = Quad(1, 0) with { LightChannels = 1 };
        var roof = Quad(1, 0.5f) with { LightChannels = 2 };
        var dark = Lighting.Default with { SkyZenith = default, SkyHorizon = default, GroundColor = default, CloudCoverage = 0 };
        var sun = new DirectionalLight(-Vector3.UnitY, new(8));
        float Brightest(DirectionalLight light, params BakeMesh[] meshes) => Peak(new([], meshes, dark, light, [], [], []));

        Assert.True(Brightest(sun, floor) > 2);
        Assert.Equal(0, Brightest(sun with { Channels = 2 }, floor));
        // Only the floor takes the light, so what is left under the roof tells whether the roof shades it.
        Assert.True(Brightest(sun with { Channels = 1 }, floor, roof) < 0.5f);
        Assert.True(Brightest(sun with { Channels = 1, ShadowChannels = 1 }, floor, roof) > 2);

        // A profile that shines away from the floor leaves it dark; one that shines at it does not.
        var lamp = new PointLight(new(0, 0.4f, 0), new(4), 5) { Profile = LightProfile.Create([0, 80, 90], [0], [1, 1, 0]) };
        float Lamp(Vector3 direction) => Peak(new([], [floor], dark, DirectionalLight.None, [lamp with { ProfileDirection = direction }], [], []));
        Assert.True(Lamp(-Vector3.UnitY) > 2);
        Assert.Equal(0, Lamp(Vector3.UnitY));

        float Peak(BakeGeometry geometry) => LightmapBaker.Bake(geometry, settings).RgbaHalf
            .Where((_, index) => index % 4 < 3).Max(value => (float)BitConverter.UInt16BitsToHalf(value));

        static BakeMesh Quad(float half, float height)
        {
            Vertex[] vertices =
            [
                new(new(-half, height, -half), Vector3.UnitY, default, default), new(new(-half, height, half), Vector3.UnitY, default, default),
                new(new(half, height, half), Vector3.UnitY, default, default), new(new(half, height, -half), Vector3.UnitY, default, default),
            ];
            return new(Guid.NewGuid(), Matrix4x4.Identity, vertices, [0, 1, 2, 0, 2, 3],
                [new(0, 0), new(0, 1), new(1, 1), new(1, 0)], Vector3.One, Vector3.Zero, false, 0);
        }
    }

    [Fact]
    public void The_inspector_names_the_channels_and_shows_the_profile_intensity_beside_a_profile()
    {
        var type = ComponentEditing.Find("spotLight");
        var node = new Node("Spot") { Components = new() { SpotLight = new() } };
        Assert.Equal("Light channels", ComponentEditing.FieldLabel(type, "channels"));
        Assert.Equal("Casts shadows from", ComponentEditing.FieldLabel(type, "shadowChannels"));
        Assert.False(Shows("useProfileIntensity"));
        Assert.False(Shows("shadowChannels"));
        node.Components = new() { SpotLight = new() { Profile = "builtin:NarrowSpot", CastShadows = true } };
        Assert.True(Shows("useProfileIntensity"));
        Assert.True(Shows("shadowChannels"));
        Assert.Contains("\"integer\"", JsonSerializer.Serialize(ComponentEditing.Find("meshRenderer").Fields.Single(field => field.Name == "lightChannels").Describe()));

        bool Shows(string field) => EditorApp.ShowsField(node, type, field, type.Serialize(type.Get(node)!));
    }
}
