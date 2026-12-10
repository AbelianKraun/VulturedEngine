using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using StbImageSharp;

namespace Vultured;

public sealed class BuildPipelineTests
{
    [Fact]
    public void SceneAndAnimatedMeshRoundTrip()
    {
        var scene = SceneEditing.NewScene(demo: true);
        scene.Root.Children[0].Components = new() { Animator = new() { Asset = "ribbon.glb" } };
        scene.Rendering.Exposure = 0.72f;
        using var buffer = new MemoryStream();
        CookedDocument.WriteScene(buffer, scene);
        Assert.NotEqual((byte)'{', buffer.GetBuffer()[0]);
        buffer.Position = 0;
        var loaded = CookedDocument.ReadScene(buffer);
        Assert.Equal(scene.Root.Children[0].Id, loaded.Root.Children[0].Id);
        Assert.Equal("ribbon.glb", loaded.Root.Children[0].Components!.Animator!.Asset);
        Assert.Equal(scene.Rendering.Exposure, loaded.Rendering.Exposure);

        var model = SkinnedGltfFixture.Import();
        var source = model.Meshes[0].Primitives[0].Data;
        source.LightmapUvs = source.Vertices.Select(vertex => vertex.TexCoord * 0.5f + new Vector2(0.25f)).ToArray();
        buffer.SetLength(0);
        CookedDocument.WriteModel(buffer, model);
        buffer.Position = 0;
        var restored = CookedDocument.ReadModel(buffer);
        var target = restored.Meshes[0].Primitives[0].Data;
        Assert.Equal(source.LightmapUvs, target.LightmapUvs);
        Assert.Equal(source.Vertices, target.Vertices);
        Assert.Equal(source.SkinWeights, target.SkinWeights);
        Assert.Equal(source.Indices, target.Indices);
        Assert.Equal(model.Skins[0].InverseBindMatrices, restored.Skins[0].InverseBindMatrices);
        Assert.Equal(model.Animations[0].Duration, restored.Animations[0].Duration);
        Assert.IsType<RotationChannel>(restored.Animations[0].Channels.First(channel => channel.Path == AnimationPath.Rotation));
    }

    [Theory]
    [InlineData(true, false, false, 146)]
    [InlineData(false, false, false, 145)]
    [InlineData(true, true, false, 141)]
    [InlineData(false, false, true, 37)]
    public void Ktx2RoundTripsOddDimensions(bool opaque, bool normal, bool lossless, int format)
    {
        const int width = 5, height = 7;
        var image = new ImageResult { Width = width, Height = height, Data = new byte[width * height * 4] };
        for (var i = 0; i < image.Data.Length; i += 4)
        {
            image.Data[i] = 128;
            image.Data[i + 1] = 128;
            image.Data[i + 2] = 255;
            image.Data[i + 3] = opaque ? (byte)255 : (byte)77;
        }
        using var buffer = new MemoryStream();
        CookedTexture.Write(buffer, image, opaque && !normal, normal, lossless);
        Assert.Equal(format, BinaryPrimitives.ReadInt32LittleEndian(buffer.GetBuffer().AsSpan(12)));
        buffer.Position = 0;
        var stored = CookedTexture.ReadData(buffer);
        Assert.Equal(3, stored.Levels.Length);
        Assert.Equal(2 * 3 * 4, stored.DecodeLevel(1).Length);
        Assert.Equal(4, stored.DecodeLevel(2).Length);
        var restored = stored.DecodeBase();
        Assert.Equal((width, height), (restored.Width, restored.Height));
        for (var i = 0; i < image.Data.Length; i++)
            Assert.InRange(Math.Abs(image.Data[i] - restored.Data[i]), 0, lossless ? 0 : 6);
    }

