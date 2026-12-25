using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>Where tilemaps, animated sprites, the two kinds of cameras, post volumes and the editor's shared tools meet.</summary>
[Collection("Physics")]
public sealed class FeatureWiringTests
{
    /// <summary>The knight of the example level: he runs, and his script shakes the picture when he lands.</summary>
    private sealed class Knight : Behaviour
    {
        public override void Start() => App.GetSpriteAnimator(Node)!.Play("Run");
        public override void Update(Time time) => Node.Transform.Position += new Vector3(1.37f * time.Delta, 0, 0);
    }

    [Fact]
    public void Tiles_and_an_animated_sprite_of_one_atlas_sort_together_on_the_pixel_grid_of_the_2D_camera()
    {
        using var stage = new ForceStage();
        using var atlas = new DynamicTexture(64, 64) { Sprites = SpriteSheet.Grid(64, 64, 16, 16) };
        stage.App.Window.Resolution = new(1600, 800);
        var knight = stage.Add("Knight", new()
        {
            Sprite = new() { PixelsPerUnit = 16, SortingLayer = "Default", OrderInLayer = 1 },
            SpriteAnimator = new() { Clips = [SpriteClip.Create("Run", ["4", "5"], 10)] },
        }, new(0.21f, 0.4f, 0));
        knight.Runtime.Sprite!.Texture = atlas;
        var map = stage.Scene.CreateTilemap("Level", new(0.13f, 0, 0), new()
        {
            Layers = [new() { Name = "Floor", Tiles = TileGrid.Empty.With(default, 1) }, new() { Name = "Leaves", OrderInLayer = 2, Tiles = TileGrid.Empty.With(default, 1) }],
        }).Runtime.Tilemap!;
        (map.Tileset, map.Texture) = (new() { Tiles = [new() { Id = 1, Region = "0" }] }, atlas);
        var eye = stage.Add("Camera", new()
        {
            Camera = new() { Main = true, Projection = ProjectionMode.Orthographic, OrthographicSize = 5 },
            Camera2D = new() { TargetNode = knight.Id.ToString(), PixelPerfect = true, ReferenceWidth = 400, ReferenceHeight = 200, PixelsPerUnit = 16 },
        }, new(0, 0, 10));
        stage.App.AddBehaviour<Knight>(knight);

        HashSet<string?> regions = [];
        var camera = stage.App.GetCamera(eye)!;
        stage.App.Shake(0.4f, 0.3f);
        stage.Run(0.5f, () =>
        {
            regions.Add(knight.Runtime.Sprite!.Region);
            var (sprites, maps) = (new List<SpriteItem>(), new List<TilemapItem>());
            stage.Scene.CollectSprites(sprites);
            stage.Scene.CollectTilemaps(maps);
            var view = new SpriteBatcher();
            view.Prepare(camera, WebSceneRendering.ViewProjection(camera, 2), sprites.ToArray(), maps.ToArray(), uint.MaxValue, SpriteSortMode.Depth);

            Assert.Equal(["tiles", "sprite", "tiles"], view.Batches.Select(batch => batch.Chunk is null ? "sprite" : "tiles"));
            Assert.All(view.Batches, batch => Assert.Same(atlas, batch.Texture));
            // Every corner is a whole number of art pixels from the centre of the picture, so nothing shimmers.
            foreach (var batch in view.Batches)
            {
                var corner = batch.Chunk is null ? view.Instances[batch.First].Origin.AsVector2() : new Vector2(view.Spaces[batch.Space].World.M41, view.Spaces[batch.Space].World.M42);
                var pixels = (corner - new Vector2(camera.Eye.X, camera.Eye.Y)) * 16;
                Assert.Equal(0, Vector2.Distance(pixels, new(MathF.Round(pixels.X), MathF.Round(pixels.Y))), 0.01f);
            }
        });
        Assert.Equal(["4", "5"], regions.Order());
    }

