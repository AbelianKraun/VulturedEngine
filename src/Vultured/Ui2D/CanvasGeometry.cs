using System.Numerics;
using System.Runtime.InteropServices;
using Vultured.Ui;

namespace Vultured;

/// <summary>A Canvas2D vertex: position in logical units from the top left, atlas coordinate and an RGBA8 sRGB colour.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct CanvasVertex(Vector2 Position, Vector2 Uv, uint Color);

/// <summary>
/// A run of vertices drawn with one clip rectangle, in logical units (min X, min Y, max X, max Y), sampling
/// <paramref name="Image"/>, which is a page of glyphs for text the atlas does not have, or the font atlas when it is null, or the blurred scene behind the canvas when
/// <paramref name="Backdrop"/> is set.
/// </summary>
public readonly record struct CanvasBatch(int FirstVertex, int VertexCount, Vector4 Clip, Texture? Image = null, bool Backdrop = false);

/// <summary>
/// The shapes, images and text of one Canvas2D frame as triangles over a baked font atlas or an image, laid out exactly
/// as the desktop canvas lays them out. The browser player draws them in a WebGPU overlay pass.
/// </summary>
public sealed class CanvasGeometry : IGuiCanvas
{
    private static readonly Vector4 NoClip = new(float.NegativeInfinity, float.NegativeInfinity, float.PositiveInfinity, float.PositiveInfinity);
    private readonly byte[] _fontData = [];
    private readonly TextBlock _block = new();
    private readonly TextPages _pages = new();
    private readonly List<CanvasVertex> _vertices = [];
    private readonly List<CanvasBatch> _batches = [];
    private readonly Stack<Vector4> _clips = [];
    private Vector4 _clip = NoClip;

    public CanvasGeometry(byte[] fontData, float scale = 1)
    {
        _fontData = fontData;
        Scale = scale;
        Font = Bake();
    }

    /// <summary>Lays text out with a font baked for another canvas, whose atlas the renderer has already.</summary>
    internal CanvasGeometry(BakedFont font) => (Font, Scale) = (font, 1);

    /// <summary>Size of the drawing surface in logical units.</summary>
    public Vector2 Size { get; private set; }

    /// <summary>Framebuffer pixels per logical unit: above 1 on high-DPI displays.</summary>
    public float Scale { get; private set; }

    public BakedFont Font { get; private set; }
    IFontMetrics IGuiCanvas.Font => Font;

    /// <summary>Counts the atlas bakes, so the renderer uploads the atlas again when it changes.</summary>
    public int AtlasVersion { get; private set; } = 1;

    public IReadOnlyList<CanvasVertex> Vertices => _vertices;
    public IReadOnlyList<CanvasBatch> Batches => _batches;
    public ReadOnlySpan<CanvasVertex> VertexSpan => CollectionsMarshal.AsSpan(_vertices);
    internal ReadOnlySpan<CanvasBatch> BatchSpan => CollectionsMarshal.AsSpan(_batches);

    /// <summary>Starts a frame: forgets last frame's shapes and clips, and bakes the font again when the scale changed.</summary>
    public void BeginFrame(Vector2 pixels, float scale)
    {
        Clear();
        scale = scale > 0 && float.IsFinite(scale) ? scale : 1;
        if (Math.Abs(scale - Scale) >= 1e-3f)
        {
            Scale = scale;
            Font.Dispose();
            Font = Bake();
            AtlasVersion++;
        }
        Font.BeginFrame();
        Size = pixels / Scale;
    }

    /// <summary>As <see cref="BeginFrame(Vector2, float)"/> with a font baked elsewhere, whose nearest size any scale draws with.</summary>
    internal void BeginFrame(Vector2 pixels, float scale, BakedFont font)
    {
        Clear();
        (Scale, Font, Size) = (scale, font, pixels / scale);
    }

    private void Clear()
    {
        _vertices.Clear();
        _batches.Clear();
        _clips.Clear();
        _clip = NoClip;
    }

    private BakedFont Bake() => new(_fontData, [.. BakedFont.DefaultSizes.Select(s => Math.Max(4, (int)MathF.Round(s * Scale)))]);

    public Vector2 MeasureText(string text, float size, float maxWidth = float.PositiveInfinity)
    {
        TextLayout.Layout(_block, Font, text, size, maxWidth);
        return new Vector2(_block.Width, _block.Height);
    }

    public void DrawText(string text, Vector2 position, float size, Vector4 color, TextAlign align = TextAlign.Left,
        float maxWidth = float.PositiveInfinity)
    {
        TextLayout.Layout(_block, Font, text, size, maxWidth, align);
        var boxWidth = float.IsFinite(maxWidth) ? maxWidth : _block.Width;
        var originX = position.X - align switch
        {
            TextAlign.Center => boxWidth / 2,
            TextAlign.Right => boxWidth,
            _ => 0f,
        };
        var sizeIndex = Font.NearestSizeIndex(size * Scale);
        var ratio = size * Scale / Font.Sizes[sizeIndex];
        var packed = Pack(color);
        foreach (var page in _pages.Of(_block, Font, sizeIndex))
        {
            BeginBatch(page);
            foreach (var placed in _block.Glyphs)
            {
                if (!Font.TryGetGlyph(sizeIndex, placed.Rune, out var glyph) || glyph.Width == 0 || glyph.Page != page) continue;
                // Whole framebuffer pixels keep glyph edges sharp at the baked size.
                var x = MathF.Round((originX + placed.X) * Scale + glyph.OffsetX * ratio);
                var y = MathF.Round((position.Y + placed.Y) * Scale + glyph.OffsetY * ratio);
                AddQuad(new Vector2(x, y) / Scale, new Vector2(x + glyph.Width * ratio, y + glyph.Height * ratio) / Scale,
                    new Vector2(glyph.U0, glyph.V0), new Vector2(glyph.U1, glyph.V1), packed);
            }
        }
    }

