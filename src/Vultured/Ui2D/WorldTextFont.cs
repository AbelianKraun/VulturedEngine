using System.Numerics;
using System.Text;

namespace Vultured;

/// <summary>
/// A reusable TrueType font with a CPU-baked signed distance field atlas for world text. Characters the atlas does not have
/// are added when a text first shows them, from this font or the fallback fonts.
/// </summary>
public sealed class WorldTextFont : IFontMetrics
{
    internal const int RasterSize = 64;
    internal const int Spread = 8;
    private const int Padding = Spread + 1;
    internal const int AtlasWidth = 1024;
    private const int Gutter = 1;

    private readonly BakedFont _metrics;
    private readonly Dictionary<char, GlyphBitmap> _glyphs = [];
    private readonly GlyphPages _pages = new("World text");
    private readonly Lock _lock = new();
    private int _version;

    internal byte[] Pixels { get; }
    internal int AtlasHeight { get; }

    public float Ascent => _metrics.Ascent;
    public float Descent => _metrics.Descent;
    public float LineGap => _metrics.LineGap;
    public float Advance(char character) => _metrics.Advance(character);
    public float Kerning(char left, char right) => _metrics.Kerning(left, right);
    public float Advance(Rune rune) => _metrics.Advance(rune);
    public float Kerning(Rune left, Rune right) => _metrics.Kerning(left, right);
    public bool Has(Rune rune) => _metrics.Has(rune);
    public GlyphBox Box(Rune rune) => _metrics.Box(rune);
    public int Version => _metrics.Version;

    public static WorldTextFont FromFile(string path) => new(File.ReadAllBytes(path));

    public WorldTextFont(byte[] fontData) : this(fontData, null) { }

    /// <param name="fallbacks">Where the characters come from that the font does not have. Null uses those of <c>App.Fonts</c>.</param>
    public WorldTextFont(byte[] fontData, FontFallbacks? fallbacks)
    {
        _metrics = new BakedFont(fontData, [RasterSize], fallbacks);
        _version = _metrics.Version;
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
            var sourceX = (int)MathF.Round(glyph.U0 * _metrics.Width);
            var sourceY = (int)MathF.Round(glyph.V0 * _metrics.Height);
            var field = Field((int)glyph.Width, (int)glyph.Height, (i, j) => _metrics.Pixels[((sourceY + j) * _metrics.Width + sourceX + i) * 4 + 3]);
            for (var j = 0; j < height; j++)
                field.AsSpan(j * width * 4, width * 4).CopyTo(Pixels.AsSpan(((cellY + j) * AtlasWidth + cellX) * 4));

            _glyphs.Add(character, new GlyphBitmap(
                (float)cellX / AtlasWidth, (float)cellY / AtlasHeight,
                (float)(cellX + width) / AtlasWidth, (float)(cellY + height) / AtlasHeight,
                glyph.OffsetX - Padding, glyph.OffsetY - Padding, width, height));
        }
    }

    /// <summary>The distances around a glyph in the red channel, with room for the outline and shadow on every side.</summary>
    private static byte[] Field(int glyphWidth, int glyphHeight, Func<int, int, byte> coverageAt)
    {
        var (width, height) = (glyphWidth + 2 * Padding, glyphHeight + 2 * Padding);
        var coverage = new byte[width * height];
        for (var j = 0; j < glyphHeight; j++)
        for (var i = 0; i < glyphWidth; i++)
            coverage[(j + Padding) * width + i + Padding] = coverageAt(i, j);
        var distances = SignedDistanceField.Generate(coverage, width, height, Spread);
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < distances.Length; i++)
            pixels[i * 4] = (byte)MathF.Round((0.5f + distances[i] / (2 * Spread)) * 255);
        return pixels;
    }

    internal GlyphBitmap GetGlyph(char character) => GetGlyph(FontMetrics.RuneOf(character));

    internal GlyphBitmap GetGlyph(Rune rune)
    {
        if (rune.IsBmp && _glyphs.TryGetValue((char)rune.Value, out var glyph)) return glyph;
        lock (_lock)
        {
            if (_version != _metrics.Version)
            {
                _version = _metrics.Version;
                _pages.Clear();
            }
            if (_pages.TryGet(rune.Value, out glyph)) return glyph;
            if (_metrics.Rasterize(0, rune) is { } shape)
            {
                if (shape.Pixels.Length == 0)
                {
                    if (_pages.TryAdd(rune.Value, default, 0, 0, 0, 0, out glyph)) return glyph;
                }
                else if (_pages.TryAdd(rune.Value, Field(shape.Width, shape.Height, (x, y) => shape.Pixels[y * shape.Width + x]),
                    shape.Width + 2 * Padding, shape.Height + 2 * Padding, shape.OffsetX - Padding, shape.OffsetY - Padding, out glyph)) return glyph;
            }
        }
        return _glyphs['?'];
    }

    /// <summary>Starts a frame: pages the last one did not use may be emptied for new characters.</summary>
    internal void BeginFrame()
    {
        lock (_lock) _pages.Tick();
    }

    /// <summary>Frees the GPU copies of the added characters, which the next renderer makes again.</summary>
    internal void ReleaseGpu()
    {
        lock (_lock) _pages.ReleaseGpu();
    }
}
