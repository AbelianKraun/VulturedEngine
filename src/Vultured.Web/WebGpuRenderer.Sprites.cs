using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

/// <summary>
/// Sprites and tilemaps in the browser, as the desktop <c>SpriteRenderer</c> draws them: the components of every loaded
/// scene go through the shared <see cref="SpriteBatcher"/> and <see cref="Light2DPacker"/>, and the frame's instances reach WebGPU in one call, drawn after
/// the transparent meshes and before rain, trails and particles. A run that shares textures and lighting is one instanced
/// draw. A tilemap chunk uploads once and is one draw a frame.
/// </summary>
internal sealed partial class WebGpuRenderer
{
    private static readonly SpriteBatcher Sprites = new();
    private static readonly List<SpriteItem> FrameSprites = [];
    private static readonly List<TilemapItem> FrameTilemaps = [];
    private static readonly Lights2DFrame FrameLights2D = new();
    private static readonly Light2DPacker Lights2D = new();
    /// <summary>Numbers of a batch in the call to JavaScript.</summary>
    private const int BatchFields = 10;
    private static readonly TileChunkBuffers<int> TileChunks = new(
        static mesh => AddSpriteChunk(MemoryMarshal.AsBytes(mesh.Tiles.AsSpan()).ToArray()), ReleaseSpriteChunk);
    private static int _whiteSprite, _flatSprite;

    /// <summary>Packs the sprites of every loaded scene seen from <paramref name="camera"/> and hands them to the frame. Returns how many are in view and their draws.</summary>
    internal static (int Sprites, int Draws) DrawSprites(PackedAssets assets, Camera camera, SceneRendering rendering, IEnumerable<Scene> scenes, int width, int height)
    {
        FrameSprites.Clear();
        FrameLights2D.Clear();
        foreach (var scene in scenes)
        {
            scene.CollectSprites(FrameSprites);
            scene.CollectTilemaps(FrameTilemaps);
            scene.CollectLights2D(FrameLights2D);
        }
        TileChunks.Sweep();
        var viewProjection = WebSceneRendering.ViewProjection(camera, (float)width / height);
        if (FrameSprites.Exists(static item => item.Settings.Lit) || FrameTilemaps.Exists(static item => item.Settings.Lit))
            Lights2D.Prepare(camera, viewProjection, FrameLights2D, uint.MaxValue, texture => ImageLayer(assets, texture));
        else Lights2D.Clear();
        var count = Sprites.Prepare(camera, viewProjection,
            CollectionsMarshal.AsSpan(FrameSprites), CollectionsMarshal.AsSpan(FrameTilemaps), uint.MaxValue, rendering.SpriteSort, Lights2D.LayerCodes);
        FrameSprites.Clear();
        FrameTilemaps.Clear();
        if (Sprites.Batches.Count == 0) return default;
        var batches = new int[Sprites.Batches.Count * BatchFields];
        for (var i = 0; i < Sprites.Batches.Count; i++)
        {
            var (texture, normal, lit, first, length, chunk, space, emission, blend, skin) = Sprites.Batches[i];
            ((ReadOnlySpan<int>)[SpriteImage(assets, texture, ref _whiteSprite, [255, 255, 255, 255]),
                SpriteImage(assets, normal, ref _flatSprite, [128, 128, 255, 255]), lit ? 1 : 0, first, length,
                chunk is null ? 0 : TileChunks.Get(chunk), space,
                SpriteImage(assets, emission, ref _whiteSprite, [255, 255, 255, 255]), (int)blend, skin ? 1 : 0]).CopyTo(batches.AsSpan(i * BatchFields));
        }
        // Six vec4 each: the four rows of the matrix, the tint, and the normal map strength with the layer's code.
        var spaces = new float[Sprites.Spaces.Count * 24];
        for (var i = 0; i < Sprites.Spaces.Count; i++)
        {
            var space = Sprites.Spaces[i];
            MemoryMarshal.Write(MemoryMarshal.AsBytes(spaces.AsSpan(i * 24, 22)), in space);
        }
        DrawSpriteInstances(MemoryMarshal.AsBytes(Sprites.Instances).ToArray(), MemoryMarshal.AsBytes(batches.AsSpan()).ToArray(),
            MemoryMarshal.AsBytes(spaces.AsSpan()).ToArray(), [.. MemoryMarshal.AsBytes<uint>([(uint)Lights2D.Lights.Length,
                rendering.SpriteLighting == SpriteLighting.Lights2DOnly ? 1u : 0u, rendering.Tier.Light2DSamples.Search, rendering.Tier.Light2DSamples.Penumbra]), .. MemoryMarshal.AsBytes(Lights2D.Lights)],
            MemoryMarshal.AsBytes(Lights2D.Points).ToArray(), MemoryMarshal.AsBytes(Lights2D.Edges).ToArray(),
            MemoryMarshal.AsBytes(Sprites.SkinVertices).ToArray(), MemoryMarshal.AsBytes(Sprites.SkinIndices).ToArray(), MemoryMarshal.AsBytes(Sprites.SkinData).ToArray());
        return (count, Sprites.Batches.Count);
    }

    /// <summary>The WebGPU texture of an image; null, and one missing from the package, use a single texel of <paramref name="fallback"/>.</summary>
    private static int SpriteImage(PackedAssets assets, Texture? texture, ref int shared, byte[] fallback)
    {
        var id = texture is null ? 0 : TextureId(assets, texture);
        if (id != 0) return id;
        if (shared == 0) shared = AddTexture(1, 1, false, fallback);
        return shared;
    }

    /// <summary>The session ends: the white and flat textures go with it.</summary>
    internal static void ReleaseSprites()
    {
        if (_whiteSprite != 0) ReleaseTexture(_whiteSprite);
        if (_flatSprite != 0) ReleaseTexture(_flatSprite);
        TileChunks.Clear();
        ForgetSprites();
    }

    private static void ForgetSprites()
    {
        (_whiteSprite, _flatSprite) = (0, 0);
        TileChunks.Forget();
    }

    [JSImport("drawSprites", "vulturedWeb")]
    private static partial void DrawSpriteInstances(byte[] instances, byte[] batches, byte[] spaces, byte[] lights, byte[] outlines, byte[] edges,
        byte[] skinVertices, byte[] skinIndices, byte[] skinData);
    [JSImport("addSpriteChunk", "vulturedWeb")]
    private static partial int AddSpriteChunk(byte[] instances);
    [JSImport("releaseSpriteChunk", "vulturedWeb")]
    private static partial void ReleaseSpriteChunk(int chunk);
}