    public void DrawRect(Vector2 position, Vector2 size, Vector4 color)
    {
        var uv = new Vector2(Font.WhiteUv.U, Font.WhiteUv.V);
        BeginBatch();
        AddQuad(position, position + size, uv, uv, Pack(color));
    }

    /// <summary>Draws a texture stretched over a rectangle, as <c>Canvas2D.DrawImage</c> does on desktop. <paramref name="tint"/> multiplies its colour.</summary>
    /// <param name="uv">Sub-rectangle of the texture as (left, top, right, bottom) in 0..1. Defaults to the whole image.</param>
    public void DrawImage(Texture texture, Vector2 position, Vector2 size, Vector4? tint = null, Vector4? uv = null)
    {
        ArgumentNullException.ThrowIfNull(texture);
        var rect = uv ?? new Vector4(0, 0, 1, 1);
        BeginBatch(texture);
        AddQuad(position, position + size, new Vector2(rect.X, rect.Y), new Vector2(rect.Z, rect.W), Pack(tint ?? Vector4.One));
    }

    /// <summary>
    /// Draws the blurred scene behind a rectangle, as <c>Canvas2D.DrawBlurredBackground</c> does on desktop: the quad samples
    /// the post-processed picture at its own screen position, with <paramref name="opacity"/> as its alpha.
    /// </summary>
    public void DrawBlurredBackground(Vector2 position, Vector2 size, float opacity = 1f)
    {
        if (Size.X <= 0 || Size.Y <= 0 || size.X <= 0 || size.Y <= 0 || opacity <= 0) return;
        BeginBatch(backdrop: true);
        AddQuad(position, position + size, position / Size, (position + size) / Size, Pack(new Vector4(1, 1, 1, opacity)));
    }

    /// <summary>Whether a batch of this frame samples the blurred backdrop, so the renderer has to blur the scene first.</summary>
    public bool WantsBackdrop => _batches.Exists(batch => batch.Backdrop);

    public void PushClip(Vector2 position, Vector2 size)
    {
        _clips.Push(_clip);
        var max = position + size;
        _clip = new Vector4(MathF.Max(_clip.X, position.X), MathF.Max(_clip.Y, position.Y),
            MathF.Min(_clip.Z, max.X), MathF.Min(_clip.W, max.Y));
    }

    public void PopClip()
    {
        if (_clips.Count == 0) throw new InvalidOperationException("PopClip without a matching PushClip.");
        _clip = _clips.Pop();
    }

    /// <summary>The clip rectangle of <paramref name="batch"/> in framebuffer pixels (x, y, width, height), limited to the target.</summary>
    public (int X, int Y, int Width, int Height) Scissor(CanvasBatch batch, int width, int height)
    {
        var x0 = (int)Math.Clamp(MathF.Floor(batch.Clip.X * Scale), 0, width);
        var y0 = (int)Math.Clamp(MathF.Floor(batch.Clip.Y * Scale), 0, height);
        var x1 = (int)Math.Clamp(MathF.Ceiling(batch.Clip.Z * Scale), 0, width);
        var y1 = (int)Math.Clamp(MathF.Ceiling(batch.Clip.W * Scale), 0, height);
        return (x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    private void BeginBatch(Texture? image = null, bool backdrop = false)
    {
        if (_batches.Count > 0 && _batches[^1].Clip == _clip && ReferenceEquals(_batches[^1].Image, image)
            && _batches[^1].Backdrop == backdrop) return;
        _batches.Add(new CanvasBatch(_vertices.Count, 0, _clip, image, backdrop));
    }

    private void AddQuad(Vector2 min, Vector2 max, Vector2 uvMin, Vector2 uvMax, uint color)
    {
        _vertices.Add(new(min, uvMin, color));
        _vertices.Add(new(new(max.X, min.Y), new(uvMax.X, uvMin.Y), color));
        _vertices.Add(new(max, uvMax, color));
        _vertices.Add(new(min, uvMin, color));
        _vertices.Add(new(max, uvMax, color));
        _vertices.Add(new(new(min.X, max.Y), new(uvMin.X, uvMax.Y), color));
        _batches[^1] = _batches[^1] with { VertexCount = _batches[^1].VertexCount + 6 };
    }

    private static uint Pack(Vector4 color)
    {
        var c = Vector4.Clamp(color, Vector4.Zero, Vector4.One) * 255f + new Vector4(0.5f);
        return (uint)c.X | (uint)c.Y << 8 | (uint)c.Z << 16 | (uint)c.W << 24;
    }
}
