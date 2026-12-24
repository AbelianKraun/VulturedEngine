using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using Vultured.Player;

namespace Vultured.Web;

/// <summary>Draws the World canvases that changed into their textures, before the frame's scene passes, as the desktop's painter does.</summary>
internal sealed class WebWorldCanvasPainter(PackedAssets assets, CanvasGeometry screen) : IWorldCanvasPainter
{
    public void Paint(WorldCanvas canvas) => WebGpuRenderer.PaintWorldCanvas(assets, screen, canvas);
}

internal sealed partial class WebGpuRenderer
{
    internal static void PaintWorldCanvas(PackedAssets assets, CanvasGeometry screen, WorldCanvas canvas)
    {
        var texture = canvas.Prepare(static (width, height) =>
            (new CanvasTexture(width, height), new Material(new SurfaceSettings { Metallic = 0 })));
        UploadCanvasAtlas(screen);
        DrawCanvasTexture(TextureId(assets, texture), MemoryMarshal.AsBytes(canvas.Geometry.VertexSpan).ToArray(),
            PackBatches(assets, canvas.Geometry, texture.Width, texture.Height), canvas.Geometry.Scale, Bytes(canvas.Settings.Background), canvas.IsTranslucent);
    }

    /// <summary>Draws the canvas of <paramref name="node"/>. True when it is on the node's mesh, which then draws nothing else.</summary>
    private bool DrawWorldCanvas(Node node, Camera camera)
    {
        if (node.Components?.WorldCanvas is null || node.Runtime.WorldCanvas is not { Material: { } material, Texture: { } texture } canvas) return false;
        var onMesh = canvas.MeshMaterial is not null;
        if ((onMesh ? node.MeshRenderer?.Mesh : canvas.Quad) is not { IsDisposed: false, IndexCount: > 0 } mesh) return onMesh;
        var maps = new RuntimeMaps(texture, null, null, canvas.Settings.Shading == WorldCanvasShading.Emissive ? texture : null);
        var part = mesh.AssetKey is { } key ? ResolvePart(key) : null;
        if (part is { Mesh: 0 }) part.Mesh = Upload(part.Data);
        DrawPart(part?.Mesh ?? ScriptMesh(mesh), part?.Bounds ?? mesh.LocalBox, false, null, material.Surface, node.WorldMatrix, [], camera, "",
            maps, node.LayerMask, LightChannels.Of(node), lod: onMesh ? LodRanges.Of(node.MeshRenderer!, mesh) : default);
        return onMesh;
    }

    [JSImport("addCanvasTexture", "vulturedWeb")]
    private static partial int AddCanvasTexture(int width, int height);
    [JSImport("drawCanvasTexture", "vulturedWeb")]
    private static partial void DrawCanvasTexture(int texture, byte[] vertices, byte[] batches, float scale, byte[] background, bool translucent);
}
