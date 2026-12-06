using System.Numerics;

namespace Vultured.Ui;

/// <summary>
/// What the GUI needs to draw. <see cref="Canvas2D"/> implements it on the GPU; tests record the calls.
/// Coordinates are logical units, colours sRGB 0..1.
/// </summary>
public interface IGuiCanvas
{
    /// <summary>Metrics of the font <see cref="DrawText"/> uses, for measuring and caret placement.</summary>
    IFontMetrics Font { get; }

    void DrawRect(Vector2 position, Vector2 size, Vector4 color);

    void DrawText(string text, Vector2 position, float size, Vector4 color,
        TextAlign align = TextAlign.Left, float maxWidth = float.PositiveInfinity);

    void DrawImage(Texture texture, Vector2 position, Vector2 size, Vector4? tint = null, Vector4? uv = null);

    /// <summary>Optional screen-aligned blur beneath the GUI.</summary>
    void DrawBlurredBackground(Vector2 position, Vector2 size, float opacity = 1f) { }

    /// <summary>Clips everything drawn until the matching <see cref="PopClip"/> to the rectangle, intersected with the current clip.</summary>
    void PushClip(Vector2 position, Vector2 size);

    void PopClip();
}
