using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

// Decals on WebGPU, as Renderer.Decals.cs draws them on desktop: the shared DecalBatcher sorts, culls and bins the
// frame's decals into screen tiles, and every opaque surface applies the decals of its tile before lighting.
internal sealed partial class WebGpuRenderer
{
    /// <summary>
    /// The side of the decal image layers, and the layers per kind: webgpu.js holds the albedo layers, then as many
    /// normal map layers, in one sRGB array.
    /// </summary>
    internal const int DecalImageSize = 128, DecalImageLayers = 32;

    private static readonly DecalBatcher Decals = new();
    private static readonly List<DecalInstance> FrameDecals = [];
    private static LayerCache<Texture> _decalAlbedo = new(DecalImageLayers);
    private static LayerCache<Texture> _decalNormals = new(DecalImageLayers);
    private static bool _decalsShown, _warnedDecalImages;

    /// <summary>
    /// Hands the mesh shader the decals of every loaded scene that reach the view: Decal components, the scenes'
    /// <see cref="Scene.Decals"/> pools and the wet ground around water. Call after the water, whose wet shores it reads.
    /// </summary>
    internal static void DrawDecals(PackedAssets assets, Camera camera, IEnumerable<Scene> scenes, int width, int height)
    {
        FrameDecals.Clear();
        foreach (var scene in scenes) scene.CollectDecals(FrameDecals);
        Decals.Begin(CollectionsMarshal.AsSpan(FrameDecals));
        FrameDecals.Clear();
        _decalAlbedo.BeginFrame();
        _decalNormals.BeginFrame();
        var projection = WebSceneRendering.ViewProjection(camera, (float)width / height);
        var count = Decals.Prepare(projection, camera.Position, uint.MaxValue, yUp: true,
            (texture, normal) => DecalLayer(assets, texture, normal));
        // Empty tile lists stay on the GPU until a decal shows again.
        if (count == 0 && !_decalsShown) return;
        _decalsShown = count > 0;
        DecalList(count, MemoryMarshal.AsBytes(Decals.Visible).ToArray(), MemoryMarshal.AsBytes(Decals.TileWords).ToArray());
    }

    /// <summary>
    /// The decal image layer of a texture, filled at <see cref="DecalImageSize"/> squared when it gets the layer, as on
    /// desktop: later changes to a <see cref="DynamicTexture"/> do not reach it. -1 without a texture (or for a video,
    /// which decals do not show), -2 when every layer of its kind is in use this frame.
    /// </summary>
    private static int DecalLayer(PackedAssets assets, Texture? texture, bool normal)
    {
        if (texture is null or { IsDisposed: true } or VideoTexture) return -1;
        var layer = (normal ? _decalNormals : _decalAlbedo).Acquire(texture, out var assigned);
        if (layer < 0)
        {
            if (!_warnedDecalImages) Log.Warning($"Decals exceeded {DecalImageLayers} distinct textures of one type in a frame.");
            _warnedDecalImages = true;
            return -2;
        }
        if (normal) layer += DecalImageLayers;
        if (assigned) DecalImage(layer, ImagePixels(assets, texture, DecalImageSize));
        return layer;
    }

    /// <summary>The device was replaced: the decal images are gone with it.</summary>
    private static void ForgetDecals()
    {
        _decalAlbedo = new(DecalImageLayers);
        _decalNormals = new(DecalImageLayers);
        _decalsShown = false;
    }

    [JSImport("decals", "vulturedWeb")]
    private static partial void DecalList(int count, byte[] decals, byte[] tiles);
    [JSImport("decalImage", "vulturedWeb")]
    private static partial void DecalImage(int layer, byte[] rgba);
}
