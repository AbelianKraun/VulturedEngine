using System.Numerics;
using Vultured.Ui;

namespace Vultured;

/// <summary>Draws a <see cref="PhotoFrame"/>, over the screen as a preview and into the saved picture.</summary>
internal static class PhotoFrameArt
{
    private const float CinemaShape = 2.39f, Caption = 0.028f, Margin = 0.03f;

    /// <summary>The widths of the edge in units of a picture of <paramref name="size"/>.</summary>
    internal static Thickness Edge(PhotoFrame frame, Vector2 size)
    {
        var width = frame.Width * size.Y;
        return frame.Style switch
        {
            PhotoFrameStyle.Border => new(width),
            PhotoFrameStyle.Cinema => new(0, MathF.Max(0, (size.Y - size.X / CinemaShape) / 2)),
            PhotoFrameStyle.Instant => new(width, width, width, width * 4),
            _ => default,
        };
    }

    internal static void Draw(IGuiCanvas canvas, Vector2 size, PhotoFrame frame, Texture? logo)
    {
        var edge = Edge(frame, size);
        // Cinema bands are black whatever the colour of a border would be.
        var color = frame.Style == PhotoFrameStyle.Cinema ? new Vector4(0, 0, 0, 1) : frame.Color;
        Fill(0, 0, size.X, edge.Top);
        Fill(0, size.Y - edge.Bottom, size.X, edge.Bottom);
        Fill(0, edge.Top, edge.Left, size.Y - edge.Top - edge.Bottom);
        Fill(size.X - edge.Right, edge.Top, edge.Right, size.Y - edge.Top - edge.Bottom);

        var margin = Margin * size.Y;
        if (logo is not null)
        {
            var height = frame.LogoSize * size.Y;
            var width = height * logo.Width / MathF.Max(1, logo.Height);
            var left = frame.LogoCorner is PhotoCorner.TopLeft or PhotoCorner.BottomLeft;
            var top = frame.LogoCorner is PhotoCorner.TopLeft or PhotoCorner.TopRight;
            canvas.DrawImage(logo, new(left ? edge.Left + margin : size.X - edge.Right - margin - width,
                top ? edge.Top + margin : size.Y - edge.Bottom - margin - height), new(width, height), new Vector4(1, 1, 1, frame.LogoOpacity));
        }
        if (string.IsNullOrEmpty(frame.Caption)) return;
        var text = Caption * size.Y;
        // On an edge with room for it the text stands on the edge, in a colour that shows there.
        var onEdge = edge.Bottom >= text * 1.4f;
        var bright = !onEdge || Vector3.Dot(new(color.X, color.Y, color.Z), new(0.3f, 0.6f, 0.1f)) < 0.5f;
        canvas.DrawText(frame.Caption, new(edge.Left + margin, onEdge ? size.Y - edge.Bottom / 2 - text * 0.6f : size.Y - edge.Bottom - margin - text),
            text, bright ? new(1, 1, 1, 0.9f) : new(0.12f, 0.12f, 0.12f, 1));

        void Fill(float x, float y, float width, float height)
        {
            if (width > 0 && height > 0) canvas.DrawRect(new(x, y), new(width, height), color);
        }
    }
}
