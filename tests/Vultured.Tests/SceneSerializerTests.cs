using System.Numerics;
using System.Text.Json;

namespace Vultured.Tests;

public class SceneSerializerTests
{
    private static Scene Load(string json) => SceneSerializer.Load(json, _ => null, _ => null);

    [Fact]
    public void Trail_component_round_trips_settings_without_transient_samples()
    {
        var scene = new Scene();
        var settings = new TrailSettings
        {
            MinDistance = 0.25f, MaxAge = 1.5f, MaxPoints = 40, MaxLength = 6, Width = 0.35f,
            WidthKeys = [new(0, 0.4f), new(1, 1.1f)],
            StartColor = new(0.5f, 1.5f, 3, 0.8f), EndColor = new(0.2f, 0.1f, 1, 0),
            Orientation = Vultured.Splines.TrailOrientation.FixedUp, Up = Vector3.UnitZ,
            Blend = ParticleBlend.Additive, Texture = "Textures/ribbon.png", MetersPerV = 1.75f,
            CornerSubdivisions = 3, CornerAngle = 0.52f, SoftnessDistance = 0.2f,
        };
        scene.Root.Add(new Node("Ribbon") { Components = new NodeComponents { Trail = settings } });
        scene.Trails.Add(new Vultured.Splines.TrailEmitter());
        var loaded = Load(SceneSerializer.Save(scene));

        var trail = Assert.Single(loaded.Root.Children).Components!.Trail!;
        Assert.Equal(settings.WidthKeys, trail.WidthKeys);
        Assert.Equal(settings, trail with { WidthKeys = settings.WidthKeys });
        Assert.Empty(loaded.Trails);
    }

    [Fact]
    public void Body_collider_pose_round_trips_and_older_files_default_to_identity()
    {
        var scene = new Scene();
        var body = new BodySettings
        {
            Shape = BodyShape.ConvexMesh,
            Offset = new(1, -2, 3),
            OffsetRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.6f),
        };
        scene.Root.Add(new Node("Collider") { Components = new NodeComponents { Body = body } });
        var json = SceneSerializer.Save(scene);
        Assert.Equal(body, Load(json).Root.Children[0].Components!.Body);

