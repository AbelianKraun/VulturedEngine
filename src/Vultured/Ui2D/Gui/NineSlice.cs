using System.Numerics;

namespace Vultured.Ui;

/// <summary>One of the nine pieces of a nine-slice: where it goes and which part of the texture it shows.</summary>
/// <param name="Uv">Texture rectangle as (left, top, right, bottom), 0..1.</param>
public readonly record struct SlicePiece(Rect Destination, Vector4 Uv);

/// <summary>
/// A texture drawn as a scalable box: the four corners keep their size, the edges stretch along one
/// axis and the centre in both, so a small image skins a panel or button of any size.
/// </summary>
/// <param name="Border">Width of the fixed border on each side, in texture pixels.</param>
/// <param name="BorderScale">Logical units per texture pixel when drawing the border.</param>
public sealed record NineSlice(Texture Texture, Thickness Border, float BorderScale = 1f)
{
    /// <summary>Colour multiplied with the texture when a panel or button draws this skin as its background.</summary>
    public Vector4 Tint { get; init; } = Vector4.One;

    public void Draw(IGuiCanvas canvas, Rect destination, Vector4 tint)
    {
        Span<SlicePiece> pieces = stackalloc SlicePiece[9];
        Compute(destination, Border * BorderScale, UvBorder(Border, Texture.Width, Texture.Height), pieces);
        foreach (var piece in pieces)
            if (piece.Destination.Width > 0 && piece.Destination.Height > 0)
                canvas.DrawImage(Texture, piece.Destination.Position, piece.Destination.Size, tint, piece.Uv);
    }

    /// <summary>A border in texture pixels as fractions of the texture's width and height.</summary>
    public static Thickness UvBorder(Thickness border, int textureWidth, int textureHeight) =>
        new(border.Left / textureWidth, border.Top / textureHeight, border.Right / textureWidth, border.Bottom / textureHeight);

    /// <summary>
    /// Splits <paramref name="destination"/> into nine pieces, row by row from the top left. When the box is
    /// smaller than its two borders, both borders shrink by the same ratio so the corners still meet.
    /// </summary>
    /// <param name="border">Border on the destination, in logical units.</param>
    /// <param name="uvBorder">Border on the texture, as fractions of its size.</param>
    public static void Compute(Rect destination, Thickness border, Thickness uvBorder, Span<SlicePiece> output)
    {
        if (output.Length < 9) throw new ArgumentException("Needs room for nine pieces.", nameof(output));
        var shrinkX = border.Horizontal > destination.Width && border.Horizontal > 0 ? destination.Width / border.Horizontal : 1f;
        var shrinkY = border.Vertical > destination.Height && border.Vertical > 0 ? destination.Height / border.Vertical : 1f;
        ReadOnlySpan<float> xs = [destination.X, destination.X + border.Left * shrinkX, destination.Right - border.Right * shrinkX, destination.Right];
        ReadOnlySpan<float> ys = [destination.Y, destination.Y + border.Top * shrinkY, destination.Bottom - border.Bottom * shrinkY, destination.Bottom];
        ReadOnlySpan<float> us = [0, uvBorder.Left, 1 - uvBorder.Right, 1];
        ReadOnlySpan<float> vs = [0, uvBorder.Top, 1 - uvBorder.Bottom, 1];
        for (var row = 0; row < 3; row++)
        for (var column = 0; column < 3; column++)
            output[row * 3 + column] = new SlicePiece(
                Rect.FromMinMax(new Vector2(xs[column], ys[row]), new Vector2(xs[column + 1], ys[row + 1])),
                new Vector4(us[column], vs[row], us[column + 1], vs[row + 1]));
    }
}

/// <summary>
/// The default skin, generated in code so the GUI needs no image files: a white rounded square with
/// anti-aliased corners in its alpha, drawn as a nine-slice and tinted with the box colour.
/// </summary>
public static class RoundedMask
{
    /// <summary>Corner radius of the generated texture, in texels. The nine-slice border is this wide.</summary>
    public const int Radius = 16;

    /// <summary>Width and height of the texture: two corners and a two-texel stretchable middle.</summary>
    public const int Size = Radius * 2 + 2;

    /// <summary>RGBA8 pixels, <see cref="Size"/> by <see cref="Size"/>: white, coverage in alpha.</summary>
    public static byte[] Generate()
    {
        var pixels = new byte[Size * Size * 4];
        var half = Size / 2f;
        var inner = half - Radius; // Half-size of the square traced by the corner centres.
        for (var y = 0; y < Size; y++)
        for (var x = 0; x < Size; x++)
        {
            // Distance from the pixel centre to the rounded square's straight core, minus the radius, is the signed edge distance.
            var d = Vector2.Max(Vector2.Abs(new Vector2(x + 0.5f - half, y + 0.5f - half)) - new Vector2(inner), Vector2.Zero);
            var coverage = Math.Clamp(Radius - d.Length() + 0.5f, 0f, 1f);
            var i = (y * Size + x) * 4;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = 255;
            pixels[i + 3] = (byte)MathF.Round(coverage * 255);
        }
        return pixels;
    }

    /// <summary>The mask as a nine-slice whose drawn corners have <paramref name="cornerRadius"/> logical units.</summary>
    public static NineSlice Skin(Texture mask, float cornerRadius) =>
        new(mask, new Thickness(Radius), cornerRadius / Radius);
}
