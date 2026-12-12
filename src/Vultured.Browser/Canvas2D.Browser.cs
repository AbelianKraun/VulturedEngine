using System.Numerics;
using Vultured.Ui;

namespace Vultured;

/// <summary>
/// Immediate-mode 2D drawing over the scene in logical units from the top left, cleared every frame, as on desktop.
/// The browser player lays out text with the same baked-font code and draws it in a WebGPU pass after tone mapping.
/// It uses Inter Regular, shipped with the page, where desktop uses the first system font.
/// </summary>
public sealed class Canvas2D : IGuiCanvas
{
    internal Canvas2D(CanvasGeometry geometry) => Geometry = geometry;

    internal CanvasGeometry Geometry { get; }

    /// <summary>Size of the drawing surface in logical units, updated at the start of each frame.</summary>
    public Vector2 Size => Geometry.Size;

    /// <summary>Framebuffer pixels per logical unit: above 1 on high-DPI displays.</summary>
    public float Scale => Geometry.Scale;

    /// <summary>Metrics of the text font, in units of the text size.</summary>
    public IFontMetrics Font => Geometry.Font;

    /// <summary>Measures text as <see cref="DrawText"/> would lay it out. Returns width and height in logical units.</summary>
    public Vector2 MeasureText(string text, float size, float maxWidth = float.PositiveInfinity) =>
        Geometry.MeasureText(text, size, maxWidth);

    /// <summary>
    /// Draws text. <paramref name="position"/> is the top left of the text for <see cref="TextAlign.Left"/>, the middle
    /// of its top edge for <see cref="TextAlign.Center"/> and the top right for <see cref="TextAlign.Right"/>. With a
    /// finite <paramref name="maxWidth"/> lines wrap, and the box is that wide.
    /// </summary>
    public void DrawText(string text, Vector2 position, float size, Vector4 color, TextAlign align = TextAlign.Left,
        float maxWidth = float.PositiveInfinity) => Geometry.DrawText(text, position, size, color, align, maxWidth);

    public void DrawRect(Vector2 position, Vector2 size, Vector4 color) => Geometry.DrawRect(position, size, color);

    /// <summary>Draws a texture stretched over a rectangle. <paramref name="tint"/> multiplies its colour. The texture must outlive the frames drawn with it.</summary>
    /// <param name="uv">Sub-rectangle of the texture as (left, top, right, bottom) in 0..1. Defaults to the whole image.</param>
    public void DrawImage(Texture texture, Vector2 position, Vector2 size, Vector4? tint = null, Vector4? uv = null) =>
        Geometry.DrawImage(texture, position, size, tint, uv);

    /// <summary>Draws the current output of a view, including changes made by a resize.</summary>
    public void DrawImage(ViewTexture texture, Vector2 position, Vector2 size, Vector4? tint = null, Vector4? uv = null)
    {
        ArgumentNullException.ThrowIfNull(texture);
        Geometry.DrawImage(texture.Image, position, size, tint, uv);
    }

    /// <summary>
    /// Draws the scene behind a rectangle, blurred by <see cref="PostProcessSettings.BackgroundBlurRadius"/> of the active
    /// scene, as on desktop. The player copies the post-processed picture before the canvas pass and blurs it once per
    /// frame for every request. A radius of zero draws nothing.
    /// </summary>
    public void DrawBlurredBackground(Vector2 position, Vector2 size, float opacity = 1f) =>
        Geometry.DrawBlurredBackground(position, size, opacity);

    /// <summary>Clips what is drawn until the matching <see cref="PopClip"/> to a rectangle, intersected with the current clip.</summary>
    public void PushClip(Vector2 position, Vector2 size) => Geometry.PushClip(position, size);

    public void PopClip() => Geometry.PopClip();
}
