using StbTrueTypeSharp;

namespace Vultured;

/// <summary>The black box of a glyph around the pen position, with Y up, in units of the text size.</summary>
public readonly record struct GlyphBox(float Left, float Bottom, float Right, float Top)
{
    public float CenterX => (Left + Right) / 2;
    public float CenterY => (Bottom + Top) / 2;
    public bool IsEmpty => Right <= Left || Top <= Bottom;
}

/// <summary>A glyph's coverage, one byte a pixel, and where it goes from the pen position with Y down.</summary>
internal readonly record struct GlyphCoverage(byte[] Pixels, int Width, int Height, int OffsetX, int OffsetY);

/// <summary>One TrueType or OpenType font in memory: which characters it has, their measures and their shapes.</summary>
internal sealed unsafe class FontFace
{
    private readonly byte[] _data; // Pinned: the font info points into it.
    /// <summary>The file, which stays where it is in memory as long as this object is alive.</summary>
    internal byte[] Data => _data;
    private readonly StbTrueType.stbtt_fontinfo _info = new();

    /// <summary>Scale from font units to a text size of 1, at which the font is ascent + descent tall.</summary>
    public float Unit { get; }
    /// <summary>Scale from font units to an em square of 1.</summary>
    public float EmUnit { get; }
    public float Ascent { get; }
    public float Descent { get; }
    public float LineGap { get; }
    public string Name { get; }

    public static FontFace FromFile(string path)
    {
        using var file = File.OpenRead(path);
        var data = GC.AllocateUninitializedArray<byte>(checked((int)file.Length), pinned: true);
        file.ReadExactly(data);
        return new(data, Path.GetFileName(path), pinned: true);
    }

    /// <exception cref="InvalidDataException">The data is not a font the engine can draw.</exception>
    public FontFace(byte[] data, string name) : this(Pin(data), name, pinned: true) { }

    private FontFace(byte[] data, string name, bool pinned)
    {
        System.Diagnostics.Debug.Assert(pinned);
        (_data, Name) = (data, name);
        var start = (byte*)System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(_data, 0);
        // A collection (.ttc) holds several fonts; the first is its regular one.
        var offset = data.Length < 12 ? -1 : StbTrueType.stbtt_GetFontOffsetForIndex(start, 0);
        if (offset < 0 || StbTrueType.stbtt_InitFont(_info, start, offset) == 0)
            throw new InvalidDataException("The data is not a usable TrueType font.");
        Unit = StbTrueType.stbtt_ScaleForPixelHeight(_info, 1f);
        EmUnit = StbTrueType.stbtt_ScaleForMappingEmToPixels(_info, 1f);
        int ascent, descent, lineGap;
        StbTrueType.stbtt_GetFontVMetrics(_info, &ascent, &descent, &lineGap);
        (Ascent, Descent, LineGap) = (ascent * Unit, -descent * Unit, lineGap * Unit);
    }

    private static byte[] Pin(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var pinned = GC.AllocateUninitializedArray<byte>(Math.Max(1, data.Length), pinned: true);
        data.CopyTo(pinned, 0);
        return pinned;
    }

    /// <summary>Pixels a font unit covers at a text size of <paramref name="size"/> pixels.</summary>
    public float ScaleFor(float size) => StbTrueType.stbtt_ScaleForPixelHeight(_info, size);

    /// <summary>The glyph of a character, or 0 when the font does not have it.</summary>
    public int Glyph(int codePoint) => StbTrueType.stbtt_FindGlyphIndex(_info, codePoint);

    /// <summary>The advance in font units.</summary>
    public int Advance(int glyph)
    {
        int advance, bearing;
        StbTrueType.stbtt_GetGlyphHMetrics(_info, glyph, &advance, &bearing);
        return advance;
    }

    /// <summary>The adjustment of the legacy 'kern' table in font units.</summary>
    public int LegacyKerning(int left, int right) => StbTrueType.stbtt_GetGlyphKernAdvance(_info, left, right);

    /// <param name="scale">Pixels a font unit covers.</param>
    public GlyphBox Box(int glyph, float scale)
    {
        int x0, y0, x1, y1;
        return StbTrueType.stbtt_GetGlyphBox(_info, glyph, &x0, &y0, &x1, &y1) == 0 ? default : new(x0 * scale, y0 * scale, x1 * scale, y1 * scale);
    }

    /// <param name="scale">Pixels a font unit covers.</param>
    public GlyphCoverage Rasterize(int glyph, float scale)
    {
        int x0, y0, x1, y1;
        StbTrueType.stbtt_GetGlyphBitmapBox(_info, glyph, scale, scale, &x0, &y0, &x1, &y1);
        int width = Math.Max(x1 - x0, 0), height = Math.Max(y1 - y0, 0);
        var coverage = new byte[width * height];
        if (coverage.Length > 0)
            fixed (byte* output = coverage)
                StbTrueType.stbtt_MakeGlyphBitmap(_info, output, width, height, width, scale, scale, glyph);
        return new(coverage, width, height, x0, y0);
    }
}
