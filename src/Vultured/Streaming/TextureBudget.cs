namespace Vultured;

/// <summary>What one streamed texture asks for when the memory is shared out.</summary>
/// <param name="Bytes">The memory with the levels from each one down, the whole texture first.</param>
/// <param name="Tail">The coarsest level it may be left with.</param>
/// <param name="Loaded">The finest level in memory now.</param>
/// <param name="Visible">The finest level the cameras see, or <paramref name="Tail"/> while none sees it.</param>
/// <param name="Near">The finest level it would need if the cameras turned to it, or <paramref name="Tail"/>.</param>
/// <param name="Requested">A script asked for all of it.</param>
internal readonly record struct TextureDemand(long[] Bytes, int Tail, int Loaded, int Visible, int Near, int Priority, bool Requested);

/// <summary>Shares the memory for textures out. It only counts, so the same demands always give the same answer.</summary>
internal static class TextureBudget
{
    /// <summary>
    /// The finest level each texture should have in memory. When everything fits whole, everything is whole. Otherwise a
    /// texture gets what is seen of it and keeps what it has, and while the sum is over <paramref name="budget"/> the least
    /// needed level goes: first detail nobody asks for, then detail of what is out of view, then the detail in view, a level
    /// at a time from the texture that is blurred least. A requested texture and the tails never go, so the sum can stay over.
    /// </summary>
    /// <returns>The memory of the levels in <paramref name="targets"/>.</returns>
    internal static long Plan(ReadOnlySpan<TextureDemand> demands, long budget, Span<int> targets)
    {
        long whole = 0, total = 0;
        foreach (ref readonly var demand in demands) whole += demand.Bytes[0];
        if (whole <= budget)
        {
            targets[..demands.Length].Clear();
            return whole;
        }
        for (var i = 0; i < demands.Length; i++)
        {
            ref readonly var demand = ref demands[i];
            targets[i] = demand.Requested ? 0 : Math.Min(demand.Loaded, Math.Min(demand.Visible, demand.Near));
            total += demand.Bytes[targets[i]];
        }
        if (total <= budget) return total;

        var least = new PriorityQueue<int, (int Phase, int Blur, long Saved, int Index)>();
        for (var i = 0; i < demands.Length; i++) Offer(demands[i], targets[i], i);
        while (total > budget && least.TryDequeue(out var index, out _))
        {
            ref readonly var demand = ref demands[index];
            total -= demand.Bytes[targets[index]] - demand.Bytes[targets[index] + 1];
            targets[index]++;
            Offer(demand, targets[index], index);
        }
        return total;

        void Offer(in TextureDemand demand, int level, int index)
        {
            if (demand.Requested || level >= demand.Tail) return;
            var next = level + 1;
            var saved = -(demand.Bytes[level] - demand.Bytes[next]);
            if (next <= Math.Min(demand.Visible, demand.Near)) least.Enqueue(index, (0, demand.Priority, saved, index));
            else if (next <= demand.Visible) least.Enqueue(index, (1, next - demand.Near + demand.Priority, saved, index));
            else least.Enqueue(index, (2, next - demand.Visible + demand.Priority, saved, index));
        }
    }

    /// <summary>
    /// The finest mip level that shows when <paramref name="texels"/> of the whole texture fall on a pixel where they are
    /// fewest. Texels closer together than that only ever need coarser levels.
    /// </summary>
    internal static int Level(float texels, int tail) =>
        texels is > 0 and < float.PositiveInfinity ? Math.Clamp((int)MathF.Floor(MathF.Log2(texels)), 0, tail) : float.IsPositiveInfinity(texels) ? tail : 0;

    /// <summary>
    /// How far a 2 x 2 matrix moves the direction it moves least, which decides the mip level of an anisotropic sampler. Such
    /// a sampler takes up to 16 samples, so a direction moved less than a sixteenth of the other counts as that much.
    /// </summary>
    internal static float LeastStretch(float a, float b, float c, float d)
    {
        double sum = (double)a * a + (double)b * b + (double)c * c + (double)d * d;
        double area = Math.Abs((double)a * d - (double)b * c);
        var spread = Math.Sqrt(Math.Max(0, sum * sum - 4 * area * area));
        var greatest = Math.Sqrt((sum + spread) / 2);
        return greatest > 0 ? (float)Math.Max(area / greatest, greatest / 16) : 0;
    }
}
