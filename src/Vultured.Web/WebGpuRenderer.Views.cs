using System.Runtime.InteropServices.JavaScript;
using Vultured.Player;

namespace Vultured.Web;

/// <summary>
/// Views that render into a <see cref="ViewTexture"/> (Renderer.Views.cs on desktop): each view of the active scene with a
/// <see cref="View.Target"/> draws its camera into the target's <see cref="View.Viewport"/>, before the main view, so a
/// monitor material or a Canvas2D image shows this frame's picture. A view reuses the main view's draws, sun shadow map,
/// lights and environment, and keeps the draws whose node shares a layer with its <see cref="View.LayerMask"/>.
/// </summary>
internal sealed partial class WebGpuRenderer
{
    private static readonly List<View> TargetViews = [];

    /// <summary>Queues every target view of <paramref name="active"/>, in <see cref="View.Order"/> and then registration order.</summary>
    internal static void DrawViews(PackedAssets assets, Scene active)
    {
        WebSceneRendering.TargetViews(active.Views, TargetViews);
        foreach (var view in TargetViews)
        {
            var target = view.Target!;
            if (target.IsDisposed) continue;
            var (left, top, width, height) = view.Viewport.PixelArea(target.Width, target.Height);
            if (width == 0 || height == 0) continue;
            var camera = view.Camera;
            var debugView = BrowserDebugView(DebugViews.Resolve(forced: null, view, active.Rendering));
            var projection = WebSceneRendering.ViewProjection(camera, (float)width / height);
            System.Numerics.Matrix4x4.Invert(projection, out var inverse);
            // No froxel fog or screen-space passes of its own; the w flag marches the clouds per pixel in the sky pass.
            var frame = _frame with
            {
                ViewProjection = projection, InverseViewProjection = inverse, Eye = new(camera.Position, _frame.Eye.W),
                View = WebSceneRendering.Viewport(camera, width, height), FogGrid = default, ScreenSpace = new(0, 0, 0, 1),
                SunColor = _frame.SunColor with { W = (float)debugView },
            };
            // A view is not metered: automatic exposure leaves it at its fixed one.
            var look = Volumes.Blend(active.Rendering, camera.Position);
            var (lut, lutSize) = LutTexture(assets, view.PostProcessing is { } own ? Volumes.Lut(own) : look.Lut);
            var authored = view.PostProcessing is { } settings ? Options.Adjust(settings) : look.PostProcessing;
            // The main view shows the texture and filters it with everything else.
            if (authored.Filter != default) authored = authored with { Filter = default };
            var post = debugView.ShowsData() ? DataPost() : PostUniforms.Create(authored, view.Exposure ?? look.Exposure,
                view.BloomStrength ?? look.BloomStrength, (ulong)_frameNumber, lutSize);
            DrawView(TextureId(assets, target.Image), left, top, width, height, Bytes(frame), Bytes(post), (int)view.LayerMask, lut,
                WeightedTransparency.Applies(look.Transparency, debugView));
        }
    }

    /// <summary>Renders a view into its texture this frame: its area in pixels, frame and post values, layer mask, colour table (0 for none) and whether it averages its transparent layers.</summary>
    [JSImport("drawView", "vulturedWeb")]
    private static partial void DrawView(int texture, int left, int top, int width, int height, byte[] frame, byte[] post, int layerMask, int lut,
        bool weighted);
}
