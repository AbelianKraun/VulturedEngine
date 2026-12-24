using System.Text;

namespace Vultured;

/// <summary>A glyph's place in the atlas and how to position it. Offsets are in atlas pixels from the pen position on the baseline.</summary>
/// <param name="Page">The texture it is on when it was added after the font was made; null for the font's own atlas.</param>
internal readonly record struct GlyphBitmap(float U0, float V0, float U1, float V1, float OffsetX, float OffsetY, float Width, float Height, Texture? Page = null);

/// <summary>
/// A TrueType font rasterized at a few pixel sizes into one RGBA atlas (white, with coverage in alpha). The atlas has the
/// characters of western European languages; every other one is drawn when a text first needs it, from this font or else
/// from <see cref="FontFallbacks"/>, onto pages of its own. Needs no GPU. Implements <see cref="IFontMetrics"/> for layout.
/// </summary>
public sealed class BakedFont : IFontMetrics, IDisposable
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
    private readonly FontFace _face;
    private readonly FontFallbacks _fallbacks;
    private readonly Lock _lock = new(); // Tests and exports share fonts between threads.
    private readonly Dictionary<int, (FontFace Face, int Glyph)?> _faces = [];
    private readonly GlyphPages _pages;
    private int _fallbackVersion;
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
        _advances.TryGetValue(character, out var advance) ? advance : Advance(FontMetrics.RuneOf(character));

    public float Advance(Rune rune)
    {
        if (rune.IsBmp && _advances.TryGetValue((char)rune.Value, out var advance)) return advance;
        return FaceOf(rune.Value) is { } found ? found.Face.Advance(found.Glyph) * UnitOf(found.Face) : _advances[Fallback];
    }

    /// <summary>
    /// Kerning of a pair, in units of the text size. Read from GPOS when the font has pair adjustments for 'kern',
    /// otherwise from the legacy 'kern' table. Zero for characters the font does not have.
    /// </summary>
    public float Kerning(char left, char right)
    {
        if (!_glyphIndices.TryGetValue(left, out var l) || !_glyphIndices.TryGetValue(right, out var r))
            return Kerning(FontMetrics.RuneOf(left), FontMetrics.RuneOf(right));
        if (_kerning.HasPairs) return _kerning.GetAdjustment(l, r) * _unit;
        return _legacyKerning.GetValueOrDefault((left, right));
    }

    public float Kerning(Rune left, Rune right)
    {
        if (left.IsBmp && right.IsBmp && _glyphIndices.ContainsKey((char)left.Value) && _glyphIndices.ContainsKey((char)right.Value))
            return Kerning((char)left.Value, (char)right.Value);
        if (FaceOf(left.Value) is not { } l || FaceOf(right.Value) is not { } r || l.Face != _face || r.Face != _face) return 0;
        lock (_lock) return (_kerning.HasPairs ? _kerning.GetAdjustment(l.Glyph, r.Glyph) : _face.LegacyKerning(l.Glyph, r.Glyph)) * _unit;
    }

    /// <summary>Whether this font or a fallback draws the character.</summary>
    public bool Has(Rune rune) => FaceOf(rune.Value) is not null;

    public GlyphBox Box(Rune rune) => FaceOf(rune.Value) is { } found ? found.Face.Box(found.Glyph, UnitOf(found.Face)) : default;

    /// <summary>Goes up when other fonts can draw what this one does not have, so layouts made before are old.</summary>
    public int Version => _fallbacks.Version;

    /// <summary>The scale that gives another font the em size of this one, so both look as large in one line.</summary>
    private float UnitOf(FontFace face) => face == _face ? _unit : _unit / _face.EmUnit * face.EmUnit;

    private (FontFace Face, int Glyph)? FaceOf(int codePoint)
    {
        lock (_lock)
        {
            Follow();
            if (_faces.TryGetValue(codePoint, out var known)) return known;
            var face = _face.Glyph(codePoint) != 0 ? _face : _fallbacks.Find(codePoint);
            return _faces[codePoint] = face is null ? null : (face, face.Glyph(codePoint));
        }
    }

    /// <summary>Forgets what the fallback fonts had before they changed.</summary>
    private void Follow()
    {
        if (_fallbackVersion == _fallbacks.Version) return;
        _fallbackVersion = _fallbacks.Version;
        _faces.Clear();
        _pages.Clear();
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

    /// <param name="fallbacks">Where the characters come from that the font does not have. Null uses those of <c>App.Fonts</c>.</param>
    /// <exception cref="InvalidDataException">The data is not a usable TrueType font.</exception>
    public BakedFont(byte[] fontData, IReadOnlyList<int>? sizes = null, FontFallbacks? fallbacks = null)
    {
        Sizes = [.. (sizes ?? DefaultSizes).Distinct().Order()];
        if (Sizes.Count == 0 || Sizes[0] < 4) throw new ArgumentException("Font sizes must be at least 4 pixels.", nameof(sizes));

        _kerning = OpenTypeKerning.Parse(fontData);
        _face = new FontFace(fontData, "main font");
        _fallbacks = fallbacks ?? FontFallbacks.Shared;
        _fallbackVersion = _fallbacks.Version;
        _pages = new GlyphPages("Text");
        // Metrics per unit of size: at a size of 1 pixel the font is ascent - descent units tall.
        _unit = _face.Unit;
        (Ascent, Descent, LineGap) = (_face.Ascent, _face.Descent, _face.LineGap);

        var available = Characters().Where(c => _face.Glyph(c) != 0).ToList();
        if (!available.Contains(Fallback)) throw new InvalidDataException("The font has no '?' glyph.");
        foreach (var c in available)
        {
            _glyphIndices[c] = _face.Glyph(c);
            _advances[c] = _face.Advance(_glyphIndices[c]) * _unit;
        }
        if (!_kerning.HasPairs)
            foreach (var (left, l) in _glyphIndices)
            foreach (var (right, r) in _glyphIndices)
            {
                var kern = _face.LegacyKerning(l, r);
                if (kern != 0) _legacyKerning[(left, right)] = kern * _unit;
            }

        var rasterized = new List<Rasterized>();
        for (var s = 0; s < Sizes.Count; s++)
            foreach (var c in available)
            {
                var glyph = _face.Rasterize(_glyphIndices[c], _face.ScaleFor(Sizes[s]));
                rasterized.Add(new Rasterized(s, c, glyph.Width, glyph.Height, glyph.OffsetX, glyph.OffsetY, glyph.Pixels));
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

    internal bool TryGetGlyph(int sizeIndex, Rune rune, out GlyphBitmap glyph)
    {
        if (rune.IsBmp && _glyphs[sizeIndex].TryGetValue((char)rune.Value, out glyph)) return true;
        lock (_lock)
        {
            Follow();
            var key = (long)sizeIndex << 32 | (uint)rune.Value;
            if (_pages.TryGet(key, out glyph)) return true;
            if (Rasterize(sizeIndex, rune) is { } coverage)
            {
                var rgba = new byte[coverage.Pixels.Length * 4];
                for (var i = 0; i < coverage.Pixels.Length; i++) (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]) = (255, 255, 255, coverage.Pixels[i]);
                if (_pages.TryAdd(key, rgba, coverage.Width, coverage.Height, coverage.OffsetX, coverage.OffsetY, out glyph)) return true;
            }
        }
        return _glyphs[sizeIndex].TryGetValue(Fallback, out glyph);
    }

    /// <summary>The shape of a character that is not in the atlas, or null when no font has it.</summary>
    internal GlyphCoverage? Rasterize(int sizeIndex, Rune rune) =>
        FaceOf(rune.Value) is { } found ? found.Face.Rasterize(found.Glyph, Sizes[sizeIndex] * UnitOf(found.Face)) : null;

    internal IReadOnlyDictionary<char, GlyphBitmap> GetGlyphs(int sizeIndex) => _glyphs[sizeIndex];

    /// <summary>Starts a frame: pages the last one did not use may be emptied for new characters.</summary>
    internal void BeginFrame()
    {
        lock (_lock) _pages.Tick();
    }

    /// <summary>The textures with the characters that are not in <see cref="Pixels"/>.</summary>
    internal IEnumerable<DynamicTexture> Pages => _pages.Textures;

    /// <summary>Releases the textures of characters added while the font was in use. The atlas is plain memory.</summary>
    public void Dispose() => _pages.Dispose();
}
