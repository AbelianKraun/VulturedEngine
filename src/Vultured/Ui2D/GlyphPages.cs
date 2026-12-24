namespace Vultured;

/// <summary>
/// Glyphs drawn when a text first needs them, packed into textures of 1024 by 1024. When the pages are full, the one unused
/// for longest is emptied for new glyphs. Renderers use a page as any other image.
/// </summary>
internal sealed class GlyphPages(string name) : IDisposable
{
    internal const int Size = 1024;
    internal const int MaxPages = 8;
    private const int Padding = 2;

    private sealed class Page(DynamicTexture texture)
    {
        public DynamicTexture Texture { get; } = texture;
        public List<long> Keys { get; } = [];
        public int X { get; set; }
        public int Y { get; set; }
        public int RowHeight { get; set; }
        public long Used { get; set; }
    }

    private readonly Dictionary<long, (GlyphBitmap Glyph, Page? Page)> _glyphs = [];
    private readonly List<Page> _pages = [];
    private long _tick;

    /// <summary>How many ticks a page stays after its last use, since what was drawn with it may not be on screen yet.</summary>
    internal int KeepTicks { get; init; } = 1;

    internal IEnumerable<DynamicTexture> Textures => _pages.Select(page => page.Texture);
    internal int Count => _glyphs.Count;

    /// <summary>A new frame begins.</summary>
    internal void Tick() => _tick++;

    internal bool TryGet(long key, out GlyphBitmap glyph)
    {
        if (!_glyphs.TryGetValue(key, out var found))
        {
            glyph = default;
            return false;
        }
        if (found.Page is not null) found.Page.Used = _tick;
        glyph = found.Glyph;
        return true;
    }

    /// <summary>Puts a glyph on a page. False when every page is in use, or it is larger than one.</summary>
    /// <param name="rgba">Its pixels; none for a glyph without a shape.</param>
    internal bool TryAdd(long key, ReadOnlySpan<byte> rgba, int width, int height, float offsetX, float offsetY, out GlyphBitmap glyph)
    {
        glyph = default;
        if (width == 0 || height == 0)
        {
            _glyphs[key] = (glyph, null);
            return true;
        }
        if (width > Size || height > Size || PageFor(width, height) is not { } page) return false;
        page.Texture.SetPixels(new TexelRect(page.X, page.Y, width, height), rgba);
        glyph = new((float)page.X / Size, (float)page.Y / Size, (float)(page.X + width) / Size, (float)(page.Y + height) / Size,
            offsetX, offsetY, width, height, page.Texture);
        page.X += width + Padding;
        page.RowHeight = Math.Max(page.RowHeight, height + Padding);
        page.Used = _tick;
        page.Keys.Add(key);
        _glyphs[key] = (glyph, page);
        return true;
    }

    /// <summary>A page whose pen stands where the glyph fits, or null.</summary>
    private Page? PageFor(int width, int height)
    {
        foreach (var page in _pages)
            if (Fits(page, width, height)) return page;
        if (_pages.Count < MaxPages)
        {
            var added = new Page(DynamicTexture.ForGlyphs(Size, Size, $"{name} glyphs {_pages.Count}"));
            _pages.Add(added);
            return added;
        }
        var oldest = _pages.MinBy(page => page.Used)!;
        if (_tick - oldest.Used < KeepTicks) return null;
        foreach (var key in oldest.Keys) _glyphs.Remove(key);
        oldest.Keys.Clear();
        (oldest.X, oldest.Y, oldest.RowHeight) = (0, 0, 0);
        // The gaps between new glyphs must not show what was there.
        oldest.Texture.SetPixels(new TexelRect(0, 0, Size, Size), new byte[Size * Size * 4]);
        return oldest;
    }

    private static bool Fits(Page page, int width, int height)
    {
        if (page.X + width <= Size && page.Y + height <= Size) return true;
        var next = page.Y + page.RowHeight;
        if (next + height > Size) return false;
        (page.X, page.Y, page.RowHeight) = (0, next, 0);
        return true;
    }

    /// <summary>Forgets the glyphs without a face, after the fallback fonts changed.</summary>
    internal void Clear()
    {
        foreach (var page in _pages)
        {
            page.Keys.Clear();
            page.Used = _tick;
        }
        _glyphs.Clear();
    }

    /// <summary>Frees the GPU copies and keeps the pixels, for a font that outlives a renderer.</summary>
    internal void ReleaseGpu()
    {
#if !VULTURED_BROWSER
        foreach (var page in _pages) page.Texture.ReleaseGpu();
#endif
    }

    public void Dispose()
    {
        foreach (var page in _pages) page.Texture.Dispose();
        _pages.Clear();
        _glyphs.Clear();
    }
}

/// <summary>The atlases a laid out text draws from, so its glyphs go in one batch for each.</summary>
internal sealed class TextPages
{
    private readonly List<Texture?> _pages = [];

    /// <summary>The font's own atlas, as null, and then the pages with the other characters.</summary>
    internal List<Texture?> Of(TextBlock block, BakedFont font, int sizeIndex)
    {
        _pages.Clear();
        _pages.Add(null);
        foreach (var placed in block.Glyphs)
            if (font.TryGetGlyph(sizeIndex, placed.Rune, out var glyph) && glyph.Page is { } page && !_pages.Contains(page)) _pages.Add(page);
        return _pages;
    }
}
