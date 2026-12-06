using System.Numerics;

namespace Vultured;

/// <summary>A reusable TrueType font with a CPU-baked signed distance field atlas for world text.</summary>
public sealed class WorldTextFont : IFontMetrics
{
    internal const int RasterSize = 64;
    internal const int Spread = 8;
    private const int Padding = Spread + 1;
    internal const int AtlasWidth = 1024;
    private const int Gutter = 1;

    private readonly BakedFont _metrics;
    private readonly Dictionary<char, GlyphBitmap> _glyphs = [];

    internal byte[] Pixels { get; }
    internal int AtlasHeight { get; }

    public float Ascent => _metrics.Ascent;
    public float Descent => _metrics.Descent;
    public float LineGap => _metrics.LineGap;
    public float Advance(char character) => _metrics.Advance(character);
    public float Kerning(char left, char right) => _metrics.Kerning(left, right);

    public static WorldTextFont FromFile(string path) => new(File.ReadAllBytes(path));

    public WorldTextFont(byte[] fontData)
    {
        _metrics = new BakedFont(fontData, [RasterSize]);
        var cells = new List<(char Character, GlyphBitmap Source, int X, int Y, int Width, int Height)>();
        int x = Gutter, y = Gutter, rowHeight = 0;
        foreach (var (character, glyph) in _metrics.GetGlyphs(0))
        {
            if (glyph.Width == 0 || glyph.Height == 0)
            {
                _glyphs.Add(character, default);
                continue;
            }

            var width = (int)glyph.Width + 2 * Padding;
            var height = (int)glyph.Height + 2 * Padding;
            if (width + 2 * Gutter > AtlasWidth)
                throw new InvalidDataException("A world text glyph is wider than the atlas.");
            if (x + width + Gutter > AtlasWidth)
            {
                x = Gutter;
                y += rowHeight + Gutter;
                rowHeight = 0;
            }
            cells.Add((character, glyph, x, y, width, height));
            x += width + Gutter;
            rowHeight = Math.Max(rowHeight, height);
        }

        AtlasHeight = (int)BitOperations.RoundUpToPowerOf2((uint)(y + rowHeight + Gutter));
        Pixels = new byte[AtlasWidth * AtlasHeight * 4];
        foreach (var (character, glyph, cellX, cellY, width, height) in cells)
        {
            var coverage = new byte[width * height];
            var sourceX = (int)MathF.Round(glyph.U0 * _metrics.Width);
            var sourceY = (int)MathF.Round(glyph.V0 * _metrics.Height);
            for (var j = 0; j < (int)glyph.Height; j++)
            for (var i = 0; i < (int)glyph.Width; i++)
                coverage[(j + Padding) * width + i + Padding] =
                    _metrics.Pixels[((sourceY + j) * _metrics.Width + sourceX + i) * 4 + 3];

            var distances = SignedDistanceField.Generate(coverage, width, height, Spread);
            for (var j = 0; j < height; j++)
            for (var i = 0; i < width; i++)
            {
                var encoded = 0.5f + distances[j * width + i] / (2 * Spread);
                Pixels[((cellY + j) * AtlasWidth + cellX + i) * 4] = (byte)MathF.Round(encoded * 255);
            }

            _glyphs.Add(character, new GlyphBitmap(
                (float)cellX / AtlasWidth, (float)cellY / AtlasHeight,
                (float)(cellX + width) / AtlasWidth, (float)(cellY + height) / AtlasHeight,
                glyph.OffsetX - Padding, glyph.OffsetY - Padding, width, height));
        }
    }

    internal GlyphBitmap GetGlyph(char character) => _glyphs.TryGetValue(character, out var glyph) ? glyph : _glyphs['?'];
}
