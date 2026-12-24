using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// The glyph quads of a frame's world text and the draws that cover them: per font, the depth-tested labels first and
/// the labels drawn on top after, each group sorted back to front. Shared by <c>WorldTextRenderer</c> and the web player.
/// </summary>
internal sealed class WorldTextBatcher
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct GlyphInstance(
        Vector4 Origin, Vector4 Across, Vector4 Down, Vector4 Uv,
        Vector4 Color, Vector4 OutlineColor, Vector4 ShadowColor, Vector4 Style);

    /// <param name="Page">The texture of characters the font's atlas does not have, or null for the atlas.</param>
    internal readonly record struct Batch(WorldTextFont Font, int First, int Count, bool OnTop, Texture? Page = null);

    private readonly record struct Label(WorldText Text, WorldTextBasis Basis, float Depth);

    private sealed class Labels
    {
        public List<Label> DepthTested { get; } = [];
        public List<Label> OnTop { get; } = [];
    }

    // Fonts keep the order they were first drawn in, so their batches do not swap between frames.
    private readonly Dictionary<WorldTextFont, Labels> _fonts = [];

    internal List<GlyphInstance> Glyphs { get; } = [];
    internal List<Batch> Batches { get; } = [];

    /// <summary>
    /// Makes the characters of the visible texts and their textures. The renderer calls it once a frame before it records
    /// anything, since the pictures of mirrors and views are prepared after the uploads.
    /// </summary>
    /// <param name="use">Receives each texture with added characters.</param>
    internal static void AddGlyphs(ReadOnlySpan<WorldText> texts, HashSet<WorldTextFont> begun, Action<Texture> use)
    {
        begun.Clear();
        foreach (var text in texts)
            if (begun.Add(text.Font)) text.Font.BeginFrame();
        foreach (var text in texts)
        {
            if (!text.IsVisible()) continue;
            foreach (var placed in text.Layout().Glyphs)
                if (text.Font.GetGlyph(placed.Rune).Page is { } page) use(page);
        }
    }

    internal void Prepare(Camera camera, uint viewportHeight, ReadOnlySpan<WorldText> texts)
    {
        Glyphs.Clear();
        Batches.Clear();
        foreach (var text in texts)
        {
            if (!text.IsVisible() || text.Layout().Glyphs.Count == 0) continue;
            var world = text.Node.WorldMatrix;
            var basis = WorldTextBasis.Create(in world, camera, text.Orientation, text.Size, text.ScreenSize, viewportHeight);
            if (basis.Right == Vector3.Zero || basis.Down == Vector3.Zero) continue;

            var depth = Vector3.Dot(basis.Origin - camera.Position, camera.Forward);
            if (!_fonts.TryGetValue(text.Font, out var labels)) _fonts.Add(text.Font, labels = new Labels());
            (text.DrawOnTop ? labels.OnTop : labels.DepthTested).Add(new Label(text, basis, depth));
        }

        foreach (var (font, labels) in _fonts) Append(font, labels.DepthTested, onTop: false);
        foreach (var (font, labels) in _fonts) Append(font, labels.OnTop, onTop: true);
    }

    internal void Clear()
    {
        _fonts.Clear();
        Glyphs.Clear();
        Batches.Clear();
    }

    private void Append(WorldTextFont font, List<Label> labels, bool onTop)
    {
        if (labels.Count == 0) return;
        labels.Sort(static (a, b) => b.Depth.CompareTo(a.Depth));
        var first = Glyphs.Count;
        Texture? page = null;
        foreach (var (text, basis, _) in labels)
        {
            var block = text.Layout();
            var anchor = text.AnchorX(block.Width);
            const float maxEffect = 4;
            var shadow = Vector2.Clamp(text.ShadowOffset * WorldTextFont.RasterSize, new(-maxEffect), new(maxEffect));
            var outline = Math.Clamp(text.OutlineWidth * WorldTextFont.RasterSize, 0, maxEffect);
            var style = new Vector4(outline, shadow.X, shadow.Y, 0);
            foreach (var placed in block.Glyphs)
            {
                var glyph = font.GetGlyph(placed.Rune);
                if (glyph.Width == 0) continue;
                if (glyph.Page != page)
                {
                    EndBatch();
                    page = glyph.Page;
                }
                var origin = basis.At(placed.X - anchor + glyph.OffsetX / WorldTextFont.RasterSize,
                    placed.Y + glyph.OffsetY / WorldTextFont.RasterSize);
                Glyphs.Add(new GlyphInstance(new Vector4(origin, 0),
                    new Vector4(basis.Right * (glyph.Width / WorldTextFont.RasterSize), 0),
                    new Vector4(basis.Down * (glyph.Height / WorldTextFont.RasterSize), 0),
                    new Vector4(glyph.U0, glyph.V0, glyph.U1, glyph.V1), text.Color, text.OutlineColor, text.ShadowColor, style));
            }
        }
        labels.Clear();
        EndBatch();

        void EndBatch()
        {
            if (Glyphs.Count > first) Batches.Add(new Batch(font, first, Glyphs.Count - first, onTop, page));
            first = Glyphs.Count;
        }
    }
}
