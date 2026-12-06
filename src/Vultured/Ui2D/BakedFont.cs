using StbTrueTypeSharp;

namespace Vultured;

/// <summary>A glyph's place in the atlas and how to position it. Offsets are in atlas pixels from the pen position on the baseline.</summary>
internal readonly record struct GlyphBitmap(float U0, float V0, float U1, float V1, float OffsetX, float OffsetY, float Width, float Height);

/// <summary>
/// A TrueType font rasterized at a few pixel sizes into one RGBA atlas (white, with coverage in alpha).
/// Needs no GPU. Implements <see cref="IFontMetrics"/> for layout.
/// </summary>
public sealed unsafe class BakedFont : IFontMetrics
{
    public static readonly int[] DefaultSizes = [12, 14, 16, 18, 20, 24, 28, 32, 48, 64];

    private const int AtlasWidth = 1024;
    private const int Padding = 2;
    private const int WhiteBlock = 4;
    private const char Fallback = '?';

    private readonly Dictionary<char, float> _advances = [];
    private readonly Dictionary<char, int> _glyphIndices = [];
    private readonly Dictionary<(char, char), float> _legacyKerning = []; // Only filled when the font has no GPOS kerning.
    private readonly OpenTypeKerning _kerning;
    private readonly float _unit;
    private readonly Dictionary<char, GlyphBitmap>[] _glyphs;

    /// <summary>RGBA8 pixels of the atlas, <see cref="Width"/> by <see cref="Height"/>.</summary>
    public byte[] Pixels { get; }

    public int Width => AtlasWidth;
    public int Height { get; }

    /// <summary>Pixel sizes the font was rasterized at, ascending.</summary>
    public IReadOnlyList<int> Sizes { get; }

    /// <summary>Texture coordinate in the middle of an opaque white block, for drawing solid shapes with the atlas.</summary>
    public (float U, float V) WhiteUv { get; }

    public float Ascent { get; }
    public float Descent { get; }
    public float LineGap { get; }

    public float Advance(char character) =>
        _advances.TryGetValue(character, out var advance) ? advance : _advances[Fallback];

    /// <summary>
    /// Kerning of a pair, in units of the text size. Read from GPOS when the font has pair adjustments for 'kern',
    /// otherwise from the legacy 'kern' table. Zero for characters the font does not have.
    /// </summary>
    public float Kerning(char left, char right)
    {
        if (!_glyphIndices.TryGetValue(left, out var l) || !_glyphIndices.TryGetValue(right, out var r)) return 0f;
        if (_kerning.HasPairs) return _kerning.GetAdjustment(l, r) * _unit;
        return _legacyKerning.GetValueOrDefault((left, right));
    }

    /// <summary>Characters in the atlas: printable ASCII, Latin-1, and common punctuation.</summary>
    private static IEnumerable<char> Characters()
    {
        for (var c = 0x20; c <= 0x7E; c++) yield return (char)c;
        for (var c = 0xA0; c <= 0xFF; c++) yield return (char)c;
        foreach (var c in "–—‘’“”•…€") yield return c;
    }

    private sealed class Rasterized(int sizeIndex, char character, int width, int height, int offsetX, int offsetY, byte[] coverage)
    {
        public int SizeIndex { get; } = sizeIndex;
        public char Character { get; } = character;
        public int Width { get; } = width;
        public int Height { get; } = height;
        public int OffsetX { get; } = offsetX;
        public int OffsetY { get; } = offsetY;
        public byte[] Coverage { get; } = coverage;
        public int X { get; set; }
        public int Y { get; set; }
    }