    [Fact]
    public void Post_volumes_follow_the_picture_of_the_live_virtual_camera()
    {
        using var stage = new CameraStage();
        stage.Shot("Near", default, 10);
        var far = stage.Shot("Far", new(10, 0, 0), 5);
        stage.Scene.CreatePostVolume("Cave", new(10, 0, 0), new() { Shape = PostVolumeShape.Sphere, Radius = 1, BlendDistance = 4, Vignette = 1 });
        float Vignette() => stage.App.GetBlendedPost().PostProcessing.Vignette;
        stage.Run();
        Assert.Equal(0, Vignette());

        stage.Director.BlendTo(far, seconds: 1);
        var most = 0f;
        var partly = false;
        stage.Run(70, () =>
        {
            Assert.True(Vignette() >= most - 1e-4f);
            most = Vignette();
            partly |= most is > 0.2f and < 0.8f;
            Assert.Equal(stage.App.GetPostVolume(stage.Scene.Root.Find("Cave")!)!.WeightAt(stage.Main.Position), most, 4);
        });
        Assert.True(partly);
        Assert.Equal(1, most, 4);
    }

    /// <summary>Every component of these features takes one edit on several nodes, and a preset that gives the same settings back.</summary>
    [Theory]
    [InlineData("tilemap", "seed", "7")]
    [InlineData("spriteAnimator", "speed", "2")]
    [InlineData("spriteRig", "orderInLayer", "4")]
    [InlineData("camera2D", "smoothing", "0.75")]
    [InlineData("virtualCamera", "priority", "42")]
    [InlineData("cameraShakeSource", "radius", "60")]
    [InlineData("acousticZone", "priority", "3")]
    [InlineData("photoMode", "maxDistance", "25")]
    [InlineData("postVolume", "vignette", "0.4")]
    [InlineData("weatherRegion", "priority", "2")]
    [InlineData("reflectionProbe", "priority", "2")]
    [InlineData("audio", "occlusion", "true")]
    [InlineData("light2D", "radius", "9")]
    [InlineData("shadowCaster2D", "tolerance", "0.5")]
    [InlineData("rigidBody2D", "gravityScale", "0.5")]
    [InlineData("joint2D", "motorSpeed", "30")]
    [InlineData("character2D", "jumpSpeed", "12")]
    [InlineData("meshRenderer", "rayMask", "3")]
    public void New_components_take_an_edit_on_several_nodes_and_a_preset(string name, string field, string json)
    {
        var folder = Directory.CreateTempSubdirectory("vultured-wiring-");
        try
        {
            var project = new Workspace(folder.FullName);
            project.Initialize("Wiring", demo: false);
            var assets = new ProjectAssets(project.Assets);
            var type = ComponentEditing.Find(name);
            var scene = SceneEditing.NewScene(demo: false);
            // The 2D camera and the animator need a Camera and a Sprite beside them.
            NodeComponents beside = name switch { "camera2D" => new() { Camera = new() }, "spriteAnimator" => new() { Sprite = new() }, _ => new() };
            Node[] nodes = [Add("A"), Add("B")];
            foreach (var node in nodes) ComponentEditing.AddDefault(node, type, assets);
            var card = new ComponentCard([.. nodes.Select(node => node.Id)], type);
            var history = new EditHistory(scene);

            Assert.True(card.Edit(nodes, field, JsonNode.Parse(json), assets, history), card.Rejected?.Message);
            Assert.Single(history.Steps);
            Assert.All(nodes, node => Assert.Equal(json, type.Serialize(type.Get(node)!)[field]!.ToJsonString()));
            Assert.Empty(card.Mixed(nodes));

            ComponentPresets.Save(assets, "Mine", type, type.Get(nodes[0])!, overwrite: false);
            var other = Add("C");
            ComponentEditing.Apply([other], type, ComponentPresets.Find(assets, "Mine").Values, assets);
            Assert.Equal(type.Serialize(type.Get(nodes[0])!).ToJsonString(), type.Serialize(type.Get(other)!).ToJsonString());

            Node Add(string title) => scene.Root.Add(new Node(title) { Components = beside });
        }
        finally { folder.Delete(recursive: true); }
    }

