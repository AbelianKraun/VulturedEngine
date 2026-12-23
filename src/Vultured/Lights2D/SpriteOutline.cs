using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vultured;

/// <summary>The opacity of an image, row 0 at the top.</summary>
internal sealed record AlphaMask(int Width, int Height, byte[] Alpha)
{
    public static AlphaMask FromRgba(int width, int height, ReadOnlySpan<byte> rgba)
    {
        var alpha = new byte[width * height];
        for (var index = 0; index < alpha.Length; index++) alpha[index] = rgba[index * 4 + 3];
        return new(width, height, alpha);
    }
}

/// <summary>
/// The opacity of a texture and the outlines traced from it, kept while the texture lives, because reading the pixels
/// waits for the GPU. Every caster of an atlas shares them, and the frames of an animation are traced once.
/// </summary>
internal sealed class SpriteOutlines
{
    /// <summary>Enough for the regions of a large atlas; a slider dragged in the editor makes a new outline per step.</summary>
    private const int MaxOutlines = 4096;
    private static readonly ConditionalWeakTable<Texture, SpriteOutlines> Known = [];

    private readonly Dictionary<(int Left, int Top, int Width, int Height, float Threshold, float Tolerance), List<Vector2[]>> _traced = [];
    private readonly long _version;

    public AlphaMask Mask { get; }

    private SpriteOutlines(AlphaMask mask, long version) => (Mask, _version) = (mask, version);

    /// <summary>The outlines of a texture, or null while it has no pixels to read.</summary>
    public static SpriteOutlines? Of(Texture texture)
    {
        var version = (texture as DynamicTexture)?.Version ?? 0;
        if (Known.TryGetValue(texture, out var known) && known._version == version) return known;
        if (texture.ReadAlpha() is not { } mask) return null;
        Known.AddOrUpdate(texture, known = new(mask, version));
        return known;
    }

    public static void Forget(Texture texture) => Known.Remove(texture);

    /// <summary>As <see cref="SpriteOutline.Trace"/>. The caller must not change the result.</summary>
    public List<Vector2[]> Trace(int left, int top, int width, int height, float threshold, float tolerance)
    {
        var key = (left, top, width, height, threshold, tolerance);
        if (_traced.TryGetValue(key, out var loops)) return loops;
        if (_traced.Count == MaxOutlines) _traced.Clear();
        return _traced[key] = SpriteOutline.Trace(Mask, left, top, width, height, threshold, tolerance);
    }
}

/// <summary>Follows the edge between the opaque and the clear pixels of an image.</summary>
internal static class SpriteOutline
{
    /// <summary>
    /// The closed outlines of the opaque pixels in a rectangle of the image, in pixels from its lower left corner. The solid
    /// side is on the left, so outer edges run counterclockwise and holes clockwise. Specks of up to two pixels are left out.
    /// </summary>
    public static List<Vector2[]> Trace(AlphaMask mask, int left, int top, int width, int height, float threshold, float tolerance)
    {
        var limit = Math.Clamp((int)MathF.Ceiling(threshold * 255), 1, 255);
        // Directions: 0 right, 1 up, 2 left, 3 down. One bit per direction in which an edge leaves a corner of the grid.
        var leaving = new byte[(width + 1) * (height + 1)];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            if (!Solid(x, y)) continue;
            if (!Solid(x, y - 1)) leaving[At(x, y)] |= 1;
            if (!Solid(x + 1, y)) leaving[At(x + 1, y)] |= 2;
            if (!Solid(x, y + 1)) leaving[At(x + 1, y + 1)] |= 4;
            if (!Solid(x - 1, y)) leaving[At(x, y + 1)] |= 8;
        }

        var loops = new List<Vector2[]>();
        var corners = new List<Vector2>();
        var unused = (byte[])leaving.Clone();
        for (var start = 0; start < leaving.Length; start++)
            while (unused[start] != 0)
            {
                corners.Clear();
                var first = BitOperations.TrailingZeroCount(unused[start]);
                var (at, direction, previous) = (start, first, -1);
                do
                {
                    unused[at] &= (byte)~(1 << direction);
                    if (direction != previous) corners.Add(new(at % (width + 1), at / (width + 1)));
                    previous = direction;
                    at += direction switch { 0 => 1, 1 => width + 1, 2 => -1, _ => -(width + 1) };
                    // Where two solid pixels touch at a corner, turning left keeps them apart.
                    direction = (leaving[at] & 1 << (direction + 1 & 3)) != 0 ? direction + 1 & 3
                        : (leaving[at] & 1 << direction) != 0 ? direction : direction + 3 & 3;
                }
                while (at != start || direction != first);
                if (MathF.Abs(Area(corners)) <= 2) continue;
                var loop = Simplify(corners, tolerance);
                if (loop.Length >= 3) loops.Add(loop);
            }
        return loops;

        int At(int x, int y) => y * (width + 1) + x;
        bool Solid(int x, int y)
        {
            if (x < 0 || y < 0 || x >= width || y >= height) return false;
            var (column, row) = (left + x, top + height - 1 - y);
            return column < mask.Width && row < mask.Height && mask.Alpha[row * mask.Width + column] >= limit;
        }
    }

    /// <summary>The signed area, positive when the corners go counterclockwise.</summary>
    internal static float Area(IReadOnlyList<Vector2> loop)
    {
        var area = 0f;
        for (var index = 0; index < loop.Count; index++)
        {
            var (a, b) = (loop[index], loop[(index + 1) % loop.Count]);
            area += a.X * b.Y - b.X * a.Y;
        }
        return area / 2;
    }

    /// <summary>Drops the corners that lie within a distance of the line between those it keeps (Douglas-Peucker on a closed loop).</summary>
    private static Vector2[] Simplify(List<Vector2> loop, float tolerance)
    {
        // The corner farthest from the first one splits the loop in two open lines.
        var far = 0;
        for (var index = 1; index < loop.Count; index++)
            if (Vector2.DistanceSquared(loop[index], loop[0]) > Vector2.DistanceSquared(loop[far], loop[0])) far = index;
        var keep = new bool[loop.Count];
        keep[0] = keep[far] = true;
        var pending = new Stack<(int First, int Last)>([(0, far), (far, loop.Count)]);
        while (pending.TryPop(out var span))
        {
            var (a, b) = (loop[span.First], loop[span.Last % loop.Count]);
            var (worst, at) = (tolerance, -1);
            for (var index = span.First + 1; index < span.Last; index++)
            {
                var distance = DistanceToSegment(loop[index], a, b);
                if (distance > worst) (worst, at) = (distance, index);
            }
            if (at < 0) continue;
            keep[at] = true;
            pending.Push((span.First, at));
            pending.Push((at, span.Last));
        }
        return [.. loop.Where((_, index) => keep[index])];
    }

    internal static float DistanceToSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        var edge = b - a;
        var length = edge.LengthSquared();
        var t = length < 1e-12f ? 0 : Math.Clamp(Vector2.Dot(point - a, edge) / length, 0, 1);
        return Vector2.Distance(point, a + edge * t);
    }
}