        var legacy = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        var legacyBody = legacy["root"]!["children"]![0]!["components"]!["body"]!.AsObject();
        legacyBody.Remove("offset");
        legacyBody.Remove("offsetRotation");
        Assert.Equal(body with { Offset = Vector3.Zero, OffsetRotation = Quaternion.Identity },
            Load(legacy.ToJsonString()).Root.Children[0].Components!.Body);
    }

    [Fact]
    public void Round_trip_preserves_hierarchy_camera_lighting_and_keys()
    {
        var scene = new Scene();
        scene.Root.Name = "World";
        var parent = scene.Root.Add(new Node("parent") { Components = new() { MeshRenderer = new() { Mesh = "cube", Material = "red" } } });
        parent.Behaviours.Add("Scripts.Rotate");
        parent.Transform.Position = new Vector3(1, 2, 3);
        parent.Transform.Rotation = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.3f, 0.2f, 0.1f));
        parent.Transform.Scale = new Vector3(2, 3, 4);
        var child = parent.Add(new Node("child") { Visible = false, Components = new() { MeshRenderer = new() { Mesh = "sphere" } }, LayerMask = 4 });
        child.Transform.Position = new Vector3(-1, 0, 0.5f);
        var camera = scene.CreateCamera("Main Camera", new Vector3(4, 5, 6), Vector3.Zero, new CameraSettings
        {
            Main = true, Projection = ProjectionMode.Orthographic, OrthographicSize = 9, FieldOfView = 1.1f, Near = 0.2f, Far = 250f,
            Viewport = new(0, 0, 0.5f, 1),
        });
        scene.MainCamera.Yaw = 0.7f;
        scene.MainCamera.Pitch = -0.3f;
        scene.Lighting = Lighting.Default with { CloudCoverage = 0.25f };
        scene.CreateSun(new Vector3(0.2f, -1, 0.3f), new DirectionalLightSettings { Color = new(1, 2, 3), Intensity = 2 });
        scene.CreatePointLight("Lamp", new Vector3(1, 1, 1), new PointLightSettings
        {
            Color = new(0.5f, 0.6f, 0.7f), Range = 7f, CastShadows = true, ShadowResolution = PointShadowResolution.High, ShadowBias = 1.75f,
            ShadowNormalBias = 0.5f, ShadowSoftness = 0.2f, ShadowNearPlane = 0.3f,
        });
        scene.CreateSpotLight("Spot", new Vector3(0, 4, 1), new Vector3(0, -1, 0.25f), new SpotLightSettings
        {
            Color = new(9, 8, 7), Intensity = 3, Range = 12f, InnerAngle = 0.2f, OuterAngle = 0.5f, Cookie = "gobo.png",
            CastShadows = true, ShadowResolution = PointShadowResolution.Low, ShadowBias = 1.5f, ShadowNormalBias = 2, ShadowSoftness = 0.4f, ShadowNearPlane = 0.1f,
        });
        scene.CreateAreaLight("Panel", new Vector3(0, 2, 0), Quaternion.CreateFromYawPitchRoll(0.4f, 0, 0), new AreaLightSettings
        {
            Size = new(2, 0.5f), TwoSided = true, Image = "screen.png",
            CastShadows = true, ShadowResolution = PointShadowResolution.High, ShadowBias = 0.5f, ShadowNormalBias = 3, ShadowSoftness = 0.7f, ShadowNearPlane = 0.2f,
        });

        var loaded = Load(SceneSerializer.Save(scene));

        Assert.Equal("World", loaded.Root.Name);
        Assert.Equal(["parent", "Main Camera", "Sun", "Lamp", "Spot", "Panel"], loaded.Root.Children.Select(node => node.Name));
        var p = loaded.Root.Children[0];
        Assert.Equal(parent.Id, p.Id);
        Assert.Equal(parent.Behaviours, p.Behaviours);
        Assert.Equal(parent.Transform.Position, p.Transform.Position);
        Assert.Equal(parent.Transform.Rotation, p.Transform.Rotation);
        Assert.Equal(parent.Transform.Scale, p.Transform.Scale);
        Assert.True(p.Visible);
        Assert.Equal(1u, p.LayerMask);
        Assert.Equal(new MeshRendererSettings { Mesh = "cube", Material = "red" }, p.Components!.MeshRenderer);
        var c = Assert.Single(p.Children);
        Assert.Equal("child", c.Name);
        Assert.False(c.Visible);
        Assert.Equal(4u, c.LayerMask);
        Assert.Equal(new MeshRendererSettings { Mesh = "sphere" }, c.Components!.MeshRenderer);
        Assert.Equal(child.Transform.Position, c.Transform.Position);
        Assert.Same(p, c.Parent);

        Assert.Equal(camera.Id, loaded.MainCameraNode!.Id);
        Assert.Equal(scene.MainCamera.Position, loaded.MainCamera.Position);
        Assert.Equal(scene.MainCamera.Yaw, loaded.MainCamera.Yaw, 5);
        Assert.Equal(scene.MainCamera.Pitch, loaded.MainCamera.Pitch, 5);
        Assert.Equal(1.1f, loaded.MainCamera.FieldOfView);
        Assert.Equal(0.2f, loaded.MainCamera.Near);
        Assert.Equal(250f, loaded.MainCamera.Far);
        Assert.Equal(ProjectionMode.Orthographic, loaded.MainCamera.Projection);
        Assert.Equal(9, loaded.MainCamera.OrthographicSize);
        Assert.Equal(new ViewportRect(0, 0, 0.5f, 1), loaded.MainCamera.Viewport);
        Assert.Equal(scene.Lighting, loaded.Lighting);
        for (var i = 1; i < scene.Root.Children.Count; i++)
        {
            Assert.Equal(scene.Root.Children[i].Components, loaded.Root.Children[i].Components);
            Assert.Equal(scene.Root.Children[i].Transform.Rotation, loaded.Root.Children[i].Transform.Rotation);
        }
        Assert.Equal("Sun", loaded.SunNode!.Name);
    }

    [Fact]
    public void Point_lights_saved_without_shadow_fields_use_the_defaults()
    {
        var scene = new Scene();
        scene.CreatePointLight("Lamp", Vector3.One, new PointLightSettings());
        var root = System.Text.Json.Nodes.JsonNode.Parse(SceneSerializer.Save(scene))!;
        var light = root["root"]!["children"]![0]!["components"]!["pointLight"]!.AsObject();
        light.Remove("castShadows");
        light.Remove("shadowResolution");
        light.Remove("shadowBias");

        var loaded = Load(root.ToJsonString()).Root.Children[0].Components!.PointLight!;
        Assert.False(loaded.CastShadows);
        Assert.Equal(PointShadowResolution.Medium, loaded.ShadowResolution);
        Assert.Equal(1f, loaded.ShadowBias);
    }

    [Fact]
    public void Loaded_world_matrices_match_the_saved_scene()
    {
        var scene = new Scene();
        var parent = scene.Root.Add(new Node("parent"));
        parent.Transform.Position = new Vector3(5, 0, 0);
        parent.Transform.Scale = new Vector3(2);
        parent.Add(new Node("child")).Transform.Position = new Vector3(1, 1, 0);

        var loaded = Load(SceneSerializer.Save(scene));

        Assert.Equal(scene.Root.Find("child")!.WorldMatrix, loaded.Root.Find("child")!.WorldMatrix);
    }

    [Fact]
    public void Authoring_components_and_scene_settings_survive_a_cpu_round_trip()
    {
        var scene = new Scene
        {
            LightUiTheme = true,
            Fluids = new FluidSceneSettings { Iterations = 6, Gravity = new Vector3(0, -4, 0), SmoothingRadius = 4.5f, SmoothingIterations = 3 },
            Landscape = new LandscapeSettings
            {
                Size = 24,
                Brushes = [new LandscapeBrush(2, new Vector2(1, 3), 2f, 0.6f, 0.75f)],
            },
        };
        var owner = scene.Root.Add(new Node("Object")
        {
            Components = new NodeComponents
            {
                Particles = new ParticleSettings
                {
                    Gravity = new Vector3(1, 2, 3), Blend = ParticleBlend.Additive, Shape = EmitterShape.Fan, FanAngle = 0.6f,
                    FanThickness = 0.04f, FanAxis = new Vector3(0, 1, 0), VelocityStretch = 0.02f, MaxStretch = 0.4f,
                },
                Body = new BodySettings { BoxSize = new Vector3(1, 0.5f, 2), Motion = BodyMotion.Kinematic },
                Fluid = new FluidSettings { Fill = FluidFill.None, EmissionRate = 40, Bounds = new Vector3(3, 4, 5) },
                Animator = new AnimatorSettings { Asset = "Robot.glb", ClipIndex = 2 },
                Widget = new UiWidgetSettings { Kind = WidgetKind.Select, Options = ["Yes", "No"] },
                Surface = new SurfaceSettings
                {
                    ShadingModel = ShadingModel.Toon, ToonRamp = "palette.png",
                    ToonRimStrength = 0.45f, OutlineWidth = 2.5f, OutlineColor = new(0.04f, 0.07f, 0.1f),
                },
            },
        });
        owner.Add(new Node("Generated instance") { Transient = true });
        var loaded = Load(SceneSerializer.Save(scene));
        var copy = Assert.Single(loaded.Root.Children);
        Assert.Empty(copy.Children);
        Assert.True(loaded.LightUiTheme);
        Assert.Equal(scene.Landscape!.Brushes![0], loaded.Landscape!.Brushes![0]);
        Assert.Equal(owner.Components!.Particles, copy.Components!.Particles);
        Assert.Equal(owner.Components.Body, copy.Components.Body);
        Assert.Equal(owner.Components.Fluid, copy.Components.Fluid);
        Assert.Equal(scene.Fluids, loaded.Fluids);
        Assert.Equal(owner.Components.Animator, copy.Components.Animator);
        Assert.Equal(owner.Components.Surface, copy.Components.Surface);
        Assert.Equal(owner.Components.Widget!.Options, copy.Components.Widget!.Options);
    }

    [Fact]
    public void Resolvers_receive_the_stored_keys()
    {
        var scene = new Scene();
        scene.Root.Add(new Node("n") { Components = new() { MeshRenderer = new() { Mesh = "m1", Material = "mat1" } } });
        var meshKeys = new List<string>();
        var materialKeys = new List<string>();

        SceneSerializer.Load(SceneSerializer.Save(scene),
            k => { meshKeys.Add(k); return null; },
            k => { materialKeys.Add(k); return null; });

        Assert.Equal(["m1"], meshKeys);
        Assert.Equal(["mat1"], materialKeys);
    }

    [Fact]
    public void Unknown_version_throws_a_clear_exception()
    {
        var json = SceneSerializer.Save(new Scene()).Replace("\"version\": 4", "\"version\": 99");

        var ex = Assert.Throws<NotSupportedException>(() => Load(json));
        Assert.Contains("99", ex.Message);
    }

    [Fact]
    public void The_removed_linked_model_component_is_rejected()
    {
        var error = Assert.Throws<JsonException>(() => Load("""
            { "version": 4, "root": { "name": "Root", "children": [
              { "name": "Door", "components": { "model": { "asset": "door.glb" } } } ] } }
            """));
        Assert.Contains("Door", error.Message);
    }

    [Fact]
    public void Missing_version_throws()
    {
        Assert.Throws<NotSupportedException>(() => Load("{}"));
    }

    [Fact]
    public void Lighting_fields_missing_from_older_files_use_the_defaults()
    {
        const string json = """
            {
              "version": 4,
              "root": { "name": "Root" },
              "lighting": {
                "skyZenith": { "x": 0.1, "y": 0.2, "z": 0.5 },
                "skyHorizon": { "x": 0.4, "y": 0.5, "z": 0.6 },
                "groundColor": { "x": 0.1, "y": 0.1, "z": 0.1 }
              }
            }
            """;

        var lighting = Load(json).Lighting;

        Assert.Equal(new Vector3(0.1f, 0.2f, 0.5f), lighting.SkyZenith);
        Assert.Equal(Lighting.Default.CloudCoverage, lighting.CloudCoverage);
        Assert.Equal(Lighting.Default.CloudDensity, lighting.CloudDensity);
        Assert.Equal(Lighting.Default.CloudAltitude, lighting.CloudAltitude);
        Assert.Equal(Lighting.Default.CloudThickness, lighting.CloudThickness);
        Assert.Equal(Lighting.Default.WindVelocity, lighting.WindVelocity);
        Assert.Equal(Lighting.Default.ShadowDistance, lighting.ShadowDistance);
    }

    private static Texture KeyedTexture(string key)
    {
        // Saving only reads the key, so a texture without a GPU image stands in for a loaded one.
        var texture = (Texture)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Texture));
        texture.Key = key;
        return texture;
    }

    [Fact]
    public void Light_cookies_round_trip_through_the_texture_resolvers()
    {
        var gobo = KeyedTexture("cookies/window.png");
        var screen = KeyedTexture("images/tv.png");
        var cube = new CubeTexture(1, new byte[6 * 4]) { Key = "cookies/star.cube" };
        var scene = new Scene();
        scene.CreatePointLight("Star", Vector3.One, new PointLightSettings { Range = 5, Cookie = cube.Key });
        scene.CreatePointLight("Plain", Vector3.Zero, new PointLightSettings());
        scene.CreateSpotLight("Window", Vector3.UnitY, -Vector3.UnitY, new SpotLightSettings { Cookie = gobo.Key });
        scene.CreateAreaLight("TV", new Vector3(1, 2, 3), Quaternion.Identity,
            new AreaLightSettings { Size = new(3, 1.6f), Intensity = 12, Range = 15, TwoSided = true, Image = screen.Key, ShowPlane = false });

        var json = SceneSerializer.Save(scene);
        var textures = new Dictionary<string, Texture> { [gobo.Key!] = gobo, [screen.Key!] = screen };
        var cubes = new Dictionary<string, CubeTexture> { [cube.Key!] = cube };
        var loaded = SceneSerializer.Load(json, _ => null, _ => null, k => textures.GetValueOrDefault(k), k => cubes.GetValueOrDefault(k));

        Assert.Equal(scene.Root.Children.Select(node => node.Components), loaded.Root.Children.Select(node => node.Components));
        Assert.Contains("cookies/window.png", json);
        Assert.Same(cube, loaded.Root.Find("Star")!.Runtime.Light!.CubeCookie);
        Assert.Null(loaded.Root.Find("Plain")!.Runtime.Light!.CubeCookie);
        Assert.Same(gobo, loaded.Root.Find("Window")!.Runtime.Light!.Cookie);
        Assert.Same(screen, loaded.Root.Find("TV")!.Runtime.Light!.Cookie);
        Assert.False(loaded.Root.Find("TV")!.Runtime.Light!.ShowPlane);
    }

    [Fact]
    public void Older_area_lights_still_draw_their_emitting_plane()
    {
        var scene = new Scene();
        scene.CreateAreaLight("Panel", Vector3.Zero, Quaternion.Identity, new AreaLightSettings());
        var json = System.Text.Json.Nodes.JsonNode.Parse(SceneSerializer.Save(scene))!;
        json["root"]!["children"]![0]!["components"]!["areaLight"]!.AsObject().Remove("showPlane");
        Assert.True(Load(json.ToJsonString()).Root.Find("Panel")!.Runtime.Light!.ShowPlane);
    }

    [Fact]
    public void Cookies_without_a_resolver_load_as_no_cookie_and_keep_their_keys()
    {
        var scene = new Scene();
        scene.CreateSpotLight("Spot", Vector3.UnitY, -Vector3.UnitY, new SpotLightSettings { Cookie = "a.png" });
        scene.CreateAreaLight("Panel", Vector3.Zero, Quaternion.Identity, new AreaLightSettings { Image = "b.png" });

        var loaded = Load(SceneSerializer.Save(scene));

        Assert.Null(loaded.Root.Find("Spot")!.Runtime.Light!.Cookie);
        Assert.Null(loaded.Root.Find("Panel")!.Runtime.Light!.Cookie);
        var savedAgain = SceneSerializer.Save(loaded);
        Assert.Contains("\"cookie\": \"a.png\"", savedAgain);
        Assert.Contains("\"image\": \"b.png\"", savedAgain);
    }
}
