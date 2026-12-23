using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

/// <summary>
/// Sprites in the browser, as the desktop <c>SpriteRenderer</c> draws them: the Sprite components of every loaded scene go
/// through the shared <see cref="SpriteBatcher"/>, and the frame's instances reach WebGPU in one call, drawn after the
/// transparent meshes and before rain, trails and particles. A run that shares textures and lighting is one instanced draw.
/// </summary>
internal sealed partial class WebGpuRenderer
{
    private static readonly SpriteBatcher Sprites = new();
    private static readonly List<SpriteItem> FrameSprites = [];
    private static int _whiteSprite, _flatSprite;

    /// <summary>Packs the sprites of every loaded scene seen from <paramref name="camera"/> and hands them to the frame. Returns how many are in view and their draws.</summary>
    internal static (int Sprites, int Draws) DrawSprites(PackedAssets assets, Camera camera, SpriteSortMode sort, IEnumerable<Scene> scenes, int width, int height)
    {
        FrameSprites.Clear();
        foreach (var scene in scenes) scene.CollectSprites(FrameSprites);
        var count = Sprites.Prepare(camera, WebSceneRendering.ViewProjection(camera, (float)width / height),
            CollectionsMarshal.AsSpan(FrameSprites), uint.MaxValue, sort);
        FrameSprites.Clear();
        if (Sprites.Batches.Count == 0) return default;
        var batches = new int[Sprites.Batches.Count * 5];
        for (var i = 0; i < Sprites.Batches.Count; i++)
        {
            var (texture, normal, lit, first, length) = Sprites.Batches[i];
            ((ReadOnlySpan<int>)[SpriteImage(assets, texture, ref _whiteSprite, [255, 255, 255, 255]),
                SpriteImage(assets, normal, ref _flatSprite, [128, 128, 255, 255]), lit ? 1 : 0, first, length]).CopyTo(batches.AsSpan(i * 5));
        }
        DrawSpriteInstances(MemoryMarshal.AsBytes(Sprites.Instances).ToArray(), MemoryMarshal.AsBytes(batches.AsSpan()).ToArray());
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
        ForgetSprites();
    }

    private static void ForgetSprites() => (_whiteSprite, _flatSprite) = (0, 0);

    [JSImport("drawSprites", "vulturedWeb")]
    private static partial void DrawSpriteInstances(byte[] instances, byte[] batches);
}
