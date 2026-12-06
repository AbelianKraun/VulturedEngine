using System.Numerics;
using System.Runtime.InteropServices;
using Vultured;
using Silk.NET.Maths;
using Silk.NET.Windowing;

const int FrameCount = 8;
var validationUnavailable = false;
var sink = Log.Sink;
Log.Sink = (level, message) =>
{
    validationUnavailable |= level == LogLevel.Warning && message.Contains("VK_LAYER_KHRONOS_validation");
    sink(level, message);
};

using var window = Window.Create(WindowOptions.DefaultVulkan with
{
    Title = "GPU skinning smoke test",
    Size = new Vector2D<int>(480, 360),
    IsVisible = false,
});
window.Initialize();
var cachePath = Path.Combine(AppContext.BaseDirectory, "skinning-smoke-cache.bin");
var gd = new GraphicsDevice(window, validation: true, pipelineCachePath: cachePath);
var presented = 0;
using (gd)
{
    if (validationUnavailable) return 1;
    using var renderer = new Renderer(gd, window);
    var data = SkinnedGltfFixture.Import();
    using var opaque = Model.Create(gd, renderer, data);
    using var masked = Model.Create(gd, renderer, data);
    using var cutout = new Texture(gd, 2, 1, [255, 255, 255, 0, 255, 255, 255, 255], name: "Smoke cutout");
    var maskedMaterial = renderer.CreateMaterial(cutout, new Vector4(.2f, .8f, .4f, 1));
    maskedMaterial.AlphaMode = AlphaMode.Mask;
    maskedMaterial.AlphaCutoff = .5f;
    masked.FindNode("Ribbon")!.Material = maskedMaterial;
    var secondPose = new SkinPose(opaque.Skeletons[0]);
    var ribbon = opaque.FindNode("Ribbon")!;
    var second = new RenderItem(ribbon.Mesh!, ribbon.Material!, Matrix4x4.CreateTranslation(0, .05f, 0)) { Skin = secondPose };
    using var ground = Mesh.Create(gd, MeshData.Plane(12));
    using var white = Texture.SolidColor(gd, Vector4.One);
    var groundMaterial = renderer.CreateMaterial(white, new Vector4(.45f, .45f, .45f, 1));

    var scene = new Scene();
    opaque.Root.Transform.Position = new Vector3(-1, .05f, 0);
    masked.Root.Transform.Position = new Vector3(1, .05f, 0);
    scene.Root.Add(opaque.Root);
    scene.Root.Add(masked.Root);
    scene.Root.Add(new Node("Ground") { Mesh = ground, Material = groundMaterial });
    scene.Camera.Position = new Vector3(0, 2, 6);
    scene.Camera.LookAt(new Vector3(0, .9f, 0));
    var items = new List<RenderItem>();
    for (var frame = 0; frame < FrameCount; frame++)
    {
        window.DoEvents();
        opaque.SampleAnimation(data.Animations[0], frame / (float)FrameCount);
        masked.SampleAnimation(data.Animations[0], 1 - frame / (float)FrameCount, loop: false);
        secondPose.Sample(data.Animations[0], .25f + frame / (float)FrameCount);
        scene.CollectRenderItems(items);
        var expected = items.Count;
        if (frame >= 2)
        {
            // Introduce another pose for the same mesh after both frame slots were used.
            items.Insert(items.FindIndex(item => ReferenceEquals(item.Mesh, second.Mesh)) + 1, second);
            expected++;
        }
        if (!renderer.DrawFrame(scene.Camera, scene.Lighting, scene.Rendering, [], [], CollectionsMarshal.AsSpan(items))) continue;
        if (renderer.Stats.Drawn != expected || renderer.Stats.ShadowCasters != expected)
            throw new InvalidOperationException($"Expected {expected} visible items and shadow casters, got {renderer.Stats}.");
        presented++;
    }

    Console.WriteLine($"GPU: {gd.AdapterName}");
}

Console.WriteLine($"Presented frames: {presented}, Vulkan validation errors: {gd.ValidationErrorCount}");
return presented == FrameCount && gd.ValidationErrorCount == 0 ? 0 : 1;
