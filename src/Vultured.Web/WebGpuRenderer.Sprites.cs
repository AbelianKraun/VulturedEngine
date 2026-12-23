using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

/// <summary>
/// Sprites and tilemaps in the browser, as the desktop <c>SpriteRenderer</c> draws them: the components of every loaded
/// scene go through the shared <see cref="SpriteBatcher"/>, and the frame's instances reach WebGPU in one call, drawn after
/// the transparent meshes and before rain, trails and particles. A run that shares textures and lighting is one instanced
/// draw. A tilemap chunk uploads once and is one draw a frame.
/// </summary>
internal sealed partial class WebGpuRenderer
{
    private static readonly SpriteBatcher Sprites = new();
    private static readonly List<SpriteItem> FrameSprites = [];
    private static readonly List<TilemapItem> FrameTilemaps = [];
    private static readonly TileChunkBuffers<int> TileChunks = new(
        static mesh => AddSpriteChunk(MemoryMarshal.AsBytes(mesh.Tiles.AsSpan()).ToArray()), ReleaseSpriteChunk);
    private static int _whiteSprite, _flatSprite;

    /// <summary>Packs the sprites of every loaded scene seen from <paramref name="camera"/> and hands them to the frame. Returns how many are in view and their draws.</summary>
    internal static (int Sprites, int Draws) DrawSprites(PackedAssets assets, Camera camera, SpriteSortMode sort, IEnumerable<Scene> scenes, int width, int height)
    {
        FrameSprites.Clear();
        foreach (var scene in scenes)
        {
            scene.CollectSprites(FrameSprites);
            scene.CollectTilemaps(FrameTilemaps);
        }
        TileChunks.Sweep();
        var count = Sprites.Prepare(camera, WebSceneRendering.ViewProjection(camera, (float)width / height),
            CollectionsMarshal.AsSpan(FrameSprites), CollectionsMarshal.AsSpan(FrameTilemaps), uint.MaxValue, sort);
        FrameSprites.Clear();
        FrameTilemaps.Clear();
        if (Sprites.Batches.Count == 0) return default;
        var batches = new int[Sprites.Batches.Count * 7];
        for (var i = 0; i < Sprites.Batches.Count; i++)
        {
            var (texture, normal, lit, first, length, chunk, space) = Sprites.Batches[i];
            ((ReadOnlySpan<int>)[SpriteImage(assets, texture, ref _whiteSprite, [255, 255, 255, 255]),
                SpriteImage(assets, normal, ref _flatSprite, [128, 128, 255, 255]), lit ? 1 : 0, first, length,
                chunk is null ? 0 : TileChunks.Get(chunk), space]).CopyTo(batches.AsSpan(i * 7));
        }
        // Six vec4 each: the four rows of the matrix, the tint, and the normal map strength.
        var spaces = new float[Sprites.Spaces.Count * 24];
        for (var i = 0; i < Sprites.Spaces.Count; i++)
        {
            var space = Sprites.Spaces[i];
            MemoryMarshal.Write(MemoryMarshal.AsBytes(spaces.AsSpan(i * 24, 21)), in space);
        }
        DrawSpriteInstances(MemoryMarshal.AsBytes(Sprites.Instances).ToArray(), MemoryMarshal.AsBytes(batches.AsSpan()).ToArray(),
            MemoryMarshal.AsBytes(spaces.AsSpan()).ToArray());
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
    private static partial void DrawSpriteInstances(byte[] instances, byte[] batches, byte[] spaces);
    [JSImport("addSpriteChunk", "vulturedWeb")]
    private static partial int AddSpriteChunk(byte[] instances);
    [JSImport("releaseSpriteChunk", "vulturedWeb")]
    private static partial void ReleaseSpriteChunk(int chunk);
}
