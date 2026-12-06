namespace Vultured;

internal static class SignedDistanceField
{
    /// <summary>
    /// Signed Euclidean distances in texels, positive inside the 50% coverage mask.
    /// Places the contour half a texel before the nearest opposite sample.
    /// </summary>
    internal static float[] Generate(ReadOnlySpan<byte> coverage, int width, int height, int spread)
    {
        var result = new float[coverage.Length];
        var horizontal = new int[coverage.Length];
        // Squared Euclidean distance is separable. Search each axis only as far as
        // the encoded range, and keep the squared distances until both axes are done.
        var radius = spread + 1;
        var limit = radius * radius;
        Transform(coverage, width, height, radius, limit, true, horizontal, result);
        Transform(coverage, width, height, radius, limit, false, horizontal, result);
        return result;
    }

    private static void Transform(ReadOnlySpan<byte> coverage, int width, int height, int radius, int limit,
        bool targetInside, int[] horizontal, float[] result)
    {
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var row = y * width;
            var best = limit;
            for (var other = Math.Max(0, x - radius); other <= Math.Min(width - 1, x + radius); other++)
            {
                if ((coverage[row + other] >= 128) != targetInside) continue;
                var dx = other - x;
                best = Math.Min(best, dx * dx);
            }
            horizontal[row + x] = best;
        }

        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var index = y * width + x;
            if ((coverage[index] >= 128) == targetInside) continue;
            var best = limit;
            for (var other = Math.Max(0, y - radius); other <= Math.Min(height - 1, y + radius); other++)
            {
                var dy = other - y;
                best = Math.Min(best, horizontal[other * width + x] + dy * dy);
            }
            var distance = Math.Min(radius - 1, MathF.Sqrt(best) - 0.5f);
            result[index] = targetInside ? -distance : distance;
        }
    }
}