    /// <exception cref="InvalidDataException">The data is not a usable TrueType font.</exception>
    public BakedFont(byte[] fontData, IReadOnlyList<int>? sizes = null)
    {
        Sizes = [.. (sizes ?? DefaultSizes).Distinct().Order()];
        if (Sizes.Count == 0 || Sizes[0] < 4) throw new ArgumentException("Font sizes must be at least 4 pixels.", nameof(sizes));

        _kerning = OpenTypeKerning.Parse(fontData);
        var rasterized = new List<Rasterized>();
        var info = new StbTrueType.stbtt_fontinfo();
        fixed (byte* data = fontData)
        {
            if (StbTrueType.stbtt_InitFont(info, data, 0) == 0)
                throw new InvalidDataException("The data is not a usable TrueType font.");

            // Metrics per unit of size: at a size of 1 pixel the font is ascent - descent units tall.
            var unit = _unit = StbTrueType.stbtt_ScaleForPixelHeight(info, 1f);
            int ascent, descent, lineGap;
            StbTrueType.stbtt_GetFontVMetrics(info, &ascent, &descent, &lineGap);
            Ascent = ascent * unit;
            Descent = -descent * unit;
            LineGap = lineGap * unit;

            var available = Characters().Where(c => StbTrueType.stbtt_FindGlyphIndex(info, c) != 0).ToList();
            if (!available.Contains(Fallback)) throw new InvalidDataException("The font has no '?' glyph.");
            foreach (var c in available)
            {
                int advance, bearing;
                StbTrueType.stbtt_GetCodepointHMetrics(info, c, &advance, &bearing);
                _advances[c] = advance * unit;
                _glyphIndices[c] = StbTrueType.stbtt_FindGlyphIndex(info, c);
            }
            if (!_kerning.HasPairs)
                foreach (var (left, l) in _glyphIndices)
                foreach (var (right, r) in _glyphIndices)
                {
                    var kern = StbTrueType.stbtt_GetGlyphKernAdvance(info, l, r);
                    if (kern != 0) _legacyKerning[(left, right)] = kern * unit;
                }

            for (var s = 0; s < Sizes.Count; s++)
            {
                var scale = StbTrueType.stbtt_ScaleForPixelHeight(info, Sizes[s]);
                foreach (var c in available)
                {
                    int x0, y0, x1, y1;
                    StbTrueType.stbtt_GetCodepointBitmapBox(info, c, scale, scale, &x0, &y0, &x1, &y1);
                    int width = Math.Max(x1 - x0, 0), height = Math.Max(y1 - y0, 0);
                    var coverage = new byte[width * height];
                    if (coverage.Length > 0)
                        fixed (byte* output = coverage)
                            StbTrueType.stbtt_MakeCodepointBitmap(info, output, width, height, width, scale, scale, c);
                    rasterized.Add(new Rasterized(s, c, width, height, x0, y0, coverage));
                }
            }
        }

        Height = Pack(rasterized);
        Pixels = new byte[AtlasWidth * Height * 4];
        for (var y = 0; y < WhiteBlock; y++)
        for (var x = 0; x < WhiteBlock; x++)
            Array.Fill(Pixels, (byte)255, (y * AtlasWidth + x) * 4, 4);
        WhiteUv = (WhiteBlock / 2f / AtlasWidth, WhiteBlock / 2f / Height);

        _glyphs = new Dictionary<char, GlyphBitmap>[Sizes.Count];
        for (var i = 0; i < _glyphs.Length; i++) _glyphs[i] = [];
        foreach (var glyph in rasterized)
        {
            for (var y = 0; y < glyph.Height; y++)
            for (var x = 0; x < glyph.Width; x++)
            {
                var pixel = ((glyph.Y + y) * AtlasWidth + glyph.X + x) * 4;
                Pixels[pixel] = Pixels[pixel + 1] = Pixels[pixel + 2] = 255;
                Pixels[pixel + 3] = glyph.Coverage[y * glyph.Width + x];
            }
            _glyphs[glyph.SizeIndex][glyph.Character] = new GlyphBitmap(
                (float)glyph.X / AtlasWidth, (float)glyph.Y / Height,
                (float)(glyph.X + glyph.Width) / AtlasWidth, (float)(glyph.Y + glyph.Height) / Height,
                glyph.OffsetX, glyph.OffsetY, glyph.Width, glyph.Height);
        }
    }

    /// <summary>Places glyphs in rows from left to right, below a block reserved for the white square. Returns the atlas height.</summary>
    private static int Pack(List<Rasterized> glyphs)
    {
        int x = WhiteBlock + Padding, y = 0, rowHeight = WhiteBlock + Padding;
        foreach (var glyph in glyphs)
        {
            if (x + glyph.Width + Padding > AtlasWidth)
            {
                y += rowHeight;
                x = 0;
                rowHeight = 0;
            }
            glyph.X = x;
            glyph.Y = y;
            x += glyph.Width + Padding;
            rowHeight = Math.Max(rowHeight, glyph.Height + Padding);
        }
        return (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)(y + rowHeight));
    }

    /// <summary>The size baked closest to <paramref name="size"/>, as an index into <see cref="Sizes"/>.</summary>
    internal int NearestSizeIndex(float size)
    {
        var best = 0;
        for (var i = 1; i < Sizes.Count; i++)
            if (Math.Abs(Sizes[i] - size) < Math.Abs(Sizes[best] - size)) best = i;
        return best;
    }

    internal bool TryGetGlyph(int sizeIndex, char character, out GlyphBitmap glyph) =>
        _glyphs[sizeIndex].TryGetValue(character, out glyph)
        || _glyphs[sizeIndex].TryGetValue(Fallback, out glyph);

    internal IReadOnlyDictionary<char, GlyphBitmap> GetGlyphs(int sizeIndex) => _glyphs[sizeIndex];
}
