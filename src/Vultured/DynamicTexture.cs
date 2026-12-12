using System.Numerics;

namespace Vultured;

/// <summary>
/// A paintable RGBA8 texture with its pixels on the CPU: draw with <see cref="PaintAt"/>, <see cref="PaintStroke"/>,
/// <see cref="PaintSphere(SurfaceTexels, Vector3, float, PaintBrush, Vector3?)"/> or <see cref="SetPixels"/>, read
/// with <see cref="Rgba"/> and <see cref="AverageAlpha"/>. Changed rectangles reach the GPU copy at the next frame.
/// The same API works on desktop and in the browser player. Edit it on the main (renderer) thread.
/// </summary>
public sealed partial class DynamicTexture
{
    private readonly byte[] _rgba;
    private readonly bool _srgb;
    private long _alphaSum;
    private readonly List<TrackedTexels> _tracked = [];
    private uint _stamps;

    private sealed class TrackedTexels(SurfaceTexels texels, long sum)
    {
        public SurfaceTexels Texels { get; } = texels;
        public long Sum { get; set; } = sum;
    }

    /// <summary>The current CPU pixels in row-major RGBA8, with sRGB RGB channels when requested at creation.</summary>
    public ReadOnlySpan<byte> Rgba => _rgba;

    /// <summary>True when the RGB channels are stored in sRGB (colour images); false for data.</summary>
    public bool IsSrgb => _srgb;

    /// <summary>Goes up on every change of the pixels.</summary>
    public long Version { get; private set; }