    /// <summary>The clips cut into an image are part of it, so a build plays them without the project's settings.</summary>
    [Fact]
    public void A_build_carries_the_clips_of_an_image_and_a_new_project_builds_for_this_desktop()
    {
        var folder = Directory.CreateTempSubdirectory("vultured-wiring-");
        try
        {
            var project = new Workspace(folder.FullName);
            Assert.Null(project.Initialize("Wiring").Build?.Runtime);
            Assert.StartsWith(OperatingSystem.IsWindows() ? "win-" : OperatingSystem.IsMacOS() ? "osx-" : "linux", PlayerPublish.DefaultRid);

            var assets = new ProjectAssets(project.Assets);
            PngEncoder.Save(Path.Combine(project.Assets, "knight.png"), 8, 4, [.. Enumerable.Repeat((byte)255, 128)]);
            assets.SetImportSettings("knight.png", assets.ImportSettings("knight.png") with
            {
                Sprites = new() { CellWidth = 4, CellHeight = 4, Clips = [SpriteClip.Create("Run", ["0", "1"], 10)] },
            });
            var scene = new Scene();
            scene.CreateSprite("Knight", default, new() { Texture = "knight.png", Region = "0" });
            var pack = Path.Combine(folder.FullName, "game.pack");
            var cache = new CookCache(Path.Combine(folder.FullName, "cook"));
            AssetPack.Write(pack, BuildDependencies.ForScene(scene, assets).ToDictionary(asset => asset.Entry, asset => cache.Asset(asset, assets)), default);

            using var opened = new AssetPack(pack);
            using var stream = new ProjectAssets(Path.Combine(folder.FullName, "nothing"), opened).OpenTexture("knight.png", srgb: true)!;
            var clip = Assert.Single(CookedTexture.ReadData(stream).Sprites!.Clips);
            Assert.Equal(("Run", 2), (clip.Name, clip.Frames.Length));
        }
        finally { folder.Delete(recursive: true); }
    }

    /// <summary>A lamp in the hand of a runner: a tile level that stops him, shades the light and scrolls past under one camera.</summary>
    [Fact]
    public void An_animated_character_runs_a_lit_tile_level_under_the_2D_camera()
    {
        using var stage = new ForceStage();
        var pixels = new byte[32 * 16 * 4];
        // Two frames of 16 pixels: the first fills the left half of its cell, the second all of it.
        for (var y = 0; y < 16; y++)
            for (var x = 0; x < 32; x++)
                if (x is < 8 or >= 16) pixels[(y * 32 + x) * 4 + 3] = 255;
        using var atlas = new DynamicTexture(32, 16, pixels) { Sprites = SpriteSheet.Grid(32, 16, 16, 16) };

        var map = stage.Scene.CreateTilemap("Level", default, new() { Layers = [new() { Lit = true, Tiles = TileGrid.Empty.WithRectangle(new(-10, -1), new(30, -1), 1).With(new(12, 0), 1) }] });
        map.Runtime.Tilemap!.Tileset = new() { Tiles = [new() { Id = 1, Region = "0", Collision = TileCollision.Full }] };
        map.Components = map.Components! with { ShadowCaster2D = new() };
        var hero = stage.Add("Hero", new()
        {
            Character2D = new() { Keyboard = false },
            Sprite = new() { PixelsPerUnit = 16, Lit = true, Pivot = new(0.5f, 0) },
            SpriteAnimator = new() { Clips = [SpriteClip.Create("Run", ["0", "1"], 10)], Clip = "Run" },
            ShadowCaster2D = new() { Tolerance = 0 },
        }, new(0, 0.5f, 0));
        hero.Runtime.Sprite!.Texture = atlas;
        var lamp = hero.Add(new Node("Lamp") { Components = new() { Light2D = new() { Radius = 6 } } });
        lamp.Transform.Position = new(-1, 2, 0);
        var crate = stage.Add("Crate", new() { RigidBody2D = new() { Colliders = [new() { Size = new(0.5f, 0.5f) }] } }, new(-3, 3, 0));
        var eye = stage.Add("Camera", new()
        {
            Camera = new() { Main = true, Projection = ProjectionMode.Orthographic, OrthographicSize = 8 },
            Camera2D = new() { TargetNode = hero.Id.ToString(), Smoothing = 0 },
        }, new(0, 0, 10));

        stage.Run(0.5f);
        stage.App.GetCharacter2D(hero)!.Move(4);
        var camera = stage.App.GetCamera(eye)!;
        HashSet<float> widths = [];
        stage.Run(1, () =>
        {
            // The camera and the light show him where he is drawn in this frame, between two steps of the physics.
            Assert.Equal(hero.WorldMatrix.Translation.X, camera.Position.X, 3);
            var frame = new Lights2DFrame();
            stage.Scene.CollectLights2D(frame);
            var packer = new Light2DPacker();
            packer.Prepare(camera, WebSceneRendering.ViewProjection(camera, 2), frame, uint.MaxValue, _ => 0);
            Assert.Equal(1, packer.Lights.Length);
            Assert.True(packer.Edges.Length > 0);
            var outline = Assert.Single(hero.Runtime.ShadowCaster2D!.Outline);
            widths.Add(outline.Max(at => at.X) - outline.Min(at => at.X));
        });
        Assert.InRange(hero.Transform.Position.X, 3, 4.1f);
        Assert.Equal([0.5f, 1], widths.Order()); // His shadow has the outline of the frame that shows.
        Assert.Equal(0.25f, crate.Transform.Position.Y, 0.02f);

        // The raised tile stops him, until a script takes it away: then both he and the light pass.
        stage.Run(3);
        Assert.Equal(12 - 0.31f, hero.Transform.Position.X, 0.03f);
        var edges = Edges();
        map.Components = map.Components! with { Tilemap = map.Components!.Tilemap! with { Layers = [new() { Tiles = TileGrid.Empty.WithRectangle(new(-10, -1), new(30, -1), 1) }] } };
        stage.Run(0.5f);
        Assert.True(hero.Transform.Position.X > 13);
        Assert.True(Edges() < edges);

        int Edges()
        {
            var outline = new TileShadowOutline();
            outline.Update(map.Components!.Tilemap!, map.Runtime.Tilemap!.Tileset!);
            return outline.Chunks.Sum(chunk => chunk.Count());
        }
    }