    [Fact]
    public void DependencyGraphTracksTextureRolesAndExplicitReferences()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Textured"));
        node.Components = new()
        {
            MeshRenderer = new() { Mesh = "glb:terrain.glb#0", Material = "glb:terrain.glb#0" },
            Surface = new() { Albedo = "shared.png", NormalMap = "shared.png" },
            Paint = new() { Source = "source.png" },
            Video = new() { File = "media/video.avi" },
        };
        scene.Rendering.SkyboxKey = "sky.hdr";
        var entries = BuildDependencies.ForScene(scene).Select(asset => asset.Entry).Order().ToArray();
        Assert.Equal(["assets/media/video.avi", "native/color/shared.png.easset", "native/native/sky.hdr.easset",
            "native/native/terrain.glb.easset", "native/normal/shared.png.easset", "native/pixels/source.png.easset"], entries);
    }

    [Fact]
    public void PackStreamsIndependentlyAndCacheKeysIncludeContentAndRecipe()
    {
        var folder = Directory.CreateTempSubdirectory("vultured-cook-tests-");
        try
        {
            var cache = new CookCache(folder.FullName);
            string Cook(string recipe, params byte[] bytes)
            {
                using var input = new MemoryStream(bytes);
                return cache.Get(recipe, input, (source, target) => source.CopyTo(target));
            }
            var first = Cook("Color", 10, 11);
            Assert.Equal(first, Cook("Color", 10, 11));
            Assert.NotEqual(first, Cook("Normal", 10, 11));
            var changed = Cook("Color", 12, 13);
            Assert.NotEqual(first, changed);
            Assert.Equal((1, 3), (cache.Hits, cache.Misses));

            var file = Path.Combine(folder.FullName, "game.pack");
            AssetPack.Write(file, new Dictionary<string, string> { ["First"] = first, ["Second"] = changed }, default);
            using var pack = new AssetPack(file);
            using var a = pack.Open("First");
            using var b = pack.Open("Second");
            Assert.Equal(10, a.ReadByte());
            Assert.Equal(12, b.ReadByte());
            Assert.Equal(11, a.ReadByte());
            Assert.Equal(-1, a.ReadByte());
            Assert.Equal(13, b.ReadByte());
            Assert.False(pack.Contains("Unused"));
            Assert.Throws<FileNotFoundException>(() => pack.Open("Unused"));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task BehaviourQueuesAdditiveUnloadAndReplace()
    {
        var active = new Dictionary<string, Scene>();
        using var loading = new SceneLoading(["Main", "Detail", "Final"], name =>
            new Scene { Root = { Name = name } }, (name, scene, mode) =>
            {
                if (mode == SceneLoadMode.Replace) active.Clear();
                active.Add(name, scene);
            }, name => active.Remove(name));
        var game = new AppServices(null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!)
            { SceneLoader = loading };
        var behaviour = new TransitionScript { App = game };
        behaviour.Start();
        loading.Update();
        await behaviour.Request.WaitAsync(System.TimeSpan.FromSeconds(30));
        Assert.Equal("Main", active["Main"].Root.Name);

        behaviour.Select(SceneLoadMode.Additive, "Detail");
        loading.Update();
        Assert.Equal("Detail", loading.Loading);
        await Finish();
        Assert.Equal("Main", loading.Active);
        Assert.Equal(2, active.Count);

        behaviour.Remove("Detail");
        loading.Update();
        await behaviour.Request;
        Assert.False(active.ContainsKey("Detail"));

        behaviour.Select(SceneLoadMode.Replace, "Final");
        await Finish();
        Assert.Equal("Final", loading.Active);
        Assert.Equal("Final", Assert.Single(active).Value.Root.Name);

        async Task Finish()
        {
            using var timeout = new CancellationTokenSource(System.TimeSpan.FromSeconds(30));
            while (!behaviour.Request.IsCompleted)
            {
                loading.Update();
                await Task.Delay(1, timeout.Token);
            }
            await behaviour.Request;
        }
    }

    private sealed class TransitionScript : Behaviour
    {
        public Task Request { get; private set; } = Task.CompletedTask;
        public override void Start() => Request = App.Scenes.Load("Main");
        public void Select(SceneLoadMode mode, string name) => Request = App.Scenes.LoadAsync(name, mode);
        public void Remove(string name) => Request = App.Scenes.Unload(name);
    }
}
