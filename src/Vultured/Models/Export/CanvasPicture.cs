using System.Numerics;

namespace Vultured;

/// <summary>Draws a World canvas on the CPU, for a file that keeps its picture: the same triangles and blending as in its texture.</summary>
internal static class CanvasPicture
{
    /// <summary>The canvas as it looks now, as RGBA in sRGB with the alpha apart from the colour.</summary>
    /// <param name="read">The RGBA pixels of a texture on the canvas, or null where there are none to read; the image is then left out.</param>
    public static byte[] Draw(WorldCanvas canvas, Func<Texture, byte[]?> read)
    {
        var settings = canvas.Settings;
        var (width, height) = (settings.PixelWidth, settings.PixelHeight);
        var geometry = canvas.Layout();
        var background = settings.Background;
        var alpha = Math.Clamp(background.W, 0, 1);
        var pixels = new Vector4[width * height];
        Array.Fill(pixels, new Vector4(Linear(background.X), Linear(background.Y), Linear(background.Z), 1) * alpha);

        var images = new Dictionary<Texture, Image?>(ReferenceEqualityComparer.Instance);
        var font = geometry.Font;
        var atlas = new Image(font.Pixels, font.Width, font.Height);
        foreach (var batch in geometry.Batches)
        {
            if (batch.VertexCount == 0 || batch.Backdrop) continue;
            var image = atlas;
            if (batch.Image is { } texture)
            {
                if (!images.TryGetValue(texture, out var known))
                    images[texture] = known = read(texture) is { } rgba && rgba.Length == texture.Width * texture.Height * 4 ? new(rgba, texture.Width, texture.Height) : null;
                if (known is null) continue;
                image = known.Value;
            }
            var (left, top, across, down) = geometry.Scissor(batch, width, height);
            for (var first = batch.FirstVertex; first + 2 < batch.FirstVertex + batch.VertexCount; first += 3)
                Fill(geometry.Vertices[first], geometry.Vertices[first + 1], geometry.Vertices[first + 2], image, left, top, left + across, top + down);
        }

        var result = new byte[pixels.Length * 4];
        for (var index = 0; index < pixels.Length; index++)
        {
            var color = pixels[index];
            for (var channel = 0; channel < 3; channel++)
                result[index * 4 + channel] = Byte(color.W > 0 ? GltfImages.ToSrgb(MathF.Min(color[channel] / color.W, 1)) : 0);
            result[index * 4 + 3] = Byte(color.W);
        }
        return result;

        void Fill(in CanvasVertex a, in CanvasVertex b, in CanvasVertex c, in Image image, int minX, int minY, int maxX, int maxY)
        {
            var (p, q, r) = (a.Position * geometry.Scale, b.Position * geometry.Scale, c.Position * geometry.Scale);
            var area = Cross(q - p, r - p);
            if (MathF.Abs(area) < 1e-9f) return;
            var (low, high) = (Vector2.Min(p, Vector2.Min(q, r)), Vector2.Max(p, Vector2.Max(q, r)));
            (minX, minY) = (Math.Max(minX, (int)MathF.Floor(low.X)), Math.Max(minY, (int)MathF.Floor(low.Y)));
            (maxX, maxY) = (Math.Min(maxX, (int)MathF.Ceiling(high.X)), Math.Min(maxY, (int)MathF.Ceiling(high.Y)));
            var (colorA, colorB, colorC) = (Color(a.Color), Color(b.Color), Color(c.Color));
            var sign = MathF.Sign(area);
            for (var y = minY; y < maxY; y++)
            for (var x = minX; x < maxX; x++)
            {
                var at = new Vector2(x + 0.5f, y + 0.5f);
                var (u, v, w) = (Edge(q, r, at), Edge(r, p, at), Edge(p, q, at));
                if (u < 0 || v < 0 || w < 0) continue;
                var (partA, partB, partC) = (u * sign / area, v * sign / area, w * sign / area);
                var source = (colorA * partA + colorB * partB + colorC * partC) * image.Sample(a.Uv * partA + b.Uv * partB + c.Uv * partC);
                ref var target = ref pixels[y * width + x];
                target = new Vector4(source.X * source.W, source.Y * source.W, source.Z * source.W, source.W) + target * (1 - source.W);
            }

            // Negative outside. A pixel on an edge that two triangles share belongs to one of them, or both would blend there.
            float Edge(Vector2 from, Vector2 to, Vector2 at)
            {
                var along = (to - from) * sign;
                var side = Cross(along, at - from);
                return side != 0 ? side : along.Y < 0 || along.Y == 0 && along.X > 0 ? 0 : -1;
            }
        }
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    private static float Linear(float value) => GltfImages.ToLinear(MathF.Max(value, 0));
    private static byte Byte(float value) => (byte)MathF.Round(Math.Clamp(value, 0, 1) * 255);
    private static Vector4 Color(uint packed) =>
        new(Linear((packed & 255) / 255f), Linear((packed >> 8 & 255) / 255f), Linear((packed >> 16 & 255) / 255f), (packed >> 24) / 255f);

    private readonly record struct Image(byte[] Rgba, int Width, int Height)
    {
        public Vector4 Sample(Vector2 uv)
        {
            var (x, y) = (uv.X * Width - 0.5f, uv.Y * Height - 0.5f);
            var (left, top) = (MathF.Floor(x), MathF.Floor(y));
            return Vector4.Lerp(Vector4.Lerp(Texel((int)left, (int)top), Texel((int)left + 1, (int)top), x - left),
                Vector4.Lerp(Texel((int)left, (int)top + 1), Texel((int)left + 1, (int)top + 1), x - left), y - top);
        }

        private Vector4 Texel(int x, int y)
        {
            var at = (Math.Clamp(y, 0, Height - 1) * Width + Math.Clamp(x, 0, Width - 1)) * 4;
            return new(Linear(Rgba[at] / 255f), Linear(Rgba[at + 1] / 255f), Linear(Rgba[at + 2] / 255f), Rgba[at + 3] / 255f);
        }
    }
}
