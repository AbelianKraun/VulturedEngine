namespace Vultured.Physics.Soft;

/// <summary>
/// Orders constraints so that neighbours in the solve loop share no particle. Gauss-Seidel writes each
/// constraint's particles before the next one reads them; when consecutive constraints touch the same particle the
/// loop waits on that store every time and runs at the latency of one constraint, not the throughput of many.
/// Greedy graph colouring groups constraints into sets with no shared particle, solved one set after another.
/// </summary>
internal static class ConstraintOrder
{
    /// <summary>A permutation of the constraints, colour by colour; each constraint names <paramref name="arity"/> particles.</summary>
    public static int[] ByColor(ReadOnlySpan<int> particles, int arity, int particleCount)
    {
        var count = particles.Length / arity;
        var used = new ulong[particleCount]; // Bit c set: the particle is already in a constraint of colour c.
        var color = new int[count];
        for (var i = 0; i < count; i++)
        {
            var taken = 0ul;
            for (var k = 0; k < arity; k++) taken |= used[particles[i * arity + k]];
            // Past 64 colours everything shares the last one, still correct, just slower.
            var c = taken == ulong.MaxValue ? 63 : System.Numerics.BitOperations.TrailingZeroCount(~taken);
            color[i] = c;
            for (var k = 0; k < arity; k++) used[particles[i * arity + k]] |= 1ul << c;
        }
        var order = new int[count];
        for (var i = 0; i < count; i++) order[i] = i;
        // Stable, so within a colour the original (spatially coherent) order is kept for the cache.
        return order.OrderBy(i => color[i]).ToArray();
    }

    /// <summary>Reorders groups of <paramref name="arity"/> values by <paramref name="order"/>.</summary>
    public static T[] Apply<T>(T[] values, int arity, int[] order)
    {
        var result = new T[values.Length];
        for (var i = 0; i < order.Length; i++)
            Array.Copy(values, order[i] * arity, result, i * arity, arity);
        return result;
    }
}