    /// <summary>A sprite has no material: its own colour and glow are its overrides, and they do not split the batch.</summary>
    [Fact]
    public void Sprites_keep_one_batch_with_a_colour_and_glow_of_their_own()
    {
        using var stage = new ForceStage();
        using var atlas = new DynamicTexture(8, 8);
        for (var index = 0; index < 20; index++)
        {
            var node = stage.Scene.CreateSprite($"Gem {index}", new(index - 10, 0, 0), new() { Lit = true });
            node.Runtime.Sprite!.Texture = atlas;
            node.Runtime.Sprite.Settings = node.Runtime.Sprite.Settings with { Tint = new(index / 20f, 1, 1, 1), Emission = new(index, 0, 0) };
        }
        var sprites = new List<SpriteItem>();
        stage.Scene.CollectSprites(sprites);
        var camera = new Camera { Projection = ProjectionMode.Orthographic, OrthographicSize = 30, Position = new(0, 0, 10) };
        camera.LookAt(Vector3.Zero);
        var batcher = new SpriteBatcher();
        batcher.Prepare(camera, WebSceneRendering.ViewProjection(camera, 1), sprites.ToArray(), [], uint.MaxValue, SpriteSortMode.Depth);
        Assert.Equal(20, Assert.Single(batcher.Batches).Count);

        var error = Assert.Throws<ArgumentException>(() => stage.App.SetMaterialOverrides(stage.Scene.Root.Children[0], new() { Roughness = 1 }));
        Assert.Contains("Tint and Emission", error.Message);
    }

