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
    [InlineData("camera2D", "smoothing", "0.75")]
    [InlineData("virtualCamera", "priority", "42")]
    [InlineData("cameraShakeSource", "radius", "60")]
    [InlineData("acousticZone", "priority", "3")]
    [InlineData("postVolume", "vignette", "0.4")]
    [InlineData("reflectionProbe", "priority", "2")]
    [InlineData("audio", "occlusion", "true")]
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
}
