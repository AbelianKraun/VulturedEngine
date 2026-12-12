using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using Vultured.Splines;

namespace Vultured.Web;

/// <summary>
/// Trail ribbons in the browser, as the desktop <c>TrailRenderer</c> draws them: the trails of every loaded scene go through
/// the shared <see cref="TrailBatcher"/>, and the frame's vertices reach WebGPU in one call, drawn as one triangle strip per
/// trail after rain and snow and before the particles. Each ribbon samples its <see cref="TrailEmitter.Texture"/>, uploaded
/// once through <see cref="TextureId"/>, or white.
/// </summary>
internal sealed partial class WebGpuRenderer
{
    private static readonly TrailBatcher Trails = new();
    private static readonly List<TrailEmitter> FrameTrails = [];
    private static int _whiteRibbon;

    /// <summary>Builds the ribbons of every loaded scene seen from <paramref name="camera"/> and hands them to the frame. Returns the vertex count.</summary>
    internal static int DrawTrails(PackedAssets assets, Camera camera, IEnumerable<Scene> scenes)
    {
        FrameTrails.Clear();
        foreach (var scene in scenes) FrameTrails.AddRange(scene.Trails);
        var count = Trails.Prepare(camera, CollectionsMarshal.AsSpan(FrameTrails));
        FrameTrails.Clear();
        if (count == 0) return 0;
        var batches = new int[Trails.Batches.Count * 5];
        for (var i = 0; i < Trails.Batches.Count; i++)
        {
            var (first, length, additive, softness, texture) = Trails.Batches[i];
            ((ReadOnlySpan<int>)[Ribbon(assets, texture), additive ? 1 : 0, first, length, BitConverter.SingleToInt32Bits(softness)])
                .CopyTo(batches.AsSpan(i * 5));
        }
        DrawTrailStrips(MemoryMarshal.AsBytes(Trails.Vertices).ToArray(), MemoryMarshal.AsBytes(batches.AsSpan()).ToArray());
        return count;
    }

    /// <summary>The WebGPU texture of a ribbon; null, and a texture missing from the package, draw white.</summary>
    private static int Ribbon(PackedAssets assets, Texture? texture)
    {
        var id = texture is null ? 0 : TextureId(assets, texture);
        if (id != 0) return id;
        if (_whiteRibbon == 0) _whiteRibbon = AddTexture(1, 1, false, [255, 255, 255, 255]);
        return _whiteRibbon;
    }

    /// <summary>The session ends: the white ribbon texture goes with it.</summary>
    internal static void ReleaseTrailTextures()
    {
        if (_whiteRibbon != 0) ReleaseTexture(_whiteRibbon);
        ForgetTrailTextures();
    }

    private static void ForgetTrailTextures() => _whiteRibbon = 0;

    [JSImport("drawTrails", "vulturedWeb")]
    private static partial void DrawTrailStrips(byte[] vertices, byte[] batches);
}