    /// <summary>One changed value of every component these features added is one override, and the rest follows the prefab.</summary>
    [Theory]
    [InlineData("light2D", "radius", "9", "intensity", "3")]
    [InlineData("shadowCaster2D", "tolerance", "0.5", "selfShadow", "true")]
    [InlineData("rigidBody2D", "gravityScale", "0.5", "mass", "4")]
    [InlineData("joint2D", "motorSpeed", "30", "maxMotorForce", "7")]
    [InlineData("character2D", "jumpSpeed", "12", "moveSpeed", "7")]
    [InlineData("reflectionProbe", "priority", "2", "intensity", "0.5")]
    [InlineData("meshRenderer", "overrides", "{\"roughness\":0.25}", "rayMask", "3")]
    [InlineData("sprite", "emission", "{\"x\":1,\"y\":2,\"z\":3}", "orderInLayer", "4")]
    [InlineData("spriteRig", "normalStrength", "0.5", "orderInLayer", "4")]
    public void Prefab_instances_track_the_new_components(string name, string mine, string value, string theirs, string latest)
    {
        var folder = Directory.CreateTempSubdirectory("vultured-wiring-");
        try
        {
            var project = new Workspace(folder.FullName);
            project.Initialize("Wiring", demo: false);
            var assets = new ProjectAssets(project.Assets);
            var type = ComponentEditing.Find(name);
            var source = new Scene().Root.Add(new Node("Part"));
            // A joint needs a body on either side.
            if (name == "joint2D") source.Components = new() { RigidBody2D = new() };
            ComponentEditing.AddDefault(source, type, assets);
            project.Prefabs.Create("Part.prefab.json", source);
            var id = Guid.Empty;
            project.Edit("Main", null, scene => id = project.Prefabs.Instantiate(scene, "Part.prefab.json").Id);
            Assert.Empty(PrefabAssets.Overrides(Read()));

            project.Edit("Main", null, scene => type.Set(SceneEditing.Find(scene, id), Patch(mine, value), assets));
            project.Edit("Part.prefab.json", null, scene => type.Set(scene.Root.Children[0], Patch(theirs, latest), assets));
            Assert.Equal($"components/{type.Section}/{mine}", Assert.Single(PrefabAssets.Overrides(Read())).Path);
            Assert.Equal(latest, Field(Read(), theirs));

            project.Edit("Main", null, scene => project.Prefabs.Revert(SceneEditing.Find(scene, id)).Id);
            Assert.Empty(PrefabAssets.Overrides(Read()));
            Assert.Equal(Field(project.Load("Part.prefab.json").Scene.Root.Children[0], mine), Field(Read(), mine));

            Node Read() => SceneEditing.Find(project.Load("Main").Scene, id);
            string? Field(Node node, string field) => type.Serialize(type.Get(node)!)[field]?.ToJsonString();
            static JsonObject Patch(string field, string json) => new() { [field] = JsonNode.Parse(json) };
        }
        finally { folder.Delete(recursive: true); }
    }