    private static byte[] CopyPixels(int width, int height, ReadOnlySpan<byte> rgba)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var length = checked(width * height * 4);
        if (!rgba.IsEmpty && rgba.Length != length)
            throw new ArgumentException($"Expected {length} bytes of RGBA data, got {rgba.Length}.", nameof(rgba));
        return rgba.IsEmpty ? new byte[length] : rgba.ToArray();
    }

    private static long SumAlpha(ReadOnlySpan<byte> rgba)
    {
        long sum = 0;
        for (var i = 3; i < rgba.Length; i += 4) sum += rgba[i];
        return sum;
    }

    /// <summary>Replaces a rectangle with tightly packed RGBA8 rows in the texture's storage color space.</summary>
    public void SetPixels(TexelRect rect, ReadOnlySpan<byte> rgba)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (rect.X < 0 || rect.Y < 0 || rect.Width < 0 || rect.Height < 0
            || rect.X > Width - rect.Width || rect.Y > Height - rect.Height)
            throw new ArgumentOutOfRangeException(nameof(rect));
        if (rgba.Length != rect.Width * rect.Height * 4)
            throw new ArgumentException("Expected tightly packed RGBA data for the rectangle.", nameof(rgba));
        if (rect.IsEmpty) return;
        if (rgba.Overlaps(_rgba)) rgba = rgba.ToArray();
        int rowBytes = rect.Width * 4;
        for (var y = 0; y < rect.Height; y++) WriteRow(rgba.Slice(y * rowBytes, rowBytes), RowOffset(rect, y));
        MarkDirty(rect);
    }

    /// <summary>Copies <paramref name="rect"/> from <paramref name="image"/>, a full image of the same size, and queues its upload.</summary>
    internal void CopyRect(ReadOnlySpan<byte> image, TexelRect rect)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (image.Length != _rgba.Length) throw new ArgumentException("Expected an image of the texture's size.", nameof(image));
        rect = rect.Clamp(Width, Height);
        if (rect.IsEmpty) return;
        int rowBytes = rect.Width * 4;
        for (var y = 0; y < rect.Height; y++) WriteRow(image.Slice(RowOffset(rect, y), rowBytes), RowOffset(rect, y));
        MarkDirty(rect);
    }

    private void WriteRow(ReadOnlySpan<byte> source, int offset)
    {
        for (var i = 3; i < source.Length; i += 4)
        {
            var delta = source[i] - _rgba[offset + i];
            if (delta != 0) AlphaChanged((offset + i) >> 2, delta);
        }
        source.CopyTo(_rgba.AsSpan(offset, source.Length));
    }

    /// <summary>Stamps clamped UVs. The optional triangle index is metadata from the caller's mesh hit.</summary>
    public void PaintAt(Vector2 uv, PaintBrush brush, int? triangleIndex = null)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentNullException.ThrowIfNull(brush);
        MarkDirty(TexturePaint.Stamp(_rgba, Width, Height, _srgb, TexturePaint.UvToPixel(uv, Width, Height), brush, this));
    }

    /// <summary>
    /// Continues a stroke started by <see cref="PaintAt"/>, stamping after uvFrom up to and including uvTo.
    /// The optional triangle indices are caller metadata. Start a new stroke at a discontinuity in UV space.
    /// </summary>
    public void PaintStroke(Vector2 uvFrom, Vector2 uvTo, PaintBrush brush,
        int? fromTriangleIndex = null, int? toTriangleIndex = null)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentNullException.ThrowIfNull(brush);
        var from = TexturePaint.UvToPixel(uvFrom, Width, Height);
        var to = TexturePaint.UvToPixel(uvTo, Width, Height);
        MarkDirty(TexturePaint.Stroke(_rgba, Width, Height, _srgb, from, to, brush, this));
    }

    /// <summary>
    /// Stamps <paramref name="brush"/> on every texel of <paramref name="texels"/> whose point on the mesh lies inside a
    /// sphere, in the mesh's own (object) space: one stamp crosses UV seams and keeps its size on every island. The
    /// brush's colour, opacity, hardness and blend mode apply; its texel <see cref="PaintBrush.Radius"/> is not used.
    /// </summary>
    /// <param name="texels">The texel map of the mesh this texture is drawn on, at this texture's size.</param>
    /// <param name="center">Sphere centre in the mesh's object space.</param>
    /// <param name="radius">Sphere radius in object-space units.</param>
    /// <param name="direction">
    /// Optional direction the brush travels, in object space: texels whose surface faces away from it are skipped, so a
    /// spray does not reach the back of a thin panel.
    /// </param>
    /// <returns>The change of <see cref="AverageAlpha"/> over <paramref name="texels"/> this stamp caused, as a sum of absolute changes.</returns>
    public float PaintSphere(SurfaceTexels texels, Vector3 center, float radius, PaintBrush brush, Vector3? direction = null) =>
        PaintSphere(texels, Matrix4x4.Identity, center, radius, brush, direction);

    /// <summary>
    /// <see cref="PaintSphere(SurfaceTexels, Vector3, float, PaintBrush, Vector3?)"/> with the sphere in world space:
    /// <paramref name="meshToWorld"/> places the mesh (usually <see cref="Node.WorldMatrix"/>), and distances are
    /// measured in world units, so a non-uniformly scaled mesh still gets a round stamp.
    /// </summary>
    public float PaintSphere(SurfaceTexels texels, Matrix4x4 meshToWorld, Vector3 center, float radius, PaintBrush brush,
        Vector3? direction = null)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentNullException.ThrowIfNull(texels);
        ArgumentNullException.ThrowIfNull(brush);
        if (texels.Width != Width || texels.Height != Height)
            throw new ArgumentException($"The texel map is {texels.Width}x{texels.Height}; the texture is {Width}x{Height}.", nameof(texels));
        if (!float.IsFinite(radius) || radius <= 0) throw new ArgumentOutOfRangeException(nameof(radius));
        if (!float.IsFinite(center.X + center.Y + center.Z)) throw new ArgumentOutOfRangeException(nameof(center));
        var result = SurfaceStamp.Run(this, _rgba, _srgb, texels, meshToWorld, center, radius, brush, direction, ++_stamps);
        MarkDirty(result.Dirty);
        return result.Change;
    }

    /// <summary>
    /// The mean alpha, 0–1: over the whole image, or over the texels of <paramref name="texels"/> only. Both are kept
    /// up to date by every change, so reading them costs nothing after the first read for a texel map.
    /// </summary>
    public float AverageAlpha(SurfaceTexels? texels = null)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (texels is null) return _alphaSum / (255f * (Width * Height));
        if (texels.Width != Width || texels.Height != Height)
            throw new ArgumentException($"The texel map is {texels.Width}x{texels.Height}; the texture is {Width}x{Height}.", nameof(texels));
        if (texels.Count == 0) return 0;
        return Tracked(texels).Sum / (255f * texels.Count);
    }

    private TrackedTexels Tracked(SurfaceTexels texels)
    {
        foreach (var tracked in _tracked)
            if (ReferenceEquals(tracked.Texels, texels)) return tracked;
        long sum = 0;
        foreach (var texel in texels.Texels) sum += _rgba[texel * 4 + 3];
        var added = new TrackedTexels(texels, sum);
        // A texture is drawn on few meshes: keep the last few maps, dropping the oldest.
        if (_tracked.Count == 4) _tracked.RemoveAt(0);
        _tracked.Add(added);
        return added;
    }

    /// <summary>Records that the alpha of pixel <paramref name="pixel"/> changed by <paramref name="delta"/>.</summary>
    internal void AlphaChanged(int pixel, int delta)
    {
        _alphaSum += delta;
        foreach (var tracked in _tracked)
            if (tracked.Texels.SurfaceIndex[pixel] >= 0) tracked.Sum += delta;
    }

    /// <summary>The alpha sum over <paramref name="texels"/> changed by <paramref name="delta"/>, all of them surface texels of that map.</summary>
    internal void SurfaceAlphaChanged(SurfaceTexels texels, long delta)
    {
        _alphaSum += delta;
        foreach (var tracked in _tracked)
            if (ReferenceEquals(tracked.Texels, texels)) tracked.Sum += delta;
    }

    /// <summary>True when another tracked map than <paramref name="texels"/> needs per-texel alpha updates.</summary>
    internal bool TracksOtherThan(SurfaceTexels texels)
    {
        foreach (var tracked in _tracked)
            if (!ReferenceEquals(tracked.Texels, texels)) return true;
        return false;
    }

    /// <summary>Adds <paramref name="delta"/> to every tracked map except <paramref name="texels"/> that contains <paramref name="pixel"/>.</summary>
    internal void OtherAlphaChanged(SurfaceTexels texels, int pixel, int delta)
    {
        foreach (var tracked in _tracked)
            if (!ReferenceEquals(tracked.Texels, texels) && tracked.Texels.SurfaceIndex[pixel] >= 0) tracked.Sum += delta;
    }

    private int RowOffset(TexelRect rect, int y) => ((rect.Y + y) * Width + rect.X) * 4;

    /// <summary>The rectangle the last change touched, for tests of the upload path.</summary>
    internal TexelRect LastChange { get; private set; }

    private void MarkDirty(TexelRect rect)
    {
        if (rect.IsEmpty) return;
        LastChange = rect;
        Version++;
        QueueUpload(rect);
    }
}
