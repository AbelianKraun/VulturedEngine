using System.Runtime.InteropServices.JavaScript;
using Vultured.Player;

namespace Vultured.Web;

/// <summary>
/// Script textures in the browser. Every <see cref="Texture"/> a pass draws (an image of the game package from
/// <c>App.LoadTexture</c>, pixels a script supplied, a <see cref="DynamicTexture"/> or a video's <see cref="VideoTexture"/>) gets one WebGPU texture, shared
/// by every scene, material, particle batch, water surface and Canvas2D image. It uploads at its first draw, and a
/// dynamic texture then sends only the rectangles that changed. At the end of each frame the player frees disposed
/// textures and the dynamic textures no pass drew; a dynamic texture drawn again uploads again whole.
/// </summary>
internal sealed partial class WebGpuRenderer
{
    private static readonly Dictionary<Texture, int> ScriptTextures = new(ReferenceEqualityComparer.Instance);
    private static readonly HashSet<Texture> DrawnTextures = new(ReferenceEqualityComparer.Instance);
    private static readonly List<Texture> ReleasedTextures = [];

    /// <summary>The WebGPU texture of <paramref name="texture"/>, or 0 (white) when it is disposed or its image is not in the package.</summary>
    internal static int TextureId(PackedAssets assets, Texture texture)
    {
        if (texture.IsDisposed) return 0;
        DrawnTextures.Add(texture);
        var dynamic = texture as DynamicTexture;
        if (!ScriptTextures.TryGetValue(texture, out var id))
        {
            ScriptTextures[texture] = id = texture switch
            {
                DynamicTexture => AddDynamicTexture(texture.Width, texture.Height, texture.Srgb),
                VideoTexture video => AddVideoTexture(video.VideoId),
                ViewImage => AddViewTexture(texture.Width, texture.Height),
                CanvasTexture => AddCanvasTexture(texture.Width, texture.Height),
                { AssetKey: { } key } => UploadAsset(assets, key, texture.Kind, texture.Sampling),
                _ => AddTexture(texture.Width, texture.Height, texture.Srgb, texture.Pixels!, texture.Sampling),
            };
            dynamic?.Dirty.Clear();
            dynamic?.Dirty.Add(new TexelRect(0, 0, texture.Width, texture.Height));
        }
        if (dynamic is not null && Pack(dynamic, 0)) WriteDynamicTexture(id, [.. _rects], _upload.AsSpan(0, _uploadLength).ToArray());
        return id;
    }

    /// <summary>Uploads an image of the package, cooked as KTX2 or copied raw (PNG, JPEG); 0 with a warning when it is missing.</summary>
    private static int UploadAsset(PackedAssets assets, string key, BuildAssetKind kind, TextureSampling sampling)
    {
        using var stream = assets.OpenTexture(key, kind);
        if (stream is null)
        {
            Log.Warning($"Texture '{key}' is not in the game package: it draws as white.");
            return 0;
        }
        long position = stream.CanSeek ? stream.Position : 0;
        if (CookedTexture.ReadData(stream, out var prefix) is { } data) return UploadCooked(data.WithSampling(sampling), kind);
        var image = CookedTexture.ReadRaster(stream, position, prefix);
        return AddTexture(image.Width, image.Height, kind == BuildAssetKind.Color, image.Data, sampling);
    }

    /// <summary>Once a frame, after every pass: frees disposed textures and the dynamic textures no pass drew.</summary>
    private static void ReleaseUnusedTextures()
    {
        foreach (var texture in ScriptTextures.Keys)
            if (texture.IsDisposed || (texture is DynamicTexture && !DrawnTextures.Contains(texture))) ReleasedTextures.Add(texture);
        foreach (var texture in ReleasedTextures)
            if (ScriptTextures.Remove(texture, out var id) && id != 0) ReleaseTexture(id);
        ReleasedTextures.Clear();
        DrawnTextures.Clear();
    }

    /// <summary>The session ends: every script texture's GPU copy goes with it.</summary>
    internal static void ReleaseScriptTextures()
    {
        foreach (var id in ScriptTextures.Values)
            if (id != 0) ReleaseTexture(id);
        ForgetScriptTextures();
    }

    /// <summary>The device was replaced: each texture uploads again whole at its next draw.</summary>
    private static void ForgetScriptTextures()
    {
        ScriptTextures.Clear();
        DrawnTextures.Clear();
    }

    /// <summary>A texture that is the video element's frame copy, which the renderer refreshes once per frame.</summary>
    [JSImport("addVideoTexture", "vulturedWeb")]
    private static partial int AddVideoTexture(string video);
    /// <summary>A texture a view renders into: black until its first frame, sampled as sRGB.</summary>
    [JSImport("addViewTexture", "vulturedWeb")]
    private static partial int AddViewTexture(int width, int height);
    [JSImport("addDynamicTexture", "vulturedWeb")]
    private static partial int AddDynamicTexture(int width, int height, bool srgb);
    [JSImport("writeDynamicTexture", "vulturedWeb")]
    private static partial void WriteDynamicTexture(int texture, int[] rects, byte[] rgba);
}