    /// <summary>What a level needs from these features travels with the build, also what only a parent material names.</summary>
    [Fact]
    public void A_build_carries_parent_materials_override_textures_light_images_and_glow_maps()
    {
        var folder = Directory.CreateTempSubdirectory("vultured-wiring-");
        try
        {
            var project = new Workspace(folder.FullName);
            project.Initialize("Wiring", demo: false);
            var assets = new ProjectAssets(project.Assets);
            foreach (var image in new[] { "paint", "scratches", "cookie", "glow", "hero" })
                PngEncoder.Save(Path.Combine(project.Assets, image + ".png"), 4, 4, [.. Enumerable.Repeat((byte)255, 64)]);
            assets.WriteMaterial("Base.material.json", new() { Albedo = "paint.png" }, overwrite: false);
            assets.WriteMaterial("Red.material.json", new() { Parent = "Base.material.json", Albedo = "paint.png", BaseColor = new(1, 0, 0, 1), Overridden = MaterialProperties.BaseColor }, overwrite: false);
            var scene = project.Load("Main");
            var ball = scene.Scene.Root.Add(new Node("Ball") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Sphere", Overrides = new() { NormalMap = "scratches.png" } } } });
            assets.AssignMaterial(ball, "Red.material.json");
            scene.Scene.CreateLight2D("Window", default, new() { Type = Light2DType.Sprite, Cookie = "cookie.png" });
            scene.Scene.CreateSprite("Hero", default, new() { Texture = "hero.png", EmissionMap = "glow.png" });
            project.Save("Main", scene.Scene, scene.Revision);

            var requested = BuildExport.Requested(project, assets, [project.Load("Main")], [], []).Select(asset => asset.Key).Distinct().Order(StringComparer.Ordinal);
            Assert.Equal(["Base.material.json", "Red.material.json", "cookie.png", "glow.png", "hero.png", "paint.png", "scratches.png"], requested);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void Problems_lists_broken_images_and_materials_of_the_new_components()
    {
        var folder = Directory.CreateTempSubdirectory("vultured-wiring-");
        try
        {
            var project = new Workspace(folder.FullName);
            project.Initialize("Wiring", demo: false);
            var assets = new ProjectAssets(project.Assets);
            assets.WriteMaterial("Base.material.json", new(), overwrite: false);
            assets.WriteMaterial("Child.material.json", new() { Parent = "Base.material.json" }, overwrite: false);
            foreach (var file in Directory.EnumerateFiles(project.Assets, "Base.material.json*")) File.Delete(file);
            File.WriteAllText(Path.Combine(project.Assets, "cookie.png"), "not an image");
            var scene = project.Load("Main");
            scene.Scene.CreateLight2D("Window", default, new() { Type = Light2DType.Sprite, Cookie = "cookie.png" });
            var crate = scene.Scene.Root.Add(new Node("Crate") { Components = new() { RigidBody2D = new() { Mass = -1 } } });
            var ball = scene.Scene.Root.Add(new Node("Ball") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Sphere", Overrides = new() { Albedo = "gone.png" } } } });
            project.Save("Main", scene.Scene, scene.Revision);

            Assert.Contains(ProjectScan.Import(assets), problem => problem.Asset == "cookie.png");
            var problems = ProjectScan.Run(project, []);
            Assert.Contains(problems, problem => problem.Asset == "Child.material.json");
            foreach (var node in new[] { crate, ball })
                Assert.Contains(problems, problem => problem.NodeId == node.Id && problem.Scene == "Main");
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void An_override_edited_on_several_objects_keeps_the_others_each_has()
    {
        var scene = SceneEditing.NewScene(demo: false);
        Node[] balls = [Ball(new() { BaseColor = new(1, 0, 0, 1) }), Ball(new() { Metallic = 1 })];
        var card = new ComponentCard([.. balls.Select(node => node.Id)], ComponentEditing.Find("meshRenderer"));
        var edited = JsonSerializer.SerializeToNode(balls[0].Components!.MeshRenderer!.Overrides! with { Roughness = 0.25f }, Workspace.Json);
        Assert.True(card.Edit(balls, "overrides", edited, new ProjectAssets(Path.GetTempPath()), new EditHistory(scene)), card.Rejected?.Message);
        Assert.Equal(new() { BaseColor = new(1, 0, 0, 1), Roughness = 0.25f }, balls[0].Components!.MeshRenderer!.Overrides);
        Assert.Equal(new() { Metallic = 1, Roughness = 0.25f }, balls[1].Components!.MeshRenderer!.Overrides);

        Node Ball(MaterialOverrides overrides) => scene.Root.Add(new Node("Ball") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Sphere", Overrides = overrides } } });
    }

    /// <summary>What the player picks in the menu reaches the shake of the 2D camera in the same session.</summary>
    [Fact]
    public void The_settings_menu_calms_the_shake_of_the_2D_camera_and_drives_the_window()
    {
        using var stage = new ForceStage();
        var eye = stage.Add("Camera", new()
        {
            Camera = new() { Main = true, Projection = ProjectionMode.Orthographic, OrthographicSize = 8 }, Camera2D = new() { Smoothing = 0 },
        }, new(0, 0, 10));
        var camera = stage.App.GetCamera(eye)!;
        float Shaken()
        {
            var most = 0f;
            stage.App.Shake(0.5f, 0.3f);
            stage.Run(0.5f, () => most = MathF.Max(most, Vector2.Distance(default, new(camera.Eye.X, camera.Eye.Y))));
            return most;
        }
        Assert.True(Shaken() > 0.01f);
        ((SettingsRow<float>)stage.App.SettingsMenu.Find("accessibility.cameraShake")!).Value = 0;
        Assert.Equal(0, stage.App.ShakeScale);
        Assert.Equal(0, Shaken(), 4);

        var vsync = (SettingsRow<bool>)stage.App.SettingsMenu.Find("display.vsync")!;
        vsync.Value = !stage.App.Window.VSync;
        Assert.Equal(vsync.Value, stage.App.Window.VSync);
    }
}
