using System.Numerics;
using System.Text.Json;
using Silk.NET.Vulkan;
using StbImageSharp;
using Vultured.Editor;
using Vultured.Player;
using Vultured.Testing;
using Assert = Xunit.Assert;

namespace Vultured.Tests;

/// <summary>Texture streaming from the settings of an image to what a script reads and the cameras see.</summary>
public sealed class TextureStreamingTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured-streaming-");
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public TextureStreamingTests()
    {
        _project = new ProjectTemplates(Path.Combine(AppContext.BaseDirectory, "Templates"), Path.Combine(_root.FullName, "user")).Create("empty", Path.Combine(_root.FullName, "game"), "Game");
        _assets = new(_project.Assets);
    }

    public void Dispose() => _root.Delete(recursive: true);

    /// <summary>A square of 64 KiB, with a quarter of the memory for each level below the first.</summary>
    private static TextureDemand Square(int visible, int near = 4, int loaded = 4, int priority = 0, bool requested = false) =>
        new([85, 21, 5, 1, 0], 4, loaded, visible, near, priority, requested);

    private static int[] Plan(long budget, params TextureDemand[] demands)
    {
        var targets = new int[demands.Length];
        TextureBudget.Plan(demands, budget, targets);
        return targets;
    }

    [Fact]
    public void Everything_is_whole_while_it_fits()
    {
        Assert.Equal([0, 0], Plan(170, Square(visible: 3), Square(visible: 4)));
        Assert.Equal([3, 4], Plan(169, Square(visible: 3), Square(visible: 4)));
    }

    [Fact]
    public void Detail_nobody_sees_goes_first_then_what_is_out_of_view_then_the_least_blurred()
    {
        // One texture in view, one behind the camera, and one that nothing shows any more but that is still loaded.
        TextureDemand[] demands = [Square(visible: 0), Square(visible: 4, near: 0), Square(visible: 4, loaded: 0)];
        Assert.Equal([0, 0, 4], Plan(170, demands));
        Assert.Equal([0, 1, 4], Plan(169, demands));
        Assert.Equal([0, 4, 4], Plan(85, demands));
        Assert.Equal([1, 4, 4], Plan(84, demands));
        // Both in view lose the same number of levels.
        Assert.Equal([1, 1], Plan(42, Square(visible: 0), Square(visible: 0)));
        Assert.Equal([1, 2], Plan(30, Square(visible: 0), Square(visible: 1)));
    }

    [Fact]
    public void Priority_and_requests_keep_a_texture_sharper()
    {
        Assert.Equal([1, 0], Plan(110, Square(visible: 0), Square(visible: 0, priority: 1)));
        Assert.Equal([0, 1], Plan(110, Square(visible: 0, priority: 1), Square(visible: 0)));
        // A request is kept over any budget.
        Assert.Equal([0, 4], Plan(0, Square(visible: 4, requested: true), Square(visible: 0)));
    }

    [Fact]
    public void Loaded_levels_stay_while_there_is_room()
    {
        Assert.Equal([1, 0], Plan(110, Square(visible: 3, loaded: 1), Square(visible: 0)));
        Assert.Equal([3, 0], Plan(89, Square(visible: 3, loaded: 1), Square(visible: 0)));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.5f, 0)]
    [InlineData(1.9f, 0)]
    [InlineData(2, 1)]
    [InlineData(9, 3)]
    [InlineData(5000, 6)]
    [InlineData(float.PositiveInfinity, 6)]
    public void The_level_follows_the_texels_of_a_pixel(float texels, int level) => Assert.Equal(level, TextureBudget.Level(texels, tail: 6));

    [Fact]
    public void The_stretch_is_that_of_the_least_moved_direction()
    {
        Assert.Equal(2, TextureBudget.LeastStretch(2, 0, 0, 5), 1e-4f);
        var (sin, cos) = MathF.SinCos(0.7f);
        Assert.Equal(2, TextureBudget.LeastStretch(2 * cos, -5 * sin, 2 * sin, 5 * cos), 1e-4f);
        // An anisotropic sampler takes 16 samples and no more.
        Assert.Equal(2, TextureBudget.LeastStretch(32, 0, 0, 0.1f), 1e-4f);
    }

    [Fact]
    public void A_mesh_tells_how_far_its_coordinates_move()
    {
        Assert.Equal(0.25f, MeshTexelDensity.Of(MeshData.Plane(4)), 1e-4f);
        Assert.Equal(1, MeshTexelDensity.Of(MeshData.Cube()), 1e-4f);
        var flat = MeshData.Cube();
        for (var index = 0; index < flat.Vertices.Count; index++) flat.Vertices[index] = flat.Vertices[index] with { TexCoord = default };
        Assert.Equal(0, MeshTexelDensity.Of(flat));
    }

    private static ImageResult Checker(int size)
    {
        var data = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
                data.AsSpan((y * size + x) * 4, 4).Fill((x / 2 + y / 2) % 2 == 0 ? (byte)255 : (byte)0);
        for (var alpha = 3; alpha < data.Length; alpha += 4) data[alpha] = 255;
        return new() { Width = size, Height = size, Comp = ColorComponents.RedGreenBlueAlpha, SourceComp = ColorComponents.RedGreenBlueAlpha, Data = data };
    }

    private static byte[] Cook(int size, TextureStreamingSettings? streaming = null)
    {
        using var file = new MemoryStream();
        CookedTexture.Write(file, Checker(size), Format.R8G8B8A8Srgb, streaming: streaming);
        return file.ToArray();
    }

    [Fact]
    public void A_cooked_texture_keeps_its_settings_and_one_without_them_follows_the_defaults()
    {
        var settings = new TextureStreamingSettings(TextureStreamingMode.Streamed, -3, 2);
        Assert.Equal(settings, CookedTexture.ReadLayout(new MemoryStream(Cook(64, settings)))!.Streaming);
        var plain = Cook(64);
        Assert.Equal(TextureStreamingSettings.Default, CookedTexture.ReadLayout(new MemoryStream(plain))!.Streaming);
        // Files from before the setting exist, so the defaults leave no trace.
        Assert.Equal(plain, Cook(64, TextureStreamingSettings.Default));
        Assert.Equal(settings, CookedTexture.ReadLayout(new MemoryStream(CookedTexture.WithStreaming(plain, settings)))!.Streaming);
    }

    [Fact]
    public void The_small_levels_lie_at_the_start_of_a_cooked_file()
    {
        var file = Cook(256);
        var layout = CookedTexture.ReadLayout(new MemoryStream(file))!;
        Assert.Equal(9, layout.Levels.Length);
        for (var level = 1; level < layout.Levels.Length; level++)
        {
            Assert.True(layout.Levels[level].Offset < layout.Levels[level - 1].Offset);
            Assert.Equal(CookedTexture.ReadData(new MemoryStream(file)).Levels[level],
                file[(int)layout.Levels[level].Offset..][..layout.Levels[level].Length]);
        }
    }

    [Theory]
    [InlineData(TextureStreamingMode.Automatic, 1024, TextureFilter.Linear, false, null, true)]
    [InlineData(TextureStreamingMode.Automatic, 512, TextureFilter.Linear, false, null, false)]
    [InlineData(TextureStreamingMode.Automatic, 1024, TextureFilter.Point, false, null, false)]
    [InlineData(TextureStreamingMode.Automatic, 1024, TextureFilter.Linear, true, null, false)]
    [InlineData(TextureStreamingMode.Automatic, 1024, TextureFilter.Linear, false, 0, false)]
    [InlineData(TextureStreamingMode.Resident, 1024, TextureFilter.Linear, false, null, false)]
    [InlineData(TextureStreamingMode.Streamed, 256, TextureFilter.Point, false, null, true)]
    [InlineData(TextureStreamingMode.Streamed, 64, TextureFilter.Linear, false, null, false)]
    [InlineData(TextureStreamingMode.Streamed, 1024, TextureFilter.Linear, true, null, false)]
    public void The_defaults_keep_sprites_pixel_art_and_small_images_whole(TextureStreamingMode mode, int size, TextureFilter filter, bool sprites, int? minimum, bool streams)
    {
        var settings = new TextureStreamingSettings(mode, MinimumMip: minimum);
        var levels = 1 + BitOperations.Log2((uint)size);
        Assert.Equal(streams, settings.Obstacle(size, size, levels, TextureSampling.Default with { Filter = filter }, sprites) is null);
        Assert.NotNull(settings.Obstacle(size, size, 1, TextureSampling.Default, false));
    }

    private string Import(string name, int size)
    {
        // A TGA is a header and the pixels; grey ones need no reordering to its BGRA.
        var path = Path.Combine(_root.FullName, name + ".tga");
        byte[] header = [0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, (byte)size, (byte)(size >> 8), (byte)size, (byte)(size >> 8), 32, 0x28];
        File.WriteAllBytes(path, [.. header, .. Checker(size).Data]);
        return _assets.ImportFile(path);
    }

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);

    [Fact]
    public async Task The_import_settings_reach_the_cooked_file_and_the_list_of_problems()
    {
        var key = Import("wall", 256);
        await Call("asset_import_configure", new { asset = key, streaming = "Streamed", streamingPriority = 2, minimumMip = 1 });
        Assert.Equal(new TextureStreamingSettings(TextureStreamingMode.Streamed, 2, 1), _assets.ImportSettings(key).Streaming);
        using (var stream = _assets.OpenTexture(key, srgb: true)!)
            Assert.Equal(new(TextureStreamingMode.Streamed, 2, 1), CookedTexture.ReadLayout(stream)!.Streaming);
        Assert.Empty(ProjectScan.Import(_assets));

        await Call("asset_import_configure", new { asset = key, mipmaps = false });
        var problem = Assert.Single(ProjectScan.Import(_assets));
        Assert.Equal(key, problem.Asset);
        Assert.Contains("no mip levels", problem.Message, StringComparison.Ordinal);

        await Call("asset_import_configure", new { asset = key, streaming = "Automatic", streamingPriority = 0, minimumMip = -1 });
        Assert.Null(_assets.ImportSettings(key).Streaming);
        await Assert.ThrowsAsync<ArgumentException>(() => Call("asset_import_configure", new { asset = key, streamingPriority = 9 }));
        await Assert.ThrowsAsync<ArgumentException>(() => Call("asset_import_configure", new { asset = key, minimumMip = 15 }));
    }

    [Fact]
    public void A_texture_opens_again_and_again_from_a_folder_and_from_a_pack()
    {
        var key = Import("wall", 128);
        var open = _assets.TextureOpener(key, srgb: true)!;
        var streams = Enumerable.Range(0, 4).AsParallel().Select(_ =>
        {
            using var stream = open();
            Assert.True(stream.CanSeek);
            return CookedTexture.ReadData(stream).Levels[0];
        }).ToArray();
        Assert.All(streams, level => Assert.Equal(streams[0], level));
        Assert.Null(_assets.TextureOpener("missing.tga", srgb: true));
    }

    [Fact]
    public async Task The_wait_of_a_scene_is_saved_and_edited()
    {
        var scene = new Scene();
        Assert.DoesNotContain("textureWaitSeconds", SceneSerializer.Save(scene), StringComparison.OrdinalIgnoreCase);
        scene.Rendering.TextureWaitSeconds = 0;
        Assert.Equal(0, SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null).Rendering.TextureWaitSeconds);
        await Call("presentation_set", new { scene = "Main", textureWaitSeconds = 2.5 });
        Assert.Equal(2.5f, SceneSerializer.Load(File.ReadAllText(Path.Combine(_project.PathOnDisk, "Scenes", "Main.scene.json")), _ => null, _ => null).Rendering.TextureWaitSeconds);
        await Assert.ThrowsAsync<ArgumentException>(() => Call("presentation_set", new { scene = "Main", textureWaitSeconds = 61 }));
    }

    [Fact]
    public async Task Without_a_streamer_the_same_members_answer_at_once()
    {
        var textures = new TextureStreaming(null);
        Assert.False(textures.Available);
        Assert.True(textures.IsSharp);
        Assert.Empty(textures.List());
        textures.Prefetch(default, Vector3.UnitX);
        Assert.True(await textures.WaitUntilSharp());
        textures.Budget = 5;
        Assert.True(textures.HasOwnBudget);
        textures.ResetBudget();
        Assert.False(textures.HasOwnBudget);
        Assert.Throws<ArgumentOutOfRangeException>(() => textures.Budget = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => textures.UploadBytesPerFrame = 10);
        Assert.Throws<ArgumentException>(() => textures.Prefetch(default, default));
    }

    [Fact]
    public void A_new_game_forgets_what_a_script_set()
    {
        var textures = new TextureStreaming(null) { Budget = 5, UploadBytesPerFrame = 64 * 1024, Enabled = false };
        textures.Reset(synchronous: false);
        Assert.Equal((false, 8 * 1024 * 1024, true), (textures.HasOwnBudget, textures.UploadBytesPerFrame, textures.Enabled));
    }

    private const string Setup = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Numerics;
        using System.Threading.Tasks;
        using Vultured;
        using Vultured.Testing;
        namespace Game;
        public sealed class Checks : GameTest
        {
            private readonly List<Texture> _textures = new();
            private const int Whole = 1024 * 1024 * 4;
            /// <summary>A picture of 2 m, square to the camera that looks along -Z.</summary>
            private Texture Hang(string key, Vector3 position)
            {
                var texture = App.LoadTexture(key);
                var node = Scene.Root.Add(new Node(key, App.CreateMesh(MeshData.Plane(2)), App.CreateMaterial(Vector4.One, texture)));
                node.Transform.Position = position;
                node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
                _textures.Add(texture);
                return texture;
            }
            private int Level(Texture texture) => App.Textures.List().Single(found => found.Key == texture.Key).Loaded;
            private void Look(Vector3 from, Vector3 at) { Scene.MainCamera.Position = from; Scene.MainCamera.LookAt(at); }
            private void Limit(long bytes) => App.Textures.Budget = App.Textures.Used - App.Textures.Streamed + bytes;

        """;

    private async Task<string> Play(string body)
    {
        foreach (var name in new[] { "one", "two", "three" })
        {
            var key = Import(name, 1024);
            _assets.SetImportSettings(key, _assets.ImportSettings(key) with { Lossless = true });
        }
        var folder = Path.Combine(_project.PathOnDisk, ScriptSources.TestRoot);
        foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
        File.WriteAllText(Path.Combine(folder, "Checks.cs"), $"{Setup}\n    [Test(Width = 320, Height = 180)] public async Task Streams()\n    {{\n{body}\n    }}\n}}\n");
        var output = Path.Combine(_root.FullName, "results");
        var test = Assert.Single((await GameTestRunner.Run(_project, new(Output: output), CancellationToken.None)).Tests);
        Assert.True(test.Passed, test.Message);
        return output;
    }

    [GraphicsTheory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_script_limits_requests_and_prefetches_textures(bool synchronous) => Play($$"""
            var textures = App.Textures;
            textures.Synchronous = {{(synchronous ? "true" : "false")}};
            foreach (var node in Scene.Root.Children.ToArray()) if (node.Components?.Camera is null) node.Visible = false;
            Look(new(0, 0, 40), default);
            var one = Hang("one.tga", default);
            var two = Hang("two.tga", new(500, 0, 0));
            var three = Hang("three.tga", new(0, 0, 500));
            await Frames(5);
            Assert.True(await textures.WaitUntilSharp(20), "It fits.");
            Assert.True(textures.Available && textures.StreamedCount == 3, $"{textures.StreamedCount} stream.");
            await Until(() => _textures.All(texture => Level(texture) == 0), 20);

            Limit(Whole * 3 / 2);
            await Until(() => textures.Streamed <= Whole * 3 / 2, 20);
            // A picture of 2 m shows on 9 pixels from 40 m away and on hundreds from a step away.
            Look(new(0, 0, 1.2f), default);
            await Frames(10);
            Assert.True(await textures.WaitUntilSharp(20), "The near picture is sharp.");
            Assert.True(Level(one) <= 2, $"The near picture has level {Level(one)}.");

            using (var request = textures.Request(two))
            {
                await Until(() => request.Ready.IsCompleted, 20);
                Assert.True(request.IsReady && Level(two) == 0, "All of the requested texture is there.");
            }
            Limit(Whole / 4);
            await Until(() => textures.Streamed <= Whole / 4, 20);
            Assert.True(Level(two) > 2, $"The texture that was let go has level {Level(two)}.");

            Limit(Whole);
            await Frames(10);
            var before = Level(three);
            textures.Prefetch(new(0, 0, 501.2f), -Vector3.UnitZ, 30);
            Assert.True(await textures.WaitUntilSharp(20), "The place is ready.");
            Assert.True(Level(three) < before && Level(three) <= 2, $"The texture there went from {before} to {Level(three)}.");

            textures.ResetBudget();
            await Until(() => _textures.All(texture => Level(texture) == 0), 20);
            textures.Budget = 0;
            textures.Enabled = false;
            await Frames(20);
            Assert.True(_textures.All(texture => Level(texture) == 0), "Nothing is dropped while streaming is off.");
        """);

    [GraphicsFact]
    public async Task The_picture_blurs_with_the_budget_and_the_debug_view_shows_it()
    {
        var output = await Play("""
            foreach (var node in Scene.Root.Children.ToArray()) if (node.Components?.Camera is null) node.Visible = false;
            Look(new(0, 0, 0.35f), default);
            Hang("one.tga", default);
            Scene.Rendering.DebugView = DebugView.Unlit;
            await Frames(5);
            await Capture("sharp");
            Limit(0);
            await Frames(5);
            await Capture("blurred");
            Scene.Rendering.DebugView = DebugView.TextureStreaming;
            await Frames(5);
            await Capture("missing");
            App.Textures.ResetBudget();
            await Frames(5);
            await Capture("loaded");
        """);
        var pictures = Directory.GetFiles(output, "*.png", SearchOption.AllDirectories)
            .ToDictionary(static file => Path.GetFileNameWithoutExtension(file).Split(' ')[^1], Picture.Load);
        // Black and white squares of two texels turn into grey.
        Assert.True(Contrast(pictures["sharp"]) > 100 && Contrast(pictures["blurred"]) < 25, $"{Contrast(pictures["sharp"])} and {Contrast(pictures["blurred"])}");
        var (missing, loaded) = (Middle(pictures["missing"]), Middle(pictures["loaded"]));
        Assert.True(missing.X > missing.Y + 60 && loaded.Y > loaded.X + 60, $"{missing} and {loaded}");

        static Vector3 Middle(Picture picture)
        {
            var at = (picture.Height / 2 * picture.Width + picture.Width / 2) * 4;
            return new(picture.Rgba[at], picture.Rgba[at + 1], picture.Rgba[at + 2]);
        }

        static int Contrast(Picture picture)
        {
            var row = picture.Height / 2 * picture.Width;
            var values = Enumerable.Range(picture.Width / 3, picture.Width / 3).Select(x => (int)picture.Rgba[(row + x) * 4]).ToArray();
            return values.Max() - values.Min();
        }
    }
}
