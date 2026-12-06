using System.Numerics;

namespace Vultured.Player;

internal static class TexturePainting
{
    public static PaintBrush Brush(TextureStroke stroke)
    {
        CheckUv(stroke.From);
        CheckUv(stroke.To);
        if (stroke.Radius > 2048) throw new ArgumentException("Brush radius must not exceed 2048 texels.");
        return new PaintBrush(stroke.Radius, stroke.Hardness, stroke.Opacity, stroke.Color, stroke.Blend);
    }

    public static void Apply(DynamicTexture texture, TextureStroke stroke)
    {
        var brush = Brush(stroke);
        if (stroke.Continue) texture.PaintStroke(stroke.From, stroke.To, brush);
        else texture.PaintAt(stroke.To, brush);
    }

    public static TextureStroke Append(Node node, TextureStroke stroke)
    {
        _ = Brush(stroke);
        var settings = node.Components?.Paint ?? throw new ArgumentException("Attach a paint component to the node first.");
        node.Components = node.Components! with { Paint = settings with { Strokes = [.. settings.Strokes ?? [], stroke] } };
        return stroke;
    }

    private static void CheckUv(Vector2 point)
    {
        if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || point.X is < 0 or > 1 || point.Y is < 0 or > 1)
            throw new ArgumentException("Paint UV coordinates must be finite and between 0 and 1.");
    }
}
