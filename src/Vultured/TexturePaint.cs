using System.Numerics;

namespace Vultured;

internal static class TexturePaint
{
    // Integer coordinates are texel centers. V=0 is the first row in the CPU copy.
    internal static Vector2 UvToPixel(Vector2 uv, int width, int height)
    {
        if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y)) throw new ArgumentOutOfRangeException(nameof(uv));
        var size = new Vector2(width, height);
        var texel = Vector2.Clamp(uv, Vector2.Zero, Vector2.One) * size - new Vector2(0.5f);
        return Vector2.Clamp(texel, Vector2.Zero, size - Vector2.One);
    }

    internal static int StrokeSteps(Vector2 from, Vector2 to, float radius) =>
        Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(from, to) / (radius * 0.5f)));

    internal static TexelRect Stroke(Span<byte> rgba, int width, int height, bool srgb,
        Vector2 from, Vector2 to, PaintBrush brush, DynamicTexture? owner = null)
    {
        if (from == to) return default;
        var steps = StrokeSteps(from, to, brush.Radius);
        var dirty = default(TexelRect);
        for (var step = 1; step <= steps; step++)
        {
            var center = Vector2.Lerp(from, to, (float)step / steps);
            dirty = dirty.Union(Stamp(rgba, width, height, srgb, center, brush, owner));
        }
        return dirty;
    }

    internal static TexelRect Stamp(Span<byte> rgba, int width, int height, bool srgb, Vector2 center, PaintBrush brush,
        DynamicTexture? owner = null)
    {
        var strength = brush.Opacity * brush.Color.W;
        if (strength == 0) return default;

        int left = (int)MathF.Ceiling(MathF.Max(0, center.X - brush.Radius));
        int right = (int)MathF.Floor(MathF.Min(width - 1, center.X + brush.Radius));
        int top = (int)MathF.Ceiling(MathF.Max(0, center.Y - brush.Radius));
        int bottom = (int)MathF.Floor(MathF.Min(height - 1, center.Y + brush.Radius));
        int minX = right + 1, minY = bottom + 1, maxX = -1, maxY = -1;
        for (var y = top; y <= bottom; y++)
        for (var x = left; x <= right; x++)
        {
            var amount = strength * brush.Coverage(Vector2.Distance(center, new Vector2(x, y)));
            if (amount == 0) continue;
            var pixel = rgba.Slice((y * width + x) * 4, 4);
            var result = Blend(Decode(pixel, srgb), brush.Color, amount, brush.BlendMode);
            var alpha = pixel[3];
            if (!EncodeIfChanged(pixel, result, srgb)) continue;
            if (pixel[3] != alpha) owner?.AlphaChanged(y * width + x, pixel[3] - alpha);
            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }
        return maxX < 0 ? default : new TexelRect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    internal static Vector4 Blend(Vector4 destination, Vector4 color, float amount, PaintBlendMode mode)
    {
        var dst = new Vector3(destination.X, destination.Y, destination.Z);
        var src = new Vector3(color.X, color.Y, color.Z);
        var alpha = destination.W;
        switch (mode)
        {
            case PaintBlendMode.Normal:
                var retained = alpha * (1 - amount);
                var outputAlpha = amount + retained;
                if (outputAlpha == 0) return destination;
                return new Vector4((src * amount + dst * retained) / outputAlpha, outputAlpha);
            case PaintBlendMode.Additive:
                return Vector4.Min(new Vector4(dst + src * amount, alpha + amount), Vector4.One);
            case PaintBlendMode.Multiply:
                return new Vector4(dst * Vector3.Lerp(Vector3.One, src, amount), alpha);
            case PaintBlendMode.Erase:
                return new Vector4(dst, alpha * (1 - amount));
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    private static Vector4 Decode(ReadOnlySpan<byte> pixel, bool srgb)
    {
        if (!srgb) return new Vector4(pixel[0], pixel[1], pixel[2], pixel[3]) / 255f;
        var linear = SrgbToLinear;
        return new Vector4(linear[pixel[0]], linear[pixel[1]], linear[pixel[2]], pixel[3] / 255f);
    }

    private static bool EncodeIfChanged(Span<byte> pixel, Vector4 value, bool srgb)
    {
        var r = Quantize(srgb ? ToSrgb(value.X) : value.X);
        var g = Quantize(srgb ? ToSrgb(value.Y) : value.Y);
        var b = Quantize(srgb ? ToSrgb(value.Z) : value.Z);
        var a = Quantize(value.W);
        if (pixel[0] == r && pixel[1] == g && pixel[2] == b && pixel[3] == a) return false;
        (pixel[0], pixel[1], pixel[2], pixel[3]) = (r, g, b, a);
        return true;
    }

    /// <summary>Linear value of each sRGB byte.</summary>
    internal static readonly float[] SrgbToLinear = [.. Enumerable.Range(0, 256).Select(v => ToLinear(v / 255f))];

    private static byte Quantize(float value) => (byte)MathF.Round(Math.Clamp(value, 0, 1) * 255f);

    private static float ToLinear(float value) =>
        value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);

    internal static float ToSrgb(float value) =>
        value <= 0.0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1 / 2.4f) - 0.055f;
}
